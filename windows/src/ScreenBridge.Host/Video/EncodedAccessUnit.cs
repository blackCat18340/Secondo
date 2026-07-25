namespace ScreenBridge.Host.Video;

internal sealed record EncodedAccessUnit(
    ReadOnlyMemory<byte> Data,
    bool IsKeyFrame);
