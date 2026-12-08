using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Secondo.Protocol;

public sealed record HostEvent
{
    public const string LinePrefix = "@sb ";

    public const string ReadyEvent = "ready";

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

    public double? PresentLatencyMs { get; init; }

    public double? DecodeLatencyMs { get; init; }

    public double? InputLatencyMs { get; init; }

    public double? JitterP95Ms { get; init; }

    public double? AssemblyP95Ms { get; init; }

    public long? RecoveredFragments { get; init; }

    public long? DroppedFrames { get; init; }

    public string ToLine()
    {
        return LinePrefix + JsonSerializer.Serialize(this, Options);
    }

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
