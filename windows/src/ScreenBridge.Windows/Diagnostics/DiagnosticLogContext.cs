namespace ScreenBridge.Windows.Diagnostics;

public sealed record DiagnosticLogContext
{
    public string? Component { get; init; }

    public string? SessionId { get; init; }

    public string? DisplaySlot { get; init; }

    public string? DeviceIdHash { get; init; }

    public string? Transport { get; init; }

    public string? ErrorCode { get; init; }

    public double? DurationMs { get; init; }
}
