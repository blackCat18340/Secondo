using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ScreenBridge.Audio;

internal sealed class SoundboardOutputBus : ISoundboardOutputBus
{
    private static readonly WaveFormat MixFormat =
        WaveFormat.CreateIeeeFloatWaveFormat(48_000, 2);

    private readonly object _gate = new();
    private readonly MMDevice _device;
    private readonly MixingSampleProvider _mixer;
    private readonly IWavePlayer _output;
    private readonly HashSet<ISampleProvider> _clips = [];
    private int _disposed;

    internal SoundboardOutputBus(MMDevice device)
    {
        _device = device;
        DeviceId = device.ID;
        _mixer = new MixingSampleProvider(MixFormat)
        {
            ReadFully = true,
        };
        _mixer.MixerInputEnded += MixerInputEnded;
        _ = SoundboardDeviceStore.CachedMasterGain; // Initialize the watcher off the audio thread.
        var master = new SoundboardMasterVolumeSampleProvider(_mixer, () => SoundboardDeviceStore.CachedMasterGain);
        _output = CreatePlayer(_device, new PeakLimiterSampleProvider(master).ToWaveProvider());
        _output.PlaybackStopped += PlaybackStopped;
        _output.Play();
    }

    private static IWavePlayer CreatePlayer(MMDevice device, IWaveProvider source)
    {
        WasapiPlayerBuilder Builder() => new WasapiPlayerBuilder()
            .WithDevice(device)
            .WithSharedMode()
            .WithEventSync()
            .WithLatency(20)
            .WithLowLatency(false);
        // Only our local playback stream requests RAW. The microphone and
        // other applications retain their processing. This avoids the THX
        // playback APO crash observed during real-device monitoring.
        IWavePlayer player = Builder().WithRawMode().Build();
        try { player.Init(source); return player; }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException
            or System.Runtime.InteropServices.COMException)
        {
            player.Dispose();
            player = Builder().Build();
            try { player.Init(source); return player; }
            catch { player.Dispose(); throw; }
        }
    }

    public string DeviceId { get; }

    public bool IsAvailable { get; private set; } = true;

    public void AddClip(CachedAudioClip clip, float volume, string path)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var provider = new ClipSampleProvider(
            clip,
            float.IsFinite(volume) ? Math.Clamp(volume, 0, 2) : 0,
            path);
        lock (_gate)
        {
            _clips.Add(provider);
            _mixer.AddMixerInput(provider);
        }
    }

    public bool IsPlaying(string path)
    {
        lock (_gate)
        {
            return _clips.Any(clip => clip is ClipSampleProvider entry
                && !entry.Finished
                && (path.Length == 0
                    || entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase)));
        }
    }

    public void StopClips(string path = "")
    {
        lock (_gate)
        {
            ISampleProvider[] going = path.Length == 0
                ? [.. _clips]
                : [.. _clips.Where(clip => clip is ClipSampleProvider entry
                    && entry.Path.Equals(path, StringComparison.OrdinalIgnoreCase))];
            foreach (ISampleProvider clip in going)
            {
                _mixer.RemoveMixerInput(clip);
            }
            if (path.Length > 0)
            {
                foreach (ISampleProvider clip in going) _clips.Remove(clip);
                return;
            }
            _clips.Clear();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        lock (_gate)
        {
            _clips.Clear();
        }
        _mixer.MixerInputEnded -= MixerInputEnded;
        _output.PlaybackStopped -= PlaybackStopped;
        _output.Stop();
        _output.Dispose();
        _device.Dispose();
    }

    private void MixerInputEnded(object? sender, SampleProviderEventArgs eventArgs)
    {
        _ = sender;
        lock (_gate)
        {
            _clips.Remove(eventArgs.SampleProvider);
        }
    }

    private void PlaybackStopped(object? sender, StoppedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Exception != null)
        {
            IsAvailable = false;
        }
    }
}
