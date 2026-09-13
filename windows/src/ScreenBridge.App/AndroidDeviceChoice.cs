namespace ScreenBridge.App;

internal sealed record AndroidDeviceChoice(
    string Serial,
    string DisplayName,
    bool IsStreaming,
    bool IsSelectable);
