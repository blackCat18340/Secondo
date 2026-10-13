namespace ScreenBridge.Audio;

public sealed record SoundboardPlaybackRequest
{
    public required string FilePath { get; init; }

    public float Volume { get; init; } = 1;

    public string OutputDeviceId { get; init; } = string.Empty;

    public string MonitorDeviceId { get; init; } = string.Empty;
}
