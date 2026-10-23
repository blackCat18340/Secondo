namespace ScreenBridge.Protocol;

/// <summary>
/// What a media layout's kind, fit and rotation are allowed to be.
/// </summary>
/// <remarks>
/// The editor and the host keep their own layout types -- one is an editing
/// model, the other is the file on disk -- and each had grown its own copy
/// of these three rules. Two lists of which widget kinds exist drift the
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
}
