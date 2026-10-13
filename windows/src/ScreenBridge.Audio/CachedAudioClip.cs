using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ScreenBridge.Audio;

internal sealed class CachedAudioClip
{
    private const int SampleRate = 48_000;
    private const int ChannelCount = 2;
    private const int MaximumDurationMinutes = 10;

    private CachedAudioClip(float[] samples)
    {
        Samples = samples;
    }

    internal float[] Samples { get; }

    internal WaveFormat WaveFormat { get; } =
        WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, ChannelCount);

    internal static CachedAudioClip Load(string path)
    {
        using var reader = new AudioFileReader(path);
        ISampleProvider source = ConvertChannels(reader);
        if (source.WaveFormat.SampleRate != SampleRate)
        {
            source = new WdlResamplingSampleProvider(source, SampleRate);
        }

        int maximumSamples = checked(
            SampleRate * ChannelCount * 60 * MaximumDurationMinutes);
        var samples = new List<float>(Math.Min(
            maximumSamples,
            Math.Max(SampleRate * ChannelCount, (int)Math.Min(
                reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign)
                    * ChannelCount,
                int.MaxValue))));
        var buffer = new float[16_384];
        while (true)
        {
            int read = source.Read(buffer);
            if (read == 0)
            {
                break;
            }
            if (samples.Count > maximumSamples - read)
            {
                throw new InvalidDataException(
                    $"Soundboard clips cannot exceed {MaximumDurationMinutes} minutes.");
            }
            for (int index = 0; index < read; index++)
            {
                samples.Add(buffer[index]);
            }
        }
        if (samples.Count == 0)
        {
            throw new InvalidDataException("The selected sound file is empty.");
        }
        return new CachedAudioClip([.. samples]);
    }

    private static ISampleProvider ConvertChannels(ISampleProvider source)
    {
        return source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => new StereoFoldDownSampleProvider(source),
        };
    }
}
