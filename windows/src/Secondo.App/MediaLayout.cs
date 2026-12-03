namespace Secondo.App;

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

internal sealed record MediaWidgetThreshold
{
    internal double Value { get; init; }
    internal string Color { get; init; } = "#ffcc66";
}

/// <summary>One live computer-status component placed on a media panel.</summary>
internal sealed record MediaWidget
{
    internal MediaWidgetStyle Style { get; init; } = new();
    internal string Id { get; init; } = Guid.NewGuid().ToString("N");
    internal string Kind { get; init; } = "value";
    internal string Metric { get; init; } = "cpu.usage";
    internal string SecondaryMetric { get; init; } = string.Empty;
    internal string Title { get; init; } = "CPU";
    internal string SecondaryTitle { get; init; } = string.Empty;
    internal string Text { get; init; } = string.Empty;
    internal double CenterX { get; init; } = 0.5;
    internal double CenterY { get; init; } = 0.5;
    internal double Width { get; init; } = 0.35;
    internal double Height { get; init; } = 0.22;
    internal double Minimum { get; init; }
    internal double Maximum { get; init; } = 100;
    internal double StrokeWidth { get; init; } = 0.09;
    internal double InnerStrokeWidth { get; init; } = 0.07;
    internal bool ShowTitle { get; init; } = true;
    internal bool ShowLegend { get; init; } = true;
    internal bool ShowBorder { get; init; }
    internal string Color { get; init; } = "#34d6c4";
    internal string SecondaryColor { get; init; } = "#9bc4d5";
    internal string TrackColor { get; init; } = "#334147";
    internal string TextColor { get; init; } = "#f1f5f6";
    internal IReadOnlyList<MediaWidgetThreshold> Thresholds { get; init; } =
        Array.Empty<MediaWidgetThreshold>();
}

/// <summary>
/// A complete media panel composition: a canvas orientation and the layers
/// drawn on it, bottom first.
/// </summary>
internal sealed record MediaLayout
{
    /// <summary>portrait, landscape, or either with a "reverse-" prefix.</summary>
    internal string Orientation { get; init; } = "portrait";
    internal string BackgroundColor { get; init; } = "#000000";

    internal IReadOnlyList<MediaLayer> Layers { get; init; } =
        Array.Empty<MediaLayer>();

    internal IReadOnlyList<MediaWidget> Widgets { get; init; } =
        Array.Empty<MediaWidget>();

    /// <summary>
    /// The saved layout this came from, so reopening the editor lands back
    /// on it instead of looking like nothing was ever chosen. Empty when the
    /// composition was never saved, which is the normal case.
    /// </summary>
    internal string LayoutId { get; init; } = string.Empty;

    /// <summary>The exact layout JSON handed to Host, shared with validation tests.</summary>
    internal object ToSessionData() => new
    {
        orientation = Orientation,
        backgroundColor = BackgroundColor,
        layers = Layers.Select(layer => new
        {
            path = layer.Path,
            centerX = layer.CenterX,
            centerY = layer.CenterY,
            width = layer.Width,
            cover = layer.Cover,
            fit = layer.Fit,
            opacity = layer.Opacity,
            rotation = layer.Rotation,
        }).ToArray(),
        widgets = Widgets.Select(MediaWidgetData.From).ToArray(),
        // Only the files the widgets name; the host sends each to the receiver.
        fonts = Widgets.Select(widget => widget.Style.FontFamily).Distinct(StringComparer.Ordinal)
            .Select(MediaFonts.Find).OfType<MediaFonts.Font>()
            .Select(font => new { key = font.Key, path = font.Path }).ToArray(),
    };

    internal bool IsEmpty => Layers.Count == 0 && Widgets.Count == 0;

