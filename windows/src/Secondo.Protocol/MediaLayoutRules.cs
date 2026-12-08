namespace Secondo.Protocol;

public static class MediaLayoutRules
{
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

    public static string Fit(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "crop" => "crop",
        "fill" => "fill",
        _ => "fit",
    };

    public static double Rotation(double degrees)
    {
        if (!double.IsFinite(degrees)) return 0;
        double wrapped = degrees % 360;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }

    public static double Finite(double value, double fallback) =>
        double.IsFinite(value) ? value : fallback;

    public static string Id(string? value) =>
        Guid.TryParse(value, out Guid id) ? id.ToString("N") : Guid.NewGuid().ToString("N");

    public static string Metric(string? value, string fallback)
    {
        string metric = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return metric.Length is > 0 and <= 80 ? metric : fallback;
    }

    public static string Color(string? value, string fallback)
    {
        string color = value?.Trim() ?? string.Empty;
        return color.Length == 7 && color[0] == '#' && color[1..].All(Uri.IsHexDigit)
            ? color.ToLowerInvariant()
            : fallback;
    }

    public static string Text(string? value, int maximumLength)
    {
        string text = value?.Trim() ?? string.Empty;
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }
}
