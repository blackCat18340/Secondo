using System.Security.Cryptography;
using System.Text.Json;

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
    IReadOnlyList<MediaLayerDescriptor> Layers)
{
    private const long MaximumLayerLength = 512L * 1024 * 1024;
    private const int MaximumLayers = 12;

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
        if (data?.Layers == null || data.Layers.Count == 0)
        {
            throw new ArgumentException(
                "The media layout has no layers.");
        }
        if (data.Layers.Count > MaximumLayers)
        {
            throw new ArgumentException(
                $"A media layout supports at most {MaximumLayers} layers.");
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
        return new MediaLayoutFile(
            orientation,
            data.Layers.Select(Describe).ToArray());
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
        public List<LayerData>? Layers { get; set; }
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
