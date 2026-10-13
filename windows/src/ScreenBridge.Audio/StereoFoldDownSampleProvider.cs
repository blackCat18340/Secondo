using NAudio.Wave;

namespace ScreenBridge.Audio;

internal sealed class StereoFoldDownSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private float[] _sourceBuffer = [];

    internal StereoFoldDownSampleProvider(ISampleProvider source)
    {
        _source = source;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(
            source.WaveFormat.SampleRate,
            2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        int framesRequested = buffer.Length / 2;
        int sourceSamplesRequested = checked(
            framesRequested * _source.WaveFormat.Channels);
        if (_sourceBuffer.Length < sourceSamplesRequested)
        {
            _sourceBuffer = new float[sourceSamplesRequested];
        }
        int sourceSamplesRead = _source.Read(
            _sourceBuffer.AsSpan(0, sourceSamplesRequested));
        int framesRead = sourceSamplesRead / _source.WaveFormat.Channels;
        for (int frame = 0; frame < framesRead; frame++)
        {
            int sourceOffset = frame * _source.WaveFormat.Channels;
            float sum = 0;
            for (int channel = 0;
                channel < _source.WaveFormat.Channels;
                channel++)
            {
                sum += _sourceBuffer[sourceOffset + channel];
            }
            float sample = sum / _source.WaveFormat.Channels;
            buffer[frame * 2] = sample;
            buffer[frame * 2 + 1] = sample;
        }
        return framesRead * 2;
    }
}
