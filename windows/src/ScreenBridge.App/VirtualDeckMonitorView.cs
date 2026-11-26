namespace ScreenBridge.App;

/// <summary>
/// A monitor key as key art: the metric's mark and name, the reading as the
/// largest thing on the LCD, and the history, bar or gauge in the key's
/// colour.
/// </summary>
/// <remarks>
/// The receiver's DeckMetricPainter draws the same thing from the same
/// fractions of the LCD's short side, so a key looks alike on the phone, the
/// desktop deck and in the editor. Four styles were kept in review: history,
/// bar, plain text and an arc gauge. Ring and dual ring were dropped; a key
/// saved with either draws as the arc, which reads the same. Wide text and
/// arc keys stack the mark over the name in a left column; the rest run the
/// name along the top and keep the foot free for the history or the bar.
/// </remarks>
internal sealed class VirtualDeckMonitorView : FrameworkElement
{
    private readonly VirtualDeckMonitorState _state;
    private readonly Color _accent;
    private readonly bool _showLabel;
    private static readonly Typeface NameFace = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface FigureFace = new(new FontFamily("Cascadia Mono, Consolas"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    internal VirtualDeckMonitorView(VirtualDeckMonitorState state, string color,
        bool showLabel = true)
    {
        _state = state;
        _accent = ColorFor(color, Color.FromRgb(0x34, 0xD6, 0xC4));
        _showLabel = showLabel;
        IsHitTestVisible = false;
    }

    internal static string Kind(string value) => value.ToLowerInvariant() switch
    {
        "bar" or "linear" or "linear-bar" => "linear-bar",
        "chart" or "mini-chart" or "sparkline" => "sparkline",
        "ring" or "circle" or "circular-ring" or "dualring" or "dual-ring" or "arc" => "arc",
        _ => "text",
    };

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double u = Math.Min(w, h);
        string kind = Kind(_state.Visualization);
        // A gauge beside the name takes about twice the key's height across.
        // On a key narrower than that (a 3x2 key) it ran into the name and off
        // the edge, so there it sits under the name instead. The receiver's
        // painter uses the same rule.
        bool wide = w > h * (kind == "arc" ? 2.0 : 1.35);
        bool stacked = wide && kind is "text" or "arc";
        double column = u * 1.08;
        Brush accent = Frozen(new SolidColorBrush(_accent));
        // The old teal-grey default reads as a stain on the LCD; it and an
        // unset track draw the neutral one.
        Color neutral = Color.FromRgb(0x2E, 0x2E, 0x33);
        Brush track = Frozen(new SolidColorBrush(_state.TrackColor.Equals("#2B393F", StringComparison.OrdinalIgnoreCase)
            ? neutral : ColorFor(_state.TrackColor, neutral)));
        bool valid = _state.Value.HasValue && double.IsFinite(_state.Value.Value);
        double f = Fraction(_state.Value);

        if (kind == "sparkline") DrawHistory(drawing, w, h, h * (wide ? .42 : .30));
        else if (kind == "linear-bar")
        {
            double t = u * (wide ? .10 : .077), side = u * (wide ? .15 : .13);
            double bottom = h - u * (wide ? .15 : .14);
            var bar = new Rect(side, bottom - t, Math.Max(1, w - side * 2), t);
            drawing.DrawRoundedRectangle(track, null, bar, t / 2, t / 2);
            if (valid && f > 0)
                drawing.DrawRoundedRectangle(accent, null, new Rect(bar.X, bar.Y, bar.Width * f, t), t / 2, t / 2);
        }

        Point? pin = null;
        double opening = 0;
        if (kind == "arc")
        {
            Point center = wide
                ? new Point(column + (w - column) / 2, h / 2 + u * .077)
                : new Point(w / 2, u * .69);
            double r = u * (wide ? .42 : .32), stroke = u * (wide ? .09 : .077);
            opening = (r - stroke / 2) * 2;
            Gauge(drawing, center, r, stroke, 240, track);
            if (valid && f > 0) Gauge(drawing, center, r, stroke, 240 * f, accent);
            pin = new Point(center.X - u * (wide ? .064 : .05), center.Y);
        }
        else if (kind == "text")
        {
            pin = wide ? new Point(column + (w - column) / 2 - u * .077, h / 2) : new Point(w / 2, u * .59);
        }

        // The reading, measured before the name: on a wide key they share the
        // top row, and the name runs up to where the reading starts.
        double size = kind switch
        {
            "arc" => u * (wide ? .31 : .24),
            "text" => u * (wide ? .51 : .36),
            "linear-bar" => u * (wide ? .36 : .27),
            _ => u * (wide ? .36 : .28),
        };
        string format = $"F{Math.Clamp(_state.Decimals, 0, 3)}";
        string figure = valid ? _state.Value!.Value.ToString(format, CultureInfo.InvariantCulture) : "—";
        FormattedText digits = Figure(figure, size);
        string unit = (_state.Unit ?? string.Empty).Trim();
        FormattedText? suffix = valid && unit.Length > 0 ? Figure(unit, size * .45) : null;
        double total = digits.WidthIncludingTrailingWhitespace + (suffix?.WidthIncludingTrailingWhitespace ?? 0);
        // Inside a gauge the reading has the ring's opening and no more: a
        // long one (a four-digit clock and its MHz) shrinks to fit rather than
        // running over the ring. The receiver's painter does the same.
        if (opening > 0 && total > opening * .85)
        {
            size *= opening * .85 / total;
            digits = Figure(figure, size);
            suffix = suffix == null ? null : Figure(unit, size * .45);
            total = digits.WidthIncludingTrailingWhitespace + (suffix?.WidthIncludingTrailingWhitespace ?? 0);
        }

        // The name and the metric's mark.
        string label = _showLabel ? _state.Label : string.Empty;
        if (stacked)
        {
            double g = u * .38, gap = u * .077;
            FormattedText? name = label.Length > 0 ? Caption(label, u * .17, column - u * .1) : null;
            double top = (h - g - (name == null ? 0 : gap + name.Height)) / 2;
            DrawMark(drawing, new Rect(column / 2 - g / 2, top, g, g), accent);
            if (name != null) DrawShadowed(drawing, name, new Point(column / 2 - name.Width / 2, top + g + gap));
        }
        else if (wide)
        {
            double g = u * .23, x = u * .15, y = u * .115;
            DrawMark(drawing, new Rect(x, y, g, g), accent);
            if (label.Length > 0)
            {
                double start = x + g + u * .077;
                FormattedText name = Caption(label, u * .17, Math.Max(1, w - u * .18 - total - u * .1 - start));
                DrawShadowed(drawing, name, new Point(start, y + g / 2 - name.Height / 2));
            }
        }
        else
        {
            double g = u * .17, y = u * .09;
            FormattedText? name = label.Length > 0 ? Caption(label, u * .14, Math.Max(1, w - g - u * .2)) : null;
            double row = g + (name == null ? 0 : u * .05 + name.WidthIncludingTrailingWhitespace);
            double x = w / 2 - row / 2;
            DrawMark(drawing, new Rect(x, y, g, g), accent);
            if (name != null) DrawShadowed(drawing, name, new Point(x + g + u * .05, y + g / 2 - name.Height / 2));
        }

        // The reading: the number large, the unit small off its right edge.
        Point at = pin is Point p
            ? new Point(p.X - digits.WidthIncludingTrailingWhitespace / 2, p.Y - digits.Height / 2)
            : wide
                ? new Point(w - u * .18 - total, u * .10)
                : new Point(w / 2 - total / 2, u * (kind == "linear-bar" ? .35 : .33));
        DrawShadowed(drawing, digits, at);
        if (suffix != null)
        {
            DrawShadowed(drawing, suffix, new Point(at.X + digits.WidthIncludingTrailingWhitespace,
                at.Y + digits.Baseline - suffix.Baseline), UnitInk);
        }
    }

    /// <summary>The history as a filled area, edge to edge across the foot.</summary>
    private void DrawHistory(DrawingContext drawing, double w, double h, double rise)
    {
        double[] values = _state.History.Where(double.IsFinite).ToArray();
        if (values.Length < 2) return;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(new Point(0, h), true, true);
            for (int index = 0; index < values.Length; index++)
            {
                path.LineTo(new Point(index * w / (values.Length - 1), h - Fraction(values[index]) * rise), true, true);
            }
            path.LineTo(new Point(w, h), true, true);
        }
        geometry.Freeze();
        var fill = new LinearGradientBrush(
            Color.FromArgb(191, _accent.R, _accent.G, _accent.B),
            Color.FromArgb(20, _accent.R, _accent.G, _accent.B),
            new Point(0, 0), new Point(0, 1))
        { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, h - rise), EndPoint = new Point(0, h) };
        drawing.DrawGeometry(Frozen(fill), null, geometry);
    }

    /// <summary>A 240 degree gauge opening at the bottom, swept clockwise.</summary>
    private static void Gauge(DrawingContext drawing, Point center, double radius, double width,
        double sweep, Brush color)
    {
        if (sweep <= 0 || radius <= 0) return;
        Point At(double angle) => new(center.X + radius * Math.Cos(angle * Math.PI / 180),
            center.Y + radius * Math.Sin(angle * Math.PI / 180));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(150), false, false);
            path.ArcTo(At(150 + sweep), new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        drawing.DrawGeometry(null, new Pen(color, width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        }, geometry);
    }

    /// <summary>The sensor's drawing, from the set every other key draws from.</summary>
    private void DrawMark(DrawingContext drawing, Rect bounds, Brush color)
    {
        if (VirtualDeckGlyphs.Shape(VirtualDeckMonitorIdentity.DeckIcon(_state.Metric))
            is not Geometry shape || shape.IsEmpty()) return;
        Rect ink = shape.Bounds;
        double side = Math.Max(ink.Width, ink.Height);
        if (side <= 0) return;
        double scale = Math.Min(bounds.Width, bounds.Height) / side;
        drawing.PushTransform(new TranslateTransform(
            bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        drawing.PushTransform(new TranslateTransform(
            -ink.X - ink.Width / 2, -ink.Y - ink.Height / 2));
        drawing.DrawGeometry(color, null, shape);
        drawing.Pop(); drawing.Pop(); drawing.Pop();
    }

    private FormattedText Caption(string text, double size, double maximumWidth) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, NameFace, Math.Max(1, size),
            Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, maximumWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    private static readonly Brush UnitInk = Frozen(new SolidColorBrush(Color.FromArgb(0xC7, 0xFF, 0xFF, 0xFF)));

    private FormattedText Figure(string text, double size) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FigureFace, Math.Max(1, size),
            Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static readonly Brush ShadowInk = Frozen(new SolidColorBrush(Color.FromArgb(0xF2, 0, 0, 0)));

    /// <summary>Text over a one-pixel shadow, as every key title is.</summary>
    private static void DrawShadowed(DrawingContext drawing, FormattedText text, Point at, Brush? ink = null)
    {
        text.SetForegroundBrush(ShadowInk);
        drawing.DrawText(text, new Point(at.X, at.Y + 1));
        text.SetForegroundBrush(ink ?? Brushes.White);
        drawing.DrawText(text, at);
    }

    private double Fraction(double? value) =>
        value.HasValue && double.IsFinite(value.Value) && _state.Maximum > _state.Minimum
            ? Math.Clamp((value.Value - _state.Minimum) /
                (_state.Maximum - _state.Minimum), 0, 1)
            : 0;

    private static Color ColorFor(string value, Color fallback)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch (Exception error) when (error is FormatException or NullReferenceException or NotSupportedException)
        {
            return fallback;
        }
    }

    private static T Frozen<T>(T brush) where T : Freezable
    {
        brush.Freeze();
        return brush;
    }
}
