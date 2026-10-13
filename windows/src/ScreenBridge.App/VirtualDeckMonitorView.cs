using ScreenBridge.Protocol;

namespace ScreenBridge.App;

internal sealed class VirtualDeckMonitorView : FrameworkElement
{
    private readonly VirtualDeckMonitorState _state;
    private readonly Brush _accent;
    private static readonly Brush TextBrush = FrozenBrush(Color.FromRgb(0xF2, 0xF5, 0xF7));
    private static readonly Brush MutedBrush = FrozenBrush(Color.FromRgb(0xA8, 0xB5, 0xBC));

    internal VirtualDeckMonitorView(VirtualDeckMonitorState state, string color)
    {
        _state = state;
        _accent = BrushFor(color, Color.FromRgb(0x34, 0xD6, 0xC4));
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        double unit = Math.Min(ActualWidth, ActualHeight);
        if (unit <= 0) return;

        Rect area = new(0, 0, ActualWidth, ActualHeight);
        bool compact = area.Width < area.Height * 1.35;
        string kind = Normalize(_state.Visualization);
        Brush track = BrushFor(_state.TrackColor, Color.FromRgb(0x2B, 0x39, 0x3F));

        DrawHeader(drawing, area, unit);

        switch (kind)
        {
            case "circle":
                DrawCircle(drawing, area, unit, track);
                DrawValue(drawing, area, unit * 0.19, area.Top + area.Height * 0.60, unit * 0.46);
                break;
            case "linear-bar":
                DrawValue(drawing, area, unit * (compact ? 0.235 : 0.22),
                    area.Top + area.Height * 0.46);
                DrawBar(drawing, area, unit, track);
                break;
            case "sparkline":
                DrawHistory(drawing,
                    new Rect(area.Left + unit * 0.10, area.Top + area.Height * 0.56,
                        area.Width - unit * 0.20, area.Height * 0.26),
                    _state.History, _accent);
                DrawValue(drawing, area, unit * (compact ? 0.205 : 0.20),
                    area.Top + area.Height * 0.42);
                break;
            default:
                DrawValue(drawing, area, unit * (compact ? 0.28 : 0.25),
                    area.Top + area.Height * 0.54);
                break;
        }
    }

    private void DrawValue(DrawingContext drawing, Rect area, double size, double y, double? maximumWidth = null)
    {
        string value = Format(_state.Value, _state.Unit);
        double width = maximumWidth ?? area.Width * 0.92;
        if (maximumWidth.HasValue)
        {
            var measured = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                size, TextBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (measured.WidthIncludingTrailingWhitespace > width)
                size = Math.Max(6, size * width / measured.WidthIncludingTrailingWhitespace);
        }
        DrawText(drawing, value, new Rect(area.Left + (area.Width - width) / 2, y - size * 0.8,
            width, size * 1.6), size, TextBrush, FontWeights.SemiBold);
    }

    private void DrawCircle(DrawingContext drawing, Rect area, double unit, Brush track)
    {
        double size = unit * 0.62;
        Point center = new(area.Left + area.Width / 2, area.Top + area.Height * 0.60);
        double width = Math.Max(3, unit * 0.05);
        double radius = Math.Max(1, size / 2 - width / 2);
        Arc(drawing, center, radius, width, 360, track);
        Arc(drawing, center, radius, width, Fraction(_state.Value) * 360, _accent);
    }

