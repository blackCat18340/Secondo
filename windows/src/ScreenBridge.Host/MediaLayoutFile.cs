using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host;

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
        };
    }

    private static MediaWidgetDescriptor Describe(WidgetData widget)
    {
        string kind = NormalizeKind(widget.Kind);
        double width = Math.Clamp(Finite(widget.Width, 0.35), 0.04, 2);
        double minimum = Finite(widget.Minimum, 0);
        double maximum = Finite(widget.Maximum, 100);
        if (maximum <= minimum)
        {
            maximum = minimum + 1;
        }
        return new MediaWidgetDescriptor(
            NormalizeId(widget.Id),
            NormalizeKind(widget.Kind),
            NormalizeMetric(widget.Metric, "cpu.usage"),
            NormalizeMetric(widget.SecondaryMetric, string.Empty),
            Trim(widget.Title, 80),
            Trim(widget.SecondaryTitle, 80),
            Trim(widget.Text, 300),
            Math.Clamp(Finite(widget.CenterX, 0.5), -1, 2),
            Math.Clamp(Finite(widget.CenterY, 0.5), -1, 2),
            width,
            kind is "ring" or "dual-ring" ? width : kind == "arc" ? width * 105 / 200
                : Math.Clamp(Finite(widget.Height, 0.22), 0.04, 2),
            minimum,
            maximum,
            Math.Clamp(Finite(widget.StrokeWidth, 0.09), 0.01, 0.45),
            Math.Clamp(Finite(widget.InnerStrokeWidth, 0.07), 0.01, 0.45),
            widget.ShowTitle,
            widget.ShowLegend,
            widget.ShowBorder,
            NormalizeColor(widget.Color, "#34d6c4"),
            NormalizeColor(widget.SecondaryColor, "#9bc4d5"),
            NormalizeColor(widget.TrackColor, "#334147"),
            NormalizeColor(widget.TextColor, "#f1f5f6"),
            (widget.Thresholds ?? [])
                .Where(entry => double.IsFinite(entry.Value))
                .OrderBy(entry => entry.Value)
                .Take(8)
                .Select(entry => new MediaWidgetThresholdDescriptor(
                    entry.Value,
                    NormalizeColor(entry.Color, "#ffcc66")))
                .ToArray(),
            (widget.Style ?? new MediaWidgetStyle
            {
                ColorMode = (widget.Thresholds?.Count ?? 0) > 0 ? "threshold" : "fixed",
            }).Normalized(NormalizeKind(widget.Kind)));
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
            Finite(layer.CenterX, 0.5),
            Finite(layer.CenterY, 0.5),
            Math.Clamp(Finite(layer.Width, 0.5), 0.02, 4.0),
            layer.Cover,
            NormalizeFit(layer.Fit),
            Math.Clamp(Finite(layer.Opacity, 1), 0, 1),
            NormalizeRotation(layer.Rotation));
    }

    private static double Finite(double value, double fallback)
    {
        return double.IsFinite(value) ? value : fallback;
    }

    private static string NormalizeId(string? value)
    {
        return Guid.TryParse(value, out Guid id)
            ? id.ToString("N")
            : Guid.NewGuid().ToString("N");
    }

    private static string NormalizeKind(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "ring" => "ring",
            "dual-ring" => "dual-ring",
            "arc" => "arc",
            "bar" => "bar",
            "chart" => "chart",
            "text" => "text",
            _ => "value",
        };
    }

    private static string NormalizeMetric(string? value, string fallback)
    {
        string metric = value?.Trim().ToLowerInvariant() ?? string.Empty;
        return metric.Length is > 0 and <= 80 ? metric : fallback;
    }

    private static string NormalizeColor(string? value, string fallback)
    {
        string color = value?.Trim() ?? string.Empty;
        return color.Length == 7
            && color[0] == '#'
            && color[1..].All(Uri.IsHexDigit)
                ? color.ToLowerInvariant()
                : fallback;
    }

    private static string Trim(string? value, int maximumLength)
    {
        string text = value?.Trim() ?? string.Empty;
        return text.Length <= maximumLength ? text : text[..maximumLength];
    }

    private static string NormalizeFit(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "crop" => "crop",
            "fill" => "fill",
            _ => "fit",
        };
    }

    private static double NormalizeRotation(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return 0;
        }
        double wrapped = degrees % 360;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }

    private sealed class LayoutData
    {
        public string? Orientation { get; set; }
        public string BackgroundColor { get; set; } = "#000000";
        public List<LayerData>? Layers { get; set; }
        public List<WidgetData>? Widgets { get; set; }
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
