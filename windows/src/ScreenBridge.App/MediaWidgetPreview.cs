namespace ScreenBridge.App;

internal sealed class MediaWidgetPreview : FrameworkElement
{
    private readonly MediaWidget _widget;
    private readonly IReadOnlyDictionary<string, double> _metrics;
    private readonly double[] _history;
    private MediaWidgetStyle WidgetStyle => _widget.Style;

    internal MediaWidgetPreview(MediaWidget widget,
        IReadOnlyDictionary<string, double> metrics, double[] history)
    {
        _widget = widget;
        _metrics = metrics;
        _history = history;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double width = ActualWidth, height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        Rect graphic = MediaWidgetGeometry.GraphicBox(_widget, width, height);
        double value = _metrics.GetValueOrDefault(_widget.Metric, double.NaN);
        double secondary = _metrics.GetValueOrDefault(_widget.SecondaryMetric, double.NaN);
        double centerValue = _metrics.GetValueOrDefault(
            string.IsNullOrEmpty(WidgetStyle.CenterMetric) ? _widget.Metric : WidgetStyle.CenterMetric, double.NaN);
        Brush color = ColorFor(value);
        Brush secondaryColor = BrushFor(WidgetStyle.InnerColorFor(secondary, _widget.SecondaryColor));
        Brush centerColor = BrushFor(WidgetStyle.CenterColorFor(centerValue, _widget.TextColor));
        Brush track = BrushFor(_widget.TrackColor);
        Brush textColor = BrushFor(_widget.TextColor);
        double font = Math.Min(width, height) * WidgetStyle.FontSize;
        bool gauge = MediaWidgetGeometry.Gauge(_widget);
        Rect border = gauge ? graphic : new Rect(0, 0, width, height);
        double radius = WidgetStyle.BorderRadius;
        if (!gauge && (_widget.Kind != "text" || _widget.ShowBorder))
        {
            drawing.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xad, 15, 25, 28)),
                null, border, radius, radius);
        }
        if (_widget.ShowBorder)
        {
            var pen = new Pen(BrushFor(WidgetStyle.BorderColor), WidgetStyle.BorderWidth);
            if (MediaWidgetGeometry.Round(_widget))
                drawing.DrawEllipse(null, pen,
                    new Point(graphic.X + graphic.Width / 2, graphic.Y + graphic.Height / 2),
                    graphic.Width / 2, graphic.Height / 2);
            else drawing.DrawRoundedRectangle(null, pen, border, radius, radius);
        }
        if (!gauge) drawing.PushClip(new RectangleGeometry(border));
        if (_widget.ShowTitle && _widget.Kind != "text")
        {
            double size = font * 0.36;
            Text(drawing, _widget.Title, gauge ? graphic : border,
                gauge ? graphic.Top - size * 0.85 : height * 0.10,
                size, textColor, gauge ? "center" : WidgetStyle.Alignment, 700);
        }
        string formatted = Format(_widget.Metric, value);
        switch (_widget.Kind)
        {
            case "ring":
            case "dual-ring":
            {
                bool dual = _widget.Kind == "dual-ring";
                double diameter = graphic.Width;
                double thickness = diameter * _widget.StrokeWidth;
                double ringRadius = diameter * (dual ? 73.0 / 150 : 0.48) - thickness / 2;
                var center = new Point(graphic.X + diameter / 2, graphic.Y + diameter / 2);
                Arc(drawing, center, ringRadius, thickness, -90, 360, track);
                Arc(drawing, center, ringRadius, thickness, -90, Fraction(value) * 360, color);
                if (dual)
                {
                    double innerThickness = diameter * _widget.InnerStrokeWidth;
                    double innerRadius = Math.Max(diameter * 0.02, Math.Min(diameter * 46 / 150,
                        ringRadius - thickness / 2 - innerThickness / 2 - diameter * 4 / 150));
                    Arc(drawing, center, innerRadius, innerThickness, -90, 360, track);
                    Arc(drawing, center, innerRadius, innerThickness,
                        -90, (double.IsFinite(secondary)
                            ? Math.Clamp(secondary / WidgetStyle.InnerMaximum, 0, 1) : 0) * 360, secondaryColor);
                    string centerMetric = string.IsNullOrEmpty(WidgetStyle.CenterMetric)
                        ? _widget.Metric : WidgetStyle.CenterMetric;
                    Text(drawing, Format(centerMetric, centerValue), graphic,
                        center.Y - font * WidgetStyle.GraphicSize * 0.12,
                        font * WidgetStyle.GraphicSize * 0.61, centerColor, "center");
                    Text(drawing, WidgetStyle.CenterLabel, graphic,
                        center.Y + font * WidgetStyle.GraphicSize * 0.38,
                        font * WidgetStyle.GraphicSize * 0.23, textColor, "center");
                    if (_widget.ShowLegend)
                        Legend(drawing, graphic, font * WidgetStyle.GraphicSize * 0.28,
                            formatted, Format(_widget.SecondaryMetric, secondary), color, secondaryColor);
                }
                else Text(drawing, formatted, graphic, center.Y,
                    font * WidgetStyle.GraphicSize * 0.7, textColor, "center");
                break;
            }
            case "arc":
            {
                double unit = graphic.Width / 200;
                double thickness = graphic.Width * _widget.StrokeWidth;
                var center = new Point(graphic.X + graphic.Width / 2, graphic.Y + 91 * unit);
                double arcRadius = 85 * unit;
                Arc(drawing, center, arcRadius, thickness, 180, 180, track);
                Arc(drawing, center, arcRadius, thickness, 180, Fraction(value) * 180, color);
                Text(drawing, formatted, graphic, graphic.Top + graphic.Height * 0.68,
                    font * WidgetStyle.GraphicSize * 0.62, textColor, "center");
                break;
            }
            case "bar":
            {
                double pad = graphic.Height / 2;
                double y = graphic.Y + pad;
                drawing.DrawLine(RoundPen(track, graphic.Height),
                    new Point(graphic.Left + pad, y), new Point(graphic.Right - pad, y));
                if (Fraction(value) > 0)
                    drawing.DrawLine(RoundPen(color, graphic.Height), new Point(graphic.Left + pad, y),
                        new Point(graphic.Left + pad + Math.Max(0, graphic.Width - graphic.Height) * Fraction(value), y));
                Text(drawing, formatted, border, height * 0.30, font, textColor, WidgetStyle.Alignment);
                break;
            }
            case "chart":
                DrawChart(drawing, graphic, color);
                Text(drawing, formatted, border, height * 0.23, font, textColor, WidgetStyle.Alignment);
                break;
            case "text":
                if (MediaWidgetGeometry.Rule(_widget))
                    drawing.DrawLine(new Pen(textColor, MediaWidgetGeometry.RuleBox(_widget, width, height).Height),
                        new Point(0, height / 2), new Point(width, height / 2));
                else Text(drawing, _widget.Text, border, height / 2, font, textColor, WidgetStyle.Alignment);
                break;
            default:
                Text(drawing, formatted, border, height / 2, font, textColor, WidgetStyle.Alignment);
                break;
        }
        if (!string.IsNullOrEmpty(WidgetStyle.Caption))
        {
            double size = font * 0.32;
            Text(drawing, WidgetStyle.Caption, gauge ? graphic : border,
                gauge ? graphic.Bottom + size : height * 0.90,
                size, textColor, gauge ? "center" : WidgetStyle.Alignment, 400);
        }
        if (!gauge) drawing.Pop();
    }

    private void Legend(DrawingContext drawing, Rect graphic, double size,
        string outerValue, string innerValue, Brush outerColor, Brush innerColor)
    {
        string outerLabel = string.IsNullOrEmpty(WidgetStyle.OuterLabel) ? _widget.Title : WidgetStyle.OuterLabel;
        string[] labels = [outerLabel, _widget.SecondaryTitle];
        string[] values = [outerValue, innerValue];
        double width = 0;
        for (int i = 0; i < 2; i++)
            width = Math.Max(width, Measure(labels[i] + "  " + values[i], size, 550, outerColor).Width + size * 1.3);
        width = Math.Min(Math.Max(width, size * 2), graphic.Width);
        double rowHeight = size * 1.45;
        double x = graphic.Left + (graphic.Width - width) / 2;
        double y = graphic.Bottom + size * 0.8;
        if (WidgetStyle.LegendPosition == "top") y = graphic.Top - rowHeight * 2 - size * 0.8;
        if (WidgetStyle.LegendPosition is "left" or "right")
        {
            x = WidgetStyle.LegendPosition == "left" ? graphic.Left - width - size : graphic.Right + size;
            y = graphic.Top + graphic.Height / 2 - rowHeight;
        }
        for (int i = 0; i < 2; i++)
        {
            Brush color = i == 0 ? outerColor : innerColor;
            double cy = y + rowHeight * (i + 0.5);
            drawing.DrawEllipse(color, null, new Point(x + size * 0.3, cy), size * 0.275, size * 0.275);
            var area = new Rect(x + size * 0.9, y, Math.Max(1, width - size * 0.9), rowHeight * 2);
            Text(drawing, labels[i] + "  " + values[i], area, cy, size, color, "left", 550, false);
        }
    }

    private void DrawChart(DrawingContext drawing, Rect graphic, Brush color)
    {
        if (_history.Length < 2) return;
        double thickness = Math.Max(1, graphic.Width * _widget.StrokeWidth);
        double top = graphic.Top + thickness / 2, bottom = graphic.Bottom - thickness / 2;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            var segment = new List<Point>();
            void Flush()
            {
                if (segment.Count < 2) { segment.Clear(); return; }
                path.BeginFigure(segment[0], false, false);
                for (int i = 1; i < segment.Count; i++)
                {
                    Point a = segment[i - 1], b = segment[i];
                    double dx = (b.X - a.X) / 3;
                    path.BezierTo(new Point(a.X + dx, a.Y), new Point(b.X - dx, b.Y), b, true, false);
                }
                segment.Clear();
            }
            for (int i = 0; i < _history.Length; i++)
            {
                if (!double.IsFinite(_history[i])) { Flush(); continue; }
                segment.Add(new Point(graphic.Left + i * graphic.Width / (_history.Length - 1),
                    bottom - (bottom - top) * Fraction(_history[i])));
            }
            Flush();
        }
        drawing.DrawGeometry(null, RoundPen(color, thickness), geometry);
    }

    private static void Arc(DrawingContext drawing, Point center, double radius,
        double thickness, double start, double sweep, Brush color)
    {
        if (sweep <= 0 || radius <= 0) return;
        Pen pen = RoundPen(color, thickness);
        if (sweep >= 359.999) { drawing.DrawEllipse(null, pen, center, radius, radius); return; }
        Point At(double angle) => new(center.X + radius * Math.Cos(angle * Math.PI / 180),
            center.Y + radius * Math.Sin(angle * Math.PI / 180));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(start), false, false);
            path.ArcTo(At(start + sweep), new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, true, false);
        }
        drawing.DrawGeometry(null, pen, geometry);
    }

    private FormattedText Measure(string text, double size, int weight, Brush color)
    {
        string family = WidgetStyle.FontFamily switch
        {
            "sans" => "Arial", "mono" => "Cascadia Mono, Consolas", "serif" => "Georgia", _ => "Segoe UI",
        };
        return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily(family), FontStyles.Normal,
                weight == 700 ? FontWeights.Bold : weight == 400 ? FontWeights.Normal : FontWeights.Medium,
                FontStretches.Normal), Math.Max(1, size), color, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private void Text(DrawingContext drawing, string text, Rect area, double cy,
        double size, Brush color, string alignment, int? weight = null, bool padding = true)
    {
        if (string.IsNullOrEmpty(text)) return;
        var formatted = Measure(text, size, weight ?? WidgetStyle.FontWeight, color);
        double pad = padding && alignment != "center" ? size * 0.32 : 0;
        double maximum = Math.Max(1, area.Width - pad * 2);
        if (_widget.Kind == "text" && text == _widget.Text)
        {
            formatted.MaxTextWidth = maximum;
            formatted.Trimming = TextTrimming.None;
            formatted.TextAlignment = alignment == "right" ? TextAlignment.Right
                : alignment == "center" ? TextAlignment.Center : TextAlignment.Left;
            drawing.DrawText(formatted, new Point(area.Left + pad, cy - formatted.Height / 2));
            return;
        }
        if (formatted.Width > maximum) formatted.SetFontSize(Math.Max(1, size * maximum / formatted.Width));
        double x = alignment == "right" ? area.Right - pad - formatted.Width
            : alignment == "center" ? area.Left + (area.Width - formatted.Width) / 2 : area.Left + pad;
        drawing.DrawText(formatted, new Point(x, cy - formatted.Height / 2));
    }

    private double Fraction(double value) => double.IsFinite(value)
        ? Math.Clamp((value - _widget.Minimum) / (_widget.Maximum - _widget.Minimum), 0, 1) : 0;

    private Brush ColorFor(double value)
    {
        string color = _widget.Color;
        if (WidgetStyle.ColorMode == "threshold" && double.IsFinite(value))
            foreach (MediaWidgetThreshold threshold in _widget.Thresholds.OrderBy(entry => entry.Value))
                if (value >= threshold.Value) color = threshold.Color;
        return BrushFor(color);
    }

    private static Brush BrushFor(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Pen RoundPen(Brush brush, double width) => new(brush, Math.Max(1, width))
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
    };

    internal static string Format(string metric, double value)
    {
        if (!double.IsFinite(value)) return "—";
        string unit = metric.EndsWith("temperature", StringComparison.Ordinal) ? " °C"
            : metric.EndsWith("usage", StringComparison.Ordinal) ? "%"
            : metric.EndsWith("power", StringComparison.Ordinal) ? " W"
            : metric.EndsWith("clock", StringComparison.Ordinal) ? " MHz"
            : metric.StartsWith("memory.", StringComparison.Ordinal) ? " GB"
            : metric.StartsWith("network.", StringComparison.Ordinal) ? " Mbps" : string.Empty;
        string format = metric.StartsWith("network.", StringComparison.Ordinal)
            || metric.StartsWith("memory.", StringComparison.Ordinal)
                && !metric.EndsWith("usage", StringComparison.Ordinal) ? "F1" : "F0";
        return value.ToString(format, CultureInfo.CurrentCulture) + unit;
    }
}
