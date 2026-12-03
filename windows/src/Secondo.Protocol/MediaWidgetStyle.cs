using System.Text.Json.Serialization;

namespace Secondo.Protocol;

public sealed record MediaWidgetStyle
{
    /// <summary>
    /// How the widget is drawn: instrument (270° gauge with ticks), matrix
    /// (dot-matrix LED), minimal, analog (needle dial), segment (seven-segment
    /// VFD) or terminal. The receiver and the editor preview draw each the same.
    /// </summary>
    public static readonly string[] Looks = ["instrument", "matrix", "minimal", "analog", "segment", "terminal"];

    [JsonPropertyName("look")]
    public string Look { get; init; } = "instrument";
    [JsonPropertyName("fontFamily")]
    public string FontFamily { get; init; } = "system";
    [JsonPropertyName("fontWeight")]
    public int FontWeight { get; init; } = 550;
    [JsonPropertyName("fontSize")]
    public double FontSize { get; init; }
    [JsonPropertyName("alignment")]
    public string Alignment { get; init; } = "left";
    [JsonPropertyName("graphicSize")]
    public double GraphicSize { get; init; } = 1;

    /// <summary>
    /// How strongly the widget glows in its own colour, from 0 (none) to 1.
    /// The glow is a blur of the drawing itself, sized against the widget,
    /// so it reads the same in the editor and on the receiver.
    /// </summary>
    [JsonPropertyName("glow")]
    public double Glow { get; init; }
    [JsonPropertyName("graphicX")]
    public double GraphicX { get; init; }
    [JsonPropertyName("graphicY")]
    public double GraphicY { get; init; }
    [JsonPropertyName("borderColor")]
    public string BorderColor { get; init; } = "#3c5356";
    [JsonPropertyName("borderWidth")]
    public double BorderWidth { get; init; } = 1;
    [JsonPropertyName("borderRadius")]
    public double BorderRadius { get; init; } = 11;
    [JsonPropertyName("colorMode")]
    public string ColorMode { get; init; } = "fixed";
    [JsonPropertyName("innerColorMode")]
    public string InnerColorMode { get; init; } = "fixed";
    [JsonPropertyName("centerColorMode")]
    public string CenterColorMode { get; init; } = "fixed";
    [JsonPropertyName("centerColor")]
    public string CenterColor { get; init; } = string.Empty;
    [JsonPropertyName("innerThresholds")]
    public IReadOnlyList<MediaColorThreshold> InnerThresholds { get; init; } = [];
    [JsonPropertyName("centerThresholds")]
    public IReadOnlyList<MediaColorThreshold> CenterThresholds { get; init; } = [];
    [JsonPropertyName("centerMetric")]
    public string CenterMetric { get; init; } = string.Empty;
    [JsonPropertyName("innerMaximum")]
    public double InnerMaximum { get; init; } = 100;
    [JsonPropertyName("centerLabel")]
    public string CenterLabel { get; init; } = string.Empty;
    [JsonPropertyName("outerLabel")]
    public string OuterLabel { get; init; } = string.Empty;
    [JsonPropertyName("legendPosition")]
    public string LegendPosition { get; init; } = "bottom";
    [JsonPropertyName("caption")]
    public string Caption { get; init; } = string.Empty;

    /// <summary>Each shape carries a different amount of text, so each starts from a different share of its box.</summary>
    public static double DefaultFontSize(string kind) => kind switch
    {
        "ring" => 0.20, "dual-ring" => 0.17, "arc" => 0.26,
        "bar" => 0.28, "chart" => 0.24, "text" => 0.34, _ => 0.46,
    };