    private void DrawBar(DrawingContext drawing, Rect area, double unit, Brush track)
    {
        double height = Math.Max(4, unit * 0.055);
        Rect bounds = new(area.Left + unit * 0.12, area.Top + area.Height * 0.75,
            Math.Max(1, area.Width - unit * 0.24), height);
        drawing.DrawRoundedRectangle(track, null, bounds, height / 2, height / 2);
        bounds.Width *= Fraction(_state.Value);
        drawing.DrawRoundedRectangle(_accent, null, bounds, height / 2, height / 2);
    }
    private void DrawHistory(DrawingContext drawing, Rect area, double[] values, Brush color)
    {
        if (values.Length < 2) return;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            bool started = false;
            for (int index = 0; index < values.Length; index++)
            {
                double value = values[index];
                if (!double.IsFinite(value))
                {
                    started = false;
                    continue;
                }
                Point point = new(area.Left + area.Width * index / (values.Length - 1),
                    area.Bottom - area.Height * Fraction(value));
                if (!started)
                {
                    path.BeginFigure(point, false, false);
                    started = true;
                }
                else path.LineTo(point, true, false);
            }
        }
        drawing.DrawGeometry(null, new Pen(color, Math.Max(2, area.Width * 0.016))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        }, geometry);
    }

    private static string Normalize(string value) => value.ToLowerInvariant() switch
    {
        "ring" or "circle" => "circle",
        "bar" or "linear-bar" => "linear-bar",
        "chart" => "sparkline",
        "sparkline" => "sparkline",
        _ => "text",
    };

    private void DrawHeader(DrawingContext drawing, Rect area, double unit)
    {
        double iconSize = unit * .15;
        double fontSize = unit * .095;
        double available = Math.Max(1, area.Width - unit * .20 - iconSize - unit * .05);
        var text = new FormattedText(_state.Label, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), Math.Max(6, fontSize), MutedBrush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.WidthIncludingTrailingWhitespace > available)
        {
            fontSize = Math.Max(6, fontSize * available / text.WidthIncludingTrailingWhitespace);
            text.SetFontSize(fontSize);
        }
        double textWidth = Math.Min(available, text.WidthIncludingTrailingWhitespace);
        double groupWidth = iconSize + unit * .05 + textWidth;
        double left = area.Left + (area.Width - groupWidth) / 2;
        DrawIcon(drawing, _state.Metric,
            new Rect(left, area.Top + unit * .075, iconSize, iconSize));
        DrawText(drawing, _state.Label,
            new Rect(left + iconSize + unit * .05, area.Top + unit * .06, Math.Max(1, textWidth), unit * .18),
            fontSize, MutedBrush, FontWeights.Normal, TextAlignment.Left);
    }

    private static readonly Dictionary<string, Geometry> Icons = [];

    private static void DrawIcon(DrawingContext drawing, string metric, Rect bounds)
    {
        string icon = VirtualDeckMonitorIdentity.Icon(metric);
        if (!Icons.TryGetValue(icon, out Geometry? geometry))
        {
            geometry = Geometry.Parse(VirtualDeckMonitorIdentity.Path(icon));
            geometry.Freeze();
            Icons[icon] = geometry;
        }
        drawing.PushTransform(new TranslateTransform(bounds.Left, bounds.Top));
        drawing.PushTransform(new ScaleTransform(bounds.Width / 24, bounds.Height / 24));
        drawing.DrawGeometry(null, new Pen(MutedBrush, 1.7)
        { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
        drawing.Pop(); drawing.Pop();
    }

    private void Arc(DrawingContext drawing, Point center, double radius,
        double width, double sweep, Brush color)
    {
        if (sweep <= 0 || radius <= 0) return;
        var pen = new Pen(color, width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        if (sweep >= 359.999)
        {
            drawing.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        Point At(double angle) => new(center.X + radius * Math.Cos(angle * Math.PI / 180),
            center.Y + radius * Math.Sin(angle * Math.PI / 180));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(At(-90), false, false);
            path.ArcTo(At(-90 + sweep), new Size(radius, radius), 0,
                sweep > 180, SweepDirection.Clockwise, true, false);
        }
        drawing.DrawGeometry(null, pen, geometry);
    }

    private double Fraction(double? value) =>
        value.HasValue && double.IsFinite(value.Value) && _state.Maximum > _state.Minimum
            ? Math.Clamp((value.Value - _state.Minimum) /
                (_state.Maximum - _state.Minimum), 0, 1)
            : 0;

    private string Format(double? value, string unit) =>
        value.HasValue && double.IsFinite(value.Value)
            ? value.Value.ToString($"F{Math.Clamp(_state.Decimals, 0, 3)}",
                CultureInfo.InvariantCulture) + unit
            : "—";

    private void DrawText(DrawingContext drawing, string text, Rect area,
        double size, Brush color, FontWeight weight,
        TextAlignment alignment = TextAlignment.Center)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            Math.Max(6, size), color, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, area.Width),
            MaxTextHeight = Math.Max(1, area.Height),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignment,
        };
        drawing.DrawText(formatted,
            new Point(area.Left, area.Top + Math.Max(0, (area.Height - formatted.Height) / 2)));
    }

    private static Brush BrushFor(string value, Color fallback)
    {
        try
        {
            return FrozenBrush((Color)ColorConverter.ConvertFromString(value));
        }
        catch (FormatException)
        {
            return FrozenBrush(fallback);
        }
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
