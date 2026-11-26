namespace ScreenBridge.Protocol;

/// <summary>
/// What a media layout's values are allowed to be.
/// </summary>
/// <remarks>
/// The editor and the host keep their own layout types -- one is an editing
/// model, the other is the file on disk -- and each had grown its own copy
/// of these rules. Two lists of which widget kinds exist drift the
/// moment somebody adds a fourth, and the symptom is a layout that saves as
/// one thing and loads as another. The rules take no layout type at all,
/// only the raw value, so they live here, on the boundary both sides
/// already depend on, rather than in either of them.
/// </remarks>
public static class MediaLayoutRules
{
    /// <summary>The widget kind, or "value" for anything unrecognised.</summary>
    public static string Kind(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "ring" => "ring",
        "dual-ring" => "dual-ring",
        "arc" => "arc",
        "bar" => "bar",
        "chart" => "chart",
        "text" => "text",
        _ => "value",
    };

    /// <summary>How a layer fills its slot, or "fit" for anything else.</summary>
    public static string Fit(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "crop" => "crop",
        "fill" => "fill",
        _ => "fit",
    };

    /// <summary>Rotation brought into 0..360, treating nonsense as none.</summary>
    public static double Rotation(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        double wrapped = degrees % 360;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }

    /// <summary>A number, or the fallback when it is not one.</summary>
    public static double Finite(double value, double fallback) =>
        double.IsFinite(value) ? value : fallback;

    /// <summary>A layout or widget id in one spelling, or a new one.</summary>
    public static string Id(string? value) =>
        Guid.TryParse(value, out Guid id) ? id.ToString("N") : Guid.NewGuid().ToString("N");

    /// <summary>A sensor metric name, or the fallback when there is none.</summary>
    public static string Metric(string? value, string fallback)
    {
        string metric = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return metric.Length is > 0 and <= 80 ? metric : fallback;
    }

    /// <summary>A #rrggbb colour in lower case, or the fallback.</summary>
    public static string Color(string? value, string fallback)
    {
        string color = value?.Trim() ?? string.Empty;
        return color.Length == 7 && color[0] == '#' && color[1..].All(Uri.IsHexDigit)
            ? color.ToLowerInvariant()
            : fallback;
    }

    /// <summary>Text trimmed and cut to a length.</summary>
    public static string Text(string? value, int maximumLength)
    {
        string text = value?.Trim() ?? string.Empty;
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}
