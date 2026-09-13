namespace ScreenBridge.App;

/// <summary>
/// One image, animation, or video placed on a media panel.
/// </summary>
/// <remarks>
/// Geometry is stored relative to the canvas so one layout works on any
/// device resolution and survives a change of orientation.
/// <para>
/// Size is a share of the canvas <em>short edge</em>, which is the one
/// dimension that does not change when the same device turns, so a sticker
/// keeps its physical size in both orientations. The height follows the
/// asset's own proportions at render time, so turning the panel can never
/// stretch it either. Position is the layer's centre, which keeps a
/// composition balanced when the canvas changes shape.
/// </para>
/// </remarks>
internal sealed record MediaLayer
{
    internal string Path { get; init; } = string.Empty;

    /// <summary>Layer centre, 0 to 1 across the canvas.</summary>
    internal double CenterX { get; init; } = 0.5;

    internal double CenterY { get; init; } = 0.5;

    /// <summary>Layer width as a share of the canvas short edge.</summary>
    internal double Width { get; init; } = 0.5;

    /// <summary>
    /// Fills the whole canvas, ignoring <see cref="Width"/> and
    /// <see cref="Rotation"/>. This is what a background uses, and what a
    /// panel showing a single image is.
    /// </summary>
    /// <remarks>
    /// A covering layer reads <see cref="Fit"/> for how it fills, and reads
    /// the centre as the focal point to keep in view when cropping.
    /// </remarks>
    internal bool Cover { get; init; }

    /// <summary>
    /// fit keeps the proportions and leaves letterboxing, crop keeps them and
    /// trims the overflow, fill stretches to the canvas. Ignored unless
    /// <see cref="Cover"/> is set.
    /// </summary>
    /// <remarks>
    /// Defaults to fit: showing the whole asset beats silently cutting a
    /// piece off it.
    /// </remarks>
    internal string Fit { get; init; } = "fit";

    /// <summary>0 is invisible, 1 is fully opaque.</summary>
    internal double Opacity { get; init; } = 1;

    /// <summary>Clockwise degrees about the layer centre.</summary>
    internal double Rotation { get; init; }
}

/// <summary>
/// A complete media panel composition: a canvas orientation and the layers
/// drawn on it, bottom first.
/// </summary>
internal sealed record MediaLayout
{
    /// <summary>portrait, landscape, or either with a "reverse-" prefix.</summary>
    internal string Orientation { get; init; } = "portrait";

    internal IReadOnlyList<MediaLayer> Layers { get; init; } =
        Array.Empty<MediaLayer>();

    /// <summary>
    /// The saved layout this came from, so reopening the editor lands back
    /// on it instead of looking like nothing was ever chosen. Empty when the
    /// composition was never saved, which is the normal case.
    /// </summary>
    internal string LayoutId { get; init; } = string.Empty;

    internal bool IsEmpty => Layers.Count == 0;

    internal bool IsPortrait => Orientation.EndsWith(
        "portrait",
        StringComparison.Ordinal);

    internal bool IsFlipped => Orientation.StartsWith(
        "reverse-",
        StringComparison.Ordinal);

    /// <summary>
    /// Builds an orientation string from the two controls the editor shows.
    /// </summary>
    internal static string ComposeOrientation(bool portrait, bool flipped)
    {
        string axis = portrait ? "portrait" : "landscape";
        return flipped ? "reverse-" + axis : axis;
    }

    internal static string NormalizeOrientation(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "landscape" => "landscape",
            "reverse-portrait" => "reverse-portrait",
            "reverse-landscape" => "reverse-landscape",
            _ => "portrait",
        };
    }

    internal MediaLayout Normalized()
    {
        return new MediaLayout
        {
            Orientation = NormalizeOrientation(Orientation),
            LayoutId = LayoutId?.Trim() ?? string.Empty,
            Layers = Layers
                .Where(layer => !string.IsNullOrWhiteSpace(layer.Path))
                .Select(layer => new MediaLayer
                {
                    Path = layer.Path.Trim(),
                    CenterX = Clamp(layer.CenterX, 0.5),
                    CenterY = Clamp(layer.CenterY, 0.5),
                    Width = Math.Clamp(
                        double.IsFinite(layer.Width) ? layer.Width : 0.5,
                        0.02,
                        4.0),
                    Cover = layer.Cover,
                    Fit = NormalizeFit(layer.Fit),
                    Opacity = Math.Clamp(
                        double.IsFinite(layer.Opacity) ? layer.Opacity : 1,
                        0,
                        1),
                    Rotation = NormalizeRotation(layer.Rotation),
                })
                .Take(MaximumLayers)
                .ToArray(),
        };
    }

    // ponytail: a flat cap, not a byte budget. Every layer is an animation
    // the receiver decodes at once, and phones run out of decoders long
    // before they run out of storage.
    internal const int MaximumLayers = 12;

    internal static string NormalizeFit(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "crop" => "crop",
            "fill" => "fill",
            _ => "fit",
        };
    }

    /// <summary>
    /// Folds any angle into 0 to 360 so a layer rotated repeatedly in one
    /// direction does not accumulate an unbounded number.
    /// </summary>
    internal static double NormalizeRotation(double degrees)
    {
        if (!double.IsFinite(degrees))
        {
            return 0;
        }
        double wrapped = degrees % 360;
        return wrapped < 0 ? wrapped + 360 : wrapped;
    }

    private static double Clamp(double value, double fallback)
    {
        // Centres may sit slightly outside so a layer can bleed off an edge.
        return double.IsFinite(value)
            ? Math.Clamp(value, -1.0, 2.0)
            : fallback;
    }
}
