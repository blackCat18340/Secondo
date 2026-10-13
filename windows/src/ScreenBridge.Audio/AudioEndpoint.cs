namespace ScreenBridge.Audio;

public sealed record AudioEndpoint(
    string Id,
    string Name,
    bool IsDefault,
    bool IsVirtualCable);
