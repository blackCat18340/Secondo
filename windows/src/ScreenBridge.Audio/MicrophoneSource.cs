using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ScreenBridge.Audio;

internal sealed class MicrophoneSource : IDisposable
{
    private readonly MMDevice _device;
    private readonly WasapiRecorder _capture;
    private readonly BufferedWaveProvider _buffer;
    private int _disposed;

    internal MicrophoneSource(string deviceId, float volume)
    {
        _device = AudioEndpointCatalog.ResolveRecordingDevice(deviceId);
        _capture = new WasapiRecorderBuilder()
            .WithDevice(_device)
            .WithSharedMode()
            .WithEventSync()
            .WithBufferLength(20)
            .WithLowLatency(false)
            .Build();
        _buffer = new BufferedWaveProvider(
            _capture.WaveFormat,
            TimeSpan.FromMilliseconds(250))
        {
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
        _capture.DataAvailable += CaptureDataAvailable;

        ISampleProvider source = _buffer.ToSampleProvider();
        source = source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => new StereoFoldDownSampleProvider(source),
        };
        if (source.WaveFormat.SampleRate != 48_000)
        {
            source = new WdlResamplingSampleProvider(source, 48_000);
        }
        Provider = new VolumeSampleProvider(source)
        {
            Volume = Math.Clamp(volume, 0, 2),
        };
        _capture.StartRecording();
    }

    internal ISampleProvider Provider { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _capture.DataAvailable -= CaptureDataAvailable;
        _capture.StopRecording();
        _capture.Dispose();
        _device.Dispose();
    }

    private void CaptureDataAvailable(
        ReadOnlySpan<byte> buffer,
        AudioClientBufferFlags flags,
        long devicePosition,
        long qpcPosition)
    {
        _ = devicePosition;
        _ = qpcPosition;
        if ((flags & AudioClientBufferFlags.Silent) != 0)
        {
            Span<byte> silence = buffer.Length <= 16_384
                ? stackalloc byte[buffer.Length]
                : new byte[buffer.Length];
            _buffer.AddSamples(silence);
        }
        else if (!buffer.IsEmpty)
        {
            _buffer.AddSamples(buffer);
        }
    }
}
