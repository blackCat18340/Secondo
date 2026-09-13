namespace ScreenBridge.Windows.Diagnostics;

public sealed record DiagnosticLogEntry
{
    public DateTimeOffset TimestampUtc { get; init; }

    public DiagnosticLogLevel Level { get; init; }

    public string Component { get; init; } = string.Empty;

    public string Event { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public int ProcessId { get; init; }

    public string RunId { get; init; } = string.Empty;

    public string? SessionId { get; init; }

    public string? DisplaySlot { get; init; }

    public string? DeviceIdHash { get; init; }

    public string? Transport { get; init; }

    public string? ErrorCode { get; init; }

    public double? DurationMs { get; init; }

    public string? ExceptionType { get; init; }

    public string? StackTrace { get; init; }
}
