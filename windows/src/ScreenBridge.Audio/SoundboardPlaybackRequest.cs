namespace ScreenBridge.Audio;

public sealed record SoundboardPlaybackRequest
{
    public required string FilePath { get; init; }

    public float Volume { get; init; } = 1;

}