    /// <summary>
    /// The four built-in faces, a bundled font's id, or "user-" and the start
    /// of an imported font's hash. Lower case letters, digits and hyphens only,
    /// since the same key names the font's family on the receiver.
    /// </summary>
    public static bool IsFontKey(string? value) =>
        value is { Length: > 0 and <= 64 } && char.IsAsciiLetterOrDigit(value[0])
        && value.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '-');

    /// <summary>A key that names a font file rather than one of the built-in faces.</summary>
    public static bool IsFileFont(string? value) =>
        IsFontKey(value) && value is not ("system" or "sans" or "mono" or "serif");

    public MediaWidgetStyle Normalized(string kind)
    {
        double defaultFontSize = DefaultFontSize(kind);
        return this with
        {
            Look = Looks.Contains(Look) ? Look : "instrument",
            FontFamily = IsFontKey(FontFamily) ? FontFamily : "system",
            FontWeight = FontWeight is 400 or 700 ? FontWeight : 550,
            FontSize = Clamp(FontSize > 0 ? FontSize : defaultFontSize, defaultFontSize, 0.04, 0.90),
            Alignment = Alignment is "center" or "right" ? Alignment : "left",
            GraphicSize = Clamp(GraphicSize, 1, 0.25, 1),
            Glow = Clamp(Glow, 0, 0, 1),
            GraphicX = Clamp(GraphicX, 0, -0.6, 0.6),
            GraphicY = Clamp(GraphicY, 0, -0.6, 0.6),
            BorderColor = BorderColor?.Length == 7 && BorderColor[0] == '#'
                && BorderColor[1..].All(Uri.IsHexDigit) ? BorderColor.ToLowerInvariant() : "#3c5356",
            BorderWidth = Clamp(BorderWidth, 1, 1, 12),
            BorderRadius = Clamp(BorderRadius, 11, 0, 80),
            ColorMode = ColorMode == "threshold" ? "threshold" : "fixed",
            InnerColorMode = InnerColorMode == "threshold" ? "threshold" : "fixed",
            CenterColorMode = CenterColorMode == "threshold" ? "threshold" : "fixed",
            CenterColor = CenterColor?.Length == 7 && CenterColor[0] == '#'
                && CenterColor[1..].All(Uri.IsHexDigit) ? CenterColor.ToLowerInvariant() : string.Empty,
            InnerThresholds = NormalizeThresholds(InnerThresholds),
            CenterThresholds = NormalizeThresholds(CenterThresholds),
            CenterMetric = Trim(CenterMetric, 80),
            InnerMaximum = Clamp(InnerMaximum, 100, 0.001, 1000000000),
            CenterLabel = Trim(CenterLabel, 80),
            OuterLabel = Trim(OuterLabel, 80),
            LegendPosition = LegendPosition is "top" or "left" or "right" ? LegendPosition : "bottom",
            Caption = Trim(Caption, 80),
        };
    }

    public string InnerColorFor(double value, string baseColor) =>
        ResolveColor(value, baseColor, InnerColorMode, InnerThresholds);

    public string CenterColorFor(double value, string textColor) =>
        ResolveColor(value, string.IsNullOrEmpty(CenterColor) ? textColor : CenterColor,
            CenterColorMode, CenterThresholds);

    private static string ResolveColor(double value, string color, string mode,
        IReadOnlyList<MediaColorThreshold> thresholds)
    {
        if (mode != "threshold" || !double.IsFinite(value)) return color;
        foreach (MediaColorThreshold threshold in thresholds.OrderBy(entry => entry.Value))
            if (value >= threshold.Value) color = threshold.Color;
        return color;
    }

    private static MediaColorThreshold[] NormalizeThresholds(IReadOnlyList<MediaColorThreshold>? thresholds) =>
        (thresholds ?? []).Where(entry => entry != null && double.IsFinite(entry.Value))
            .OrderBy(entry => entry.Value).Take(8)
            .Select(entry => entry with
            {
                Color = entry.Color?.Length == 7 && entry.Color[0] == '#'
                    && entry.Color[1..].All(Uri.IsHexDigit) ? entry.Color.ToLowerInvariant() : "#ffcc66",
            }).ToArray();

    private static double Clamp(double value, double fallback, double minimum, double maximum) =>
        Math.Clamp(double.IsFinite(value) ? value : fallback, minimum, maximum);

    private static string Trim(string? value, int length)
    {
        string text = value?.Trim() ?? string.Empty;
        return text.Length > length ? text[..length] : text;
    }
}

public sealed record MediaColorThreshold
{
    [JsonPropertyName("value")]
    public double Value { get; init; }
    [JsonPropertyName("color")]
    public string Color { get; init; } = "#ffcc66";
}
