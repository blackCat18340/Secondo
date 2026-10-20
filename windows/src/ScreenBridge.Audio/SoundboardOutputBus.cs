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
    private MicrophoneSource? _microphone;
    private ISampleProvider? _microphoneProvider;
    private string _microphoneDeviceId = string.Empty;
    private float _microphoneVolume;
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
        _output = new WasapiPlayerBuilder()
            .WithDevice(_device)
            .WithSharedMode()
            .WithEventSync()
            .WithLatency(20)
            .WithLowLatency(false)
            .Build();
        _output.PlaybackStopped += PlaybackStopped;
        _output.Init(new PeakLimiterSampleProvider(_mixer).ToWaveProvider());
        _output.Play();
    }

    public string DeviceId { get; }

    public bool IsAvailable { get; private set; } = true;

    public void AddClip(CachedAudioClip clip, float volume)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var provider = new ClipSampleProvider(
            clip,
            Math.Clamp(volume, 0, 2));
        lock (_gate)
        {
            _clips.Add(provider);
            _mixer.AddMixerInput(provider);
        }
    }

    public void ConfigureMicrophone(
        bool enabled,
        string deviceId,
        float volume)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        float normalizedVolume = Math.Clamp(volume, 0, 2);
        lock (_gate)
        {
            if (!enabled)
            {
                RemoveMicrophone();
                return;
            }
            if (_microphone != null
                && string.Equals(
                    _microphoneDeviceId,
                    deviceId,
                    StringComparison.OrdinalIgnoreCase)
                && Math.Abs(_microphoneVolume - normalizedVolume) < 0.001f)
            {
                return;
            }

            RemoveMicrophone();
            var microphone = new MicrophoneSource(deviceId, normalizedVolume);
            _microphone = microphone;
            _microphoneProvider = microphone.Provider;
            _microphoneDeviceId = deviceId;
            _microphoneVolume = normalizedVolume;
            _mixer.AddMixerInput(microphone.Provider);
        }
    }

    public void StopClips()
    {
        lock (_gate)
        {
            foreach (ISampleProvider clip in _clips)
            {
                _mixer.RemoveMixerInput(clip);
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
            RemoveMicrophone();
        }
        _mixer.MixerInputEnded -= MixerInputEnded;
        _output.PlaybackStopped -= PlaybackStopped;
        _output.Stop();
        _output.Dispose();
        _device.Dispose();
    }

    private void RemoveMicrophone()
    {
        if (_microphoneProvider != null)
        {
            _mixer.RemoveMixerInput(_microphoneProvider);
        }
        _microphone?.Dispose();
        _microphone = null;
        _microphoneProvider = null;
        _microphoneDeviceId = string.Empty;
        _microphoneVolume = 0;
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