    /// <summary>Whether both draw the same thing, whichever saved layout they name.</summary>
    internal bool SameContent(MediaLayout other) =>
        JsonSerializer.Serialize(Normalized().ToSessionData())
            == JsonSerializer.Serialize(other.Normalized().ToSessionData());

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
        var widgetIds = new HashSet<string>(StringComparer.Ordinal);
        return new MediaLayout
        {
            Orientation = NormalizeOrientation(Orientation),
            BackgroundColor = VirtualDeckColor.TryParse(BackgroundColor, out int background) ? VirtualDeckColor.Hex(background) : "#000000",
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
                    Fit = MediaLayoutRules.Fit(layer.Fit),
                    Opacity = Math.Clamp(
                        double.IsFinite(layer.Opacity) ? layer.Opacity : 1,
                        0,
                        1),
                    Rotation = MediaLayoutRules.Rotation(layer.Rotation),
                })
                .Take(MaximumLayers)
                .ToArray(),
            Widgets = Widgets
                .Select(NormalizeWidget)
                .Select(widget => widgetIds.Add(widget.Id)
                    ? widget
                    : widget with { Id = Guid.NewGuid().ToString("N") })
                .Take(MaximumWidgets)
                .ToArray(),
        };
    }

    // ponytail: a flat cap, not a byte budget. Every layer is an animation
    // the receiver decodes at once, and phones run out of decoders long
    // before they run out of storage.
    internal const int MaximumLayers = 12;
    internal const int MaximumWidgets = 24;

    private static MediaWidget NormalizeWidget(MediaWidget widget)
    {
        string kind = MediaLayoutRules.Kind(widget.Kind);
        double width = Math.Clamp(MediaLayoutRules.Finite(widget.Width, 0.35), 0.04, 2);
        double minimum = double.IsFinite(widget.Minimum)
            ? widget.Minimum
            : 0;
        double maximum = double.IsFinite(widget.Maximum)
            ? widget.Maximum
            : 100;
        if (maximum <= minimum)
        {
            maximum = minimum + 1;
        }
        return widget with
        {
            Id = Guid.TryParse(widget.Id, out Guid id)
                ? id.ToString("N")
                : Guid.NewGuid().ToString("N"),
            Kind = MediaLayoutRules.Kind(widget.Kind),
            Metric = MediaLayoutRules.Metric(widget.Metric, "cpu.usage"),
            SecondaryMetric = MediaLayoutRules.Metric(
                widget.SecondaryMetric,
                string.Empty),
            Title = MediaLayoutRules.Text(widget.Title, 80),
            SecondaryTitle = MediaLayoutRules.Text(widget.SecondaryTitle, 80),
            Text = MediaLayoutRules.Text(widget.Text, 300),
            Style = widget.Style.Normalized(MediaLayoutRules.Kind(widget.Kind)),
            CenterX = Clamp(widget.CenterX, 0.5),
            CenterY = Clamp(widget.CenterY, 0.5),
            Width = width,
            Height = kind is "ring" or "dual-ring" ? width : kind == "arc" ? width * 105 / 200
                : Math.Clamp(MediaLayoutRules.Finite(widget.Height, 0.22), 0.04, 2),
            Minimum = minimum,
            Maximum = maximum,
            StrokeWidth = Math.Clamp(
                MediaLayoutRules.Finite(widget.StrokeWidth, 0.09),
                0.01,
                0.45),
            InnerStrokeWidth = Math.Clamp(
                MediaLayoutRules.Finite(widget.InnerStrokeWidth, 0.07),
                0.01,
                0.45),
            Color = MediaLayoutRules.Color(widget.Color, "#34d6c4"),
            SecondaryColor = MediaLayoutRules.Color(
                widget.SecondaryColor,
                "#9bc4d5"),
            TrackColor = MediaLayoutRules.Color(widget.TrackColor, "#334147"),
            TextColor = MediaLayoutRules.Color(widget.TextColor, "#f1f5f6"),
            Thresholds = widget.Thresholds
                .Where(entry => double.IsFinite(entry.Value))
                .OrderBy(entry => entry.Value)
                .Select(entry => entry with
                {
                    Color = MediaLayoutRules.Color(entry.Color, "#ffcc66"),
                })
                .Take(8)
                .ToArray(),
        };
    }





    /// <summary>
    /// Folds any angle into 0 to 360 so a layer rotated repeatedly in one
    /// direction does not accumulate an unbounded number.
    /// </summary>
    private static double Clamp(double value, double fallback)
    {
        // Centres may sit slightly outside so a layer can bleed off an edge.
        return double.IsFinite(value)
            ? Math.Clamp(value, -1.0, 2.0)
            : fallback;
    }
}
