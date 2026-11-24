using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenBridge.Protocol;

/// <summary>
/// One line of machine-readable status from a host process to the app.
/// Lines without <see cref="LinePrefix"/> are free-form logging and are
/// passed through untouched, so adding a diagnostic print can never be
/// mistaken for a state change.
/// </summary>
public sealed record HostEvent
{
    public const string LinePrefix = "@sb ";

    /// <summary>The session reached its steady state.</summary>
    public const string ReadyEvent = "ready";

    /// <summary>A periodic throughput sample while streaming.</summary>
    public const string MetricsEvent = "metrics";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Event { get; init; } = string.Empty;

    public double? ActualFps { get; init; }

    public int? TargetFps { get; init; }

    public double? BitrateMbps { get; init; }

    public double? LatencyMs { get; init; }

    /// <summary>
    /// Decode, output queue, and the wait for a refresh, as measured on the
    /// device. <see cref="LatencyMs"/> stops at reassembly, so the two
    /// together account for everything after the encoder.
    /// </summary>
    public double? PresentLatencyMs { get; init; }

    /// <summary>
    /// The MediaCodec share of <see cref="PresentLatencyMs"/>. Subtracting
    /// the two leaves the output queue and the wait for a refresh, which is
    /// the part a shallower queue would shorten.
    /// </summary>
    public double? DecodeLatencyMs { get; init; }

    /// <summary>
    /// The share of <see cref="DecodeLatencyMs"/> the receiver spent before
    /// the decoder was handed the frame: its own queue and the wait for an
    /// input buffer. The hardware's share is the difference.
    /// </summary>
    public double? InputLatencyMs { get; init; }

    public double? JitterP95Ms { get; init; }

    public double? AssemblyP95Ms { get; init; }

    public long? RecoveredFragments { get; init; }

    public long? DroppedFrames { get; init; }

    /// <summary>The payload framed for stdout.</summary>
    public string ToLine()
    {
        return LinePrefix + JsonSerializer.Serialize(this, Options);
    }

    /// <summary>
    /// One readable line for a log file or a status bar. JSON would survive
    /// a second round of escaping inside the log record and come out
    /// unreadable, so the numbers are formatted here instead.
    /// </summary>
    public string ToSummary()
    {
        var parts = new List<string>(5);
        if (ActualFps != null && TargetFps != null)
        {
            parts.Add(Format(ActualFps, "F1")
                + "/"
                + TargetFps.Value.ToString(CultureInfo.InvariantCulture)
                + " fps");
        }
        if (BitrateMbps != null)
        {
            parts.Add(Format(BitrateMbps, "F1") + " Mbps");
        }
        if (LatencyMs != null)
        {
            parts.Add("ready " + Format(LatencyMs, "F1") + " ms");
        }
        if (DecodeLatencyMs != null)
        {
            parts.Add("decode " + Format(DecodeLatencyMs, "F1") + " ms"
                + (InputLatencyMs != null
                    ? " (queue " + Format(InputLatencyMs, "F1") + ")"
                    : string.Empty));
        }
        if (PresentLatencyMs != null)
        {
            parts.Add("present " + Format(PresentLatencyMs, "F1") + " ms");
        }
        if (JitterP95Ms != null)
        {
            parts.Add("jitter P95 " + Format(JitterP95Ms, "F2") + " ms");
        }
        if (AssemblyP95Ms != null)
        {
            parts.Add("frame P95 " + Format(AssemblyP95Ms, "F2") + " ms");
        }
        if (RecoveredFragments is > 0)
        {
            parts.Add($"recovered {RecoveredFragments}");
        }
        if (DroppedFrames is > 0)
        {
            parts.Add($"dropped {DroppedFrames}");
        }
        return parts.Count == 0 ? Event : string.Join(" · ", parts);
    }

    private static string Format(double? value, string format)
    {
        return value!.Value.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Null when the line is not an event, or is malformed. A malformed
    /// event is treated as ordinary output rather than an error, because a
    /// version mismatch must not take the session down.
    /// </summary>
    public static HostEvent? TryParse(string line)
    {
        if (!line.StartsWith(LinePrefix, StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            HostEvent? parsed = JsonSerializer.Deserialize<HostEvent>(
                line[LinePrefix.Length..],
                Options);
            return string.IsNullOrEmpty(parsed?.Event) ? null : parsed;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
