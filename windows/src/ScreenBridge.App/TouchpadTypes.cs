namespace ScreenBridge.App;

internal sealed record TouchpadDeviceChoice(
    string Serial,
    string DisplayName,
    bool IsStreaming,
    bool IsSelectable);
