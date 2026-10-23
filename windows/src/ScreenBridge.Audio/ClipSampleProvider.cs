using NAudio.Wave;

namespace ScreenBridge.Audio;

internal sealed class ClipSampleProvider(
    CachedAudioClip clip,
    float volume,
    string path = "") : ISampleProvider
{
    private int _position;

    /// <summary>Which sound this is, so one of them can be stopped without
    /// stopping the rest.</summary>
    internal string Path { get; } = path;

    internal bool Finished => _position >= clip.Samples.Length;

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

/// <summary>Scales effect playback only; microphone samples never enter this provider.</summary>
internal sealed class SoundboardMasterVolumeSampleProvider(ISampleProvider source, Func<float> masterGain) : ISampleProvider
{
    public WaveFormat WaveFormat => source.WaveFormat;
    public int Read(Span<float> buffer)
    {
        int count = source.Read(buffer);
        float gain = masterGain();
        gain = float.IsFinite(gain) ? Math.Clamp(gain, 0, 1) : 0;
        if (gain == 0) { buffer[..count].Clear(); return count; }
        for (int i = 0; i < count; ++i) buffer[i] *= gain;
        return count;
    }
}
