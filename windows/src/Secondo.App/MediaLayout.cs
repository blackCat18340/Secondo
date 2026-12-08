namespace Secondo.App;

internal sealed record MediaLayer
{
    internal string Path { get; init; } = string.Empty;

    internal double CenterX { get; init; } = 0.5;

    internal double CenterY { get; init; } = 0.5;

    internal double Width { get; init; } = 0.5;

    internal bool Cover { get; init; }

    internal string Fit { get; init; } = "fit";

    internal double Opacity { get; init; } = 1;

    internal double Rotation { get; init; }
}

internal sealed record MediaWidgetThreshold
{
    internal double Value { get; init; }
    internal string Color { get; init; } = "#ffcc66";
}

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

internal sealed record MediaLayout
{
    internal string Orientation { get; init; } = "portrait";
    internal string BackgroundColor { get; init; } = "#000000";

    internal IReadOnlyList<MediaLayer> Layers { get; init; } =
        Array.Empty<MediaLayer>();

    internal IReadOnlyList<MediaWidget> Widgets { get; init; } =
        Array.Empty<MediaWidget>();

    internal string LayoutId { get; init; } = string.Empty;

    internal const double DefaultDesignAspect = 2400.0 / 1080.0;

    internal double DesignAspect { get; init; }

    internal object ToSessionData() => new
    {
        orientation = Orientation,
        designAspect = DesignAspect,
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
        fonts = Widgets.Select(widget => widget.Style.FontFamily).Distinct(StringComparer.Ordinal)
            .Select(MediaFonts.Find).OfType<MediaFonts.Font>()
            .Select(font => new { key = font.Key, path = font.Path }).ToArray(),
    };

    internal bool IsEmpty => Layers.Count == 0 && Widgets.Count == 0;

    internal bool SameContent(MediaLayout other) =>
        JsonSerializer.Serialize(Normalized().ToSessionData())
            == JsonSerializer.Serialize(other.Normalized().ToSessionData());

    internal bool IsPortrait => Orientation.EndsWith(
        "portrait",
        StringComparison.Ordinal);

    internal bool IsFlipped => Orientation.StartsWith(
        "reverse-",
        StringComparison.Ordinal);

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
            DesignAspect = AspectOrDefault(DesignAspect),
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

    internal static double AspectOrDefault(double aspect) =>
        double.IsFinite(aspect) && aspect is >= 1 and <= 4 ? aspect : DefaultDesignAspect;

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





    private static double Clamp(double value, double fallback)
    {
        return double.IsFinite(value)
            ? Math.Clamp(value, -1.0, 2.0)
            : fallback;
    }
}
