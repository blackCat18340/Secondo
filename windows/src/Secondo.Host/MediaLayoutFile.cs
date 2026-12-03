using System.Security.Cryptography;
using System.Text.Json;
using Secondo.Protocol;
using Secondo.Windows.Diagnostics;

namespace Secondo.Host;

/// <summary>
/// The composition the app hands to a media panel session, read from the
/// JSON file named by <c>--media-layout</c>.
/// </summary>
/// <remarks>
/// A file rather than command-line arguments: a layout holds an arbitrary
/// number of layers with full paths, which outgrows what argv can carry
/// safely.
/// </remarks>
internal sealed record MediaLayoutFile(
    string Orientation,
    IReadOnlyList<MediaLayerDescriptor> Layers,
    IReadOnlyList<MediaWidgetDescriptor> Widgets)
{
    internal string BackgroundColor { get; init; } = "#000000";

    /// <summary>The font files the widgets name, sent along with the media.</summary>
    internal IReadOnlyList<MediaFontDescriptor> Fonts { get; init; } = [];

    private const long MaximumFontLength = 64L * 1024 * 1024;
    private const int MaximumFonts = 16;

    private const long MaximumLayerLength = 512L * 1024 * 1024;
    private const int MaximumLayers = 12;
    private const int MaximumWidgets = 24;

    // The app writes camelCase keys; without this the names silently fail to
    // match and the layout arrives empty.
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    internal static MediaLayoutFile Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new ArgumentException(
                "--media-layout must name an existing layout file.");
        }
        LayoutData? data;
        try
        {
            data = JsonSerializer.Deserialize<LayoutData>(
                File.ReadAllText(path),
                ReadOptions);
        }
        catch (JsonException error)
        {
            throw new ArgumentException(
                "The media layout file is not valid JSON.",
                error);
        }
        if (data == null
            || (data.Layers?.Count ?? 0) == 0
                && (data.Widgets?.Count ?? 0) == 0)
        {
            throw new ArgumentException(
                "The media layout has no layers or widgets.");
        }
        if ((data.Layers?.Count ?? 0) > MaximumLayers)
        {
            throw new ArgumentException(
                $"A media layout supports at most {MaximumLayers} layers.");
        }
        if ((data.Widgets?.Count ?? 0) > MaximumWidgets)
        {
            throw new ArgumentException(
                $"A media layout supports at most {MaximumWidgets} widgets.");
        }
        string orientation = data.Orientation?.Trim().ToLowerInvariant()
            ?? "portrait";
        if (orientation is not (
                "portrait"
                or "landscape"
                or "reverse-portrait"
                or "reverse-landscape"))
        {
            throw new ArgumentException(
                "The media layout orientation must be portrait, landscape, "
                + "reverse-portrait, or reverse-landscape.");
        }
        MediaWidgetDescriptor[] widgets = (data.Widgets ?? []).Select(Describe).ToArray();
        if (widgets.Select(widget => widget.Id).Distinct(StringComparer.Ordinal).Count()
            != widgets.Length)
        {
            throw new ArgumentException("The media layout contains duplicate widget identities.");
        }
        return new MediaLayoutFile(
            orientation,
            (data.Layers ?? []).Select(Describe).ToArray(),
            widgets)
        {
            BackgroundColor = VirtualDeckColor.TryParse(data.BackgroundColor, out int rgb) ? VirtualDeckColor.Hex(rgb) : throw new ArgumentException("Invalid media panel background color."),
            Fonts = (data.Fonts ?? []).Select(Describe).OfType<MediaFontDescriptor>()
                .DistinctBy(font => font.Key, StringComparer.Ordinal).Take(MaximumFonts).ToArray(),
        };
    }

    /// <summary>
    /// A font whose file has gone is left out rather than failing the panel:
    /// its text simply falls back to the receiver's own face.
    /// </summary>
    private static MediaFontDescriptor? Describe(FontData font)
    {
        var file = new FileInfo(font.Path ?? string.Empty);
        string mime = file.Extension.ToLowerInvariant() switch
        {
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            _ => string.Empty,
        };
        if (!MediaWidgetStyle.IsFontKey(font.Key) || mime.Length == 0 || !file.Exists
            || file.Length <= 0 || file.Length > MaximumFontLength)
        {
            DiagnosticLog.Warning("MediaFontSkipped", $"Font '{font.Key}' is unavailable and was left out.");
            return null;
        }
        using FileStream input = file.OpenRead();
        return new MediaFontDescriptor(font.Key!, file.FullName, mime, file.Length,
            Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant());
    }

    private static MediaWidgetDescriptor Describe(WidgetData widget)
    {
        string kind = MediaLayoutRules.Kind(widget.Kind);
        double width = Math.Clamp(MediaLayoutRules.Finite(widget.Width, 0.35), 0.04, 2);
        double minimum = MediaLayoutRules.Finite(widget.Minimum, 0);
        double maximum = MediaLayoutRules.Finite(widget.Maximum, 100);
        if (maximum <= minimum)
        {
            maximum = minimum + 1;
        }
        return new MediaWidgetDescriptor(
            MediaLayoutRules.Id(widget.Id),
            MediaLayoutRules.Kind(widget.Kind),
            MediaLayoutRules.Metric(widget.Metric, "cpu.usage"),
            MediaLayoutRules.Metric(widget.SecondaryMetric, string.Empty),
            MediaLayoutRules.Text(widget.Title, 80),
            MediaLayoutRules.Text(widget.SecondaryTitle, 80),
            MediaLayoutRules.Text(widget.Text, 300),
            Math.Clamp(MediaLayoutRules.Finite(widget.CenterX, 0.5), -1, 2),
            Math.Clamp(MediaLayoutRules.Finite(widget.CenterY, 0.5), -1, 2),
            width,
            kind is "ring" or "dual-ring" ? width : kind == "arc" ? width * 105 / 200
                : Math.Clamp(MediaLayoutRules.Finite(widget.Height, 0.22), 0.04, 2),
            minimum,
            maximum,
            Math.Clamp(MediaLayoutRules.Finite(widget.StrokeWidth, 0.09), 0.01, 0.45),
            Math.Clamp(MediaLayoutRules.Finite(widget.InnerStrokeWidth, 0.07), 0.01, 0.45),
            widget.ShowTitle,
            widget.ShowLegend,
            widget.ShowBorder,
            MediaLayoutRules.Color(widget.Color, "#34d6c4"),
            MediaLayoutRules.Color(widget.SecondaryColor, "#9bc4d5"),
            MediaLayoutRules.Color(widget.TrackColor, "#334147"),
            MediaLayoutRules.Color(widget.TextColor, "#f1f5f6"),
            (widget.Thresholds ?? [])
                .Where(entry => double.IsFinite(entry.Value))
                .OrderBy(entry => entry.Value)
                .Take(8)
                .Select(entry => new MediaWidgetThresholdDescriptor(
                    entry.Value,
                    MediaLayoutRules.Color(entry.Color, "#ffcc66")))
                .ToArray(),
            (widget.Style ?? new MediaWidgetStyle
            {
                ColorMode = (widget.Thresholds?.Count ?? 0) > 0 ? "threshold" : "fixed",
            }).Normalized(MediaLayoutRules.Kind(widget.Kind)));
    }

    private static MediaLayerDescriptor Describe(LayerData layer)
    {
        var file = new FileInfo(layer.Path ?? string.Empty);
        if (!file.Exists)
        {
            throw new ArgumentException(
                $"The media layout references a missing file: {layer.Path}");
        }
        if (file.Length <= 0 || file.Length > MaximumLayerLength)
        {
            throw new ArgumentException(
                "Media panel files must be between 1 byte and 512 MB.");
        }
        string mime = Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            _ => throw new ArgumentException(
                "Media panel supports JPG, PNG, GIF, WebP, MP4, and WebM."),
        };
        using FileStream input = file.OpenRead();
        return new MediaLayerDescriptor(
            file.FullName,
            mime,
            file.Length,
            Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant(),
            MediaLayoutRules.Finite(layer.CenterX, 0.5),
            MediaLayoutRules.Finite(layer.CenterY, 0.5),
            Math.Clamp(MediaLayoutRules.Finite(layer.Width, 0.5), 0.02, 4.0),
            layer.Cover,
            MediaLayoutRules.Fit(layer.Fit),
            Math.Clamp(MediaLayoutRules.Finite(layer.Opacity, 1), 0, 1),
            MediaLayoutRules.Rotation(layer.Rotation));
    }






    private sealed class LayoutData
    {
        public string? Orientation { get; set; }
        public string BackgroundColor { get; set; } = "#000000";
        public List<LayerData>? Layers { get; set; }
        public List<WidgetData>? Widgets { get; set; }
        public List<FontData>? Fonts { get; set; }
    }

    private sealed class FontData
    {
        public string? Key { get; set; }
        public string? Path { get; set; }
    }

    private sealed class LayerData
    {
        public string? Path { get; set; }
        public double CenterX { get; set; } = 0.5;
        public double CenterY { get; set; } = 0.5;
        public double Width { get; set; } = 0.5;
        public bool Cover { get; set; }
        public string? Fit { get; set; }
        public double Opacity { get; set; } = 1;
        public double Rotation { get; set; }
    }

    private sealed class WidgetData
    {
        public MediaWidgetStyle? Style { get; set; }
        public string? Id { get; set; }
        public string? Kind { get; set; }
        public string? Metric { get; set; }
        public string? SecondaryMetric { get; set; }
        public string? Title { get; set; }
        public string? SecondaryTitle { get; set; }
        public string? Text { get; set; }
        public double CenterX { get; set; } = 0.5;
        public double CenterY { get; set; } = 0.5;
        public double Width { get; set; } = 0.35;
        public double Height { get; set; } = 0.22;
        public double Minimum { get; set; }
        public double Maximum { get; set; } = 100;
        public double StrokeWidth { get; set; } = 0.09;
        public double InnerStrokeWidth { get; set; } = 0.07;
        public bool ShowTitle { get; set; } = true;
        public bool ShowLegend { get; set; } = true;
        public bool ShowBorder { get; set; }
        public string? Color { get; set; }
        public string? SecondaryColor { get; set; }
        public string? TrackColor { get; set; }
        public string? TextColor { get; set; }
        public List<WidgetThresholdData>? Thresholds { get; set; }
    }

    private sealed class WidgetThresholdData
    {
        public double Value { get; set; }
        public string? Color { get; set; }
    }
}

internal sealed record MediaFontDescriptor(
    string Key,
    string Path,
    string Mime,
    long Length,
    string Sha256);

internal sealed record MediaLayerDescriptor(
    string Path,
    string Mime,
    long Length,
    string Sha256,
    double CenterX,
    double CenterY,
    double Width,
    bool Cover,
    string Fit,
    double Opacity,
    double Rotation);

internal sealed record MediaWidgetDescriptor(
    string Id,
    string Kind,
    string Metric,
    string SecondaryMetric,
    string Title,
    string SecondaryTitle,
    string Text,
    double CenterX,
    double CenterY,
    double Width,
    double Height,
    double Minimum,
    double Maximum,
    double StrokeWidth,
    double InnerStrokeWidth,
    bool ShowTitle,
    bool ShowLegend,
    bool ShowBorder,
    string Color,
    string SecondaryColor,
    string TrackColor,
    string TextColor,
    IReadOnlyList<MediaWidgetThresholdDescriptor> Thresholds,
    MediaWidgetStyle Style);

internal sealed record MediaWidgetThresholdDescriptor(
    double Value,
    string Color);
