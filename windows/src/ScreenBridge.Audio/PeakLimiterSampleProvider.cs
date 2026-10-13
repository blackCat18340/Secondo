using NAudio.Wave;

namespace ScreenBridge.Audio;

internal sealed class PeakLimiterSampleProvider(ISampleProvider source)
    : ISampleProvider
{
    private const float Ceiling = 0.98f;
    private const float Release = 0.0002f;
    private float _gain = 1;

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int read = source.Read(buffer);
        for (int index = 0; index < read; index++)
        {
            float magnitude = Math.Abs(buffer[index]);
            if (magnitude * _gain > Ceiling)
            {
                _gain = Ceiling / magnitude;
            }
            else
            {
                _gain = Math.Min(1, _gain + Release);
            }
            buffer[index] *= _gain;
        }
        return read;
    }
}
