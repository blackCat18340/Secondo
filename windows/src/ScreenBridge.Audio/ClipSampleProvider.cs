using NAudio.Wave;

namespace ScreenBridge.Audio;

internal sealed class ClipSampleProvider(
    CachedAudioClip clip,
    float volume) : ISampleProvider
{
    private int _position;

    public WaveFormat WaveFormat => clip.WaveFormat;

    public int Read(Span<float> buffer)
    {
        int written = 0;
        while (written < buffer.Length)
        {
            int available = clip.Samples.Length - _position;
            if (available == 0)
            {
                break;
            }
            int copy = Math.Min(buffer.Length - written, available);
            for (int index = 0; index < copy; index++)
            {
                buffer[written + index] =
                    clip.Samples[_position + index] * volume;
            }
            _position += copy;
            written += copy;
        }
        return written;
    }
}
