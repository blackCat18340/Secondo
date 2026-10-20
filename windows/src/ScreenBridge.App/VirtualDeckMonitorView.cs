using ScreenBridge.Protocol;

namespace ScreenBridge.App;

internal sealed class VirtualDeckMonitorView : FrameworkElement
{
    private readonly VirtualDeckMonitorState _state;
    private readonly Brush _accent;
    private readonly bool _showLabel;
    private static readonly Brush TextBrush = FrozenBrush(Color.FromRgb(0xF2, 0xF5, 0xF7));
    private static readonly Brush MutedBrush = FrozenBrush(Color.FromRgb(0xA8, 0xB5, 0xBC));

    internal VirtualDeckMonitorView(VirtualDeckMonitorState state, string color,
        bool showLabel = true)
    {
        _state = state;
        _accent = BrushFor(color, Color.FromRgb(0x34, 0xD6, 0xC4));
        _showLabel = showLabel;
        IsHitTestVisible = false;
    }

    /// <summary>
    /// Three shapes, not a layout for every size.
    /// </summary>
    /// <remarks>
    /// A key can be any span the deck allows, and this used to size
    /// everything from the shorter edge and place it at fixed fractions of
    /// the height. A tall key got a tiny ring two thirds of the way down
    /// with its heading squeezed into nothing, and the same key laid on its
    /// side looked like a different component. Drawing a layout for each
    /// size would be three dozen of them, most never looked at.
    ///
    /// So the shape picks one of three arrangements and each visualisation
    /// draws into the space it is handed.
    /// </remarks>
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        Rect area = new(0, 0, ActualWidth, ActualHeight);
        double aspect = area.Width / area.Height;
        Brush track = BrushFor(_state.TrackColor, Color.FromRgb(0x2B, 0x39, 0x3F));
        string kind = Normalize(_state.Visualization);
        double pad = Math.Min(area.Width, area.Height) * .10;

        if (aspect < .72) DrawStacked(drawing, area, pad, kind, track);
        else if (aspect > 1.45) DrawSideBySide(drawing, area, pad, kind, track);
        else DrawCentred(drawing, area, pad, kind, track);
    }

    /// <summary>Tall and narrow: heading, reading and figure in a column.</summary>
    private void DrawStacked(DrawingContext drawing, Rect area, double pad, string kind, Brush track)
    {
        double head = DrawHeading(drawing, new Rect(area.Left + pad, area.Top + pad,
            Math.Max(1, area.Width - pad * 2), area.Height * .22), centred: true);
        double bodyTop = area.Top + pad + head + pad * .6;
        Rect body = new(area.Left + pad, bodyTop,
            Math.Max(1, area.Width - pad * 2), Math.Max(1, area.Bottom - pad - bodyTop));
        if (kind == "circle")
        {
            // The reading belongs inside the ring, not stacked above it:
            // a ring with nothing in the middle and a number floating over
            // it reads as two unrelated things.
            double size = Math.Min(body.Width, body.Height);
            Rect ring = new(body.Left + (body.Width - size) / 2,
                body.Top + (body.Height - size) / 2, size, size);
            DrawRing(drawing, ring, track);
            DrawValue(drawing, ring, size * .3, ring.Top + size / 2, size * .74);
            return;
        }
        double figure = kind == "text" ? 0 : body.Height * .28;
        double valueHeight = Math.Max(1, body.Height - figure);
        DrawValue(drawing, body, Math.Min(body.Width * .34, valueHeight * .66),
            body.Top + valueHeight / 2, body.Width);
        if (figure > 0)
        {
            DrawFigure(drawing, new Rect(body.Left, body.Bottom - figure, body.Width, figure), kind, track);
        }
    }

    /// <summary>
    /// Wide: the same column as everything else, read from the left.
    /// </summary>
    /// <remarks>
    /// The drawing and the name sat in a column of their own down the left
    /// at first, which looked right until the name never fitted beside the
    /// drawing in it. A heading line across the top costs nothing and is
    /// where a wide key has room.
    /// </remarks>
    private void DrawSideBySide(DrawingContext drawing, Rect area, double pad, string kind, Brush track)
    {
        double head = DrawHeading(drawing, new Rect(area.Left + pad, area.Top + pad * .8,
            Math.Max(1, area.Width - pad * 2), area.Height * .26), centred: false);
        double bodyTop = area.Top + pad * .8 + head + pad * .3;
        Rect body = new(area.Left + pad, bodyTop,
            Math.Max(1, area.Width - pad * 2), Math.Max(1, area.Bottom - pad * .8 - bodyTop));
        if (kind == "circle")
        {
            double size = Math.Min(body.Width, body.Height);
            Rect ring = new(body.Left + (body.Width - size) / 2,
                body.Top + (body.Height - size) / 2, size, size);
            DrawRing(drawing, ring, track);
            DrawValue(drawing, ring, size * .3, ring.Top + size / 2, size * .74);
            return;
        }
        double figure = kind == "text" ? 0 : body.Height * .36;
        double valueHeight = Math.Max(1, body.Height - figure);
        DrawValue(drawing, body, Math.Min(valueHeight * .82, body.Width * .3),
            body.Top + valueHeight / 2, body.Width);
        if (figure > 0)
        {
            DrawFigure(drawing, new Rect(body.Left, body.Bottom - figure, body.Width, figure), kind, track);
        }
    }

    /// <summary>Square-ish: the arrangement this has always had.</summary>
    private void DrawCentred(DrawingContext drawing, Rect area, double pad, string kind, Brush track)
    {
        double head = DrawHeading(drawing, new Rect(area.Left + pad, area.Top + pad * .7,
            Math.Max(1, area.Width - pad * 2), area.Height * .2), centred: true);
        double bodyTop = area.Top + pad * .7 + head + pad * .4;
        Rect body = new(area.Left + pad, bodyTop,
            Math.Max(1, area.Width - pad * 2), Math.Max(1, area.Bottom - pad - bodyTop));
        if (kind == "circle")
        {
            DrawRing(drawing, body, track);
            DrawValue(drawing, body, body.Height * .3, body.Top + body.Height / 2, body.Height * .74);
            return;
        }
        double figure = kind == "text" ? 0 : body.Height * .32;
        double valueHeight = Math.Max(1, body.Height - figure);
        DrawValue(drawing, body, Math.Min(body.Height * .5, body.Width * .34),
            body.Top + valueHeight / 2, body.Width);
        if (figure > 0)
        {
            DrawFigure(drawing, new Rect(body.Left, body.Bottom - figure, body.Width, figure), kind, track);
        }
    }

    private void DrawFigure(DrawingContext drawing, Rect slot, string kind, Brush track)
    {
        switch (kind)
        {
            case "circle": DrawRing(drawing, slot, track); break;
            case "linear-bar": DrawBar(drawing, slot, track); break;
            case "sparkline": DrawHistory(drawing, slot, _state.History, _accent); break;
        }
    }

    /// <summary>
    /// What the key is watching: its drawing, and its name when there is
    /// both room and a reason to show it.
    /// </summary>
    /// <remarks>
    /// The heading was an icon and a label squeezed into a fixed fraction of
    /// the shorter edge, so on a narrow key the label shrank to nothing and
    /// the icon became a grey smudge: the one mark that says what the key is
    /// watching, unreadable on the keys with the least room. The drawing
    /// comes first here and keeps a usable size; the label joins it when it
    /// fits and when the key asked for a title at all.
    /// </remarks>
    private double DrawHeading(DrawingContext drawing, Rect slot, bool centred)
    {
        // Wide enough to read, never so wide that the name has nowhere to
        // go: a drawing taking half the width left a quarter for the label,
        // which is how the names disappeared from every key but the largest.
        double icon = Math.Min(slot.Height,
            slot.Width * (slot.Width > slot.Height * 2 ? .22 : .42));
        icon = Math.Max(10, icon);
        string label = _showLabel ? _state.Label : string.Empty;
        double fontSize = Math.Max(8, icon * .6);
        double available = Math.Max(0, slot.Width - icon - icon * .3);
        FormattedText? text = null;
        if (label.Length > 0 && available > fontSize * 2)
        {
            text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), fontSize, MutedBrush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = available,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
        }
        double textWidth = text?.WidthIncludingTrailingWhitespace ?? 0;
        double groupWidth = icon + (textWidth > 0 ? icon * .3 + textWidth : 0);
        double left = centred ? slot.Left + Math.Max(0, (slot.Width - groupWidth) / 2) : slot.Left;
        DrawIcon(drawing, _state.Metric, new Rect(left, slot.Top, icon, icon));
        if (text != null)
        {
            drawing.DrawText(text, new Point(left + icon + icon * .3,
                slot.Top + (icon - text.Height) / 2));
        }
        return icon;
    }

    private void DrawRing(DrawingContext drawing, Rect slot, Brush track)
    {
        double size = Math.Min(slot.Width, slot.Height) * .94;
        Point center = new(slot.Left + slot.Width / 2, slot.Top + slot.Height / 2);
        double width = Math.Max(3, size * .085);
        double radius = Math.Max(1, size / 2 - width / 2);
        Arc(drawing, center, radius, width, 360, track);
        Arc(drawing, center, radius, width, Fraction(_state.Value) * 360, _accent);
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

    private void DrawBar(DrawingContext drawing, Rect slot, Brush track)
    {
        double height = Math.Max(4, Math.Min(slot.Height * .55, slot.Width * .09));
        Rect bounds = new(slot.Left, slot.Top + (slot.Height - height) / 2,
            Math.Max(1, slot.Width), height);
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

    /// <summary>
    /// The sensor's drawing, from the set every other key draws from.
    /// </summary>
    /// <remarks>
    /// This used to stroke a thin outline from a table of its own, so one
    /// key showed a filled chip before a reading arrived and a wireframe
    /// chip after it. Filled shapes also survive being drawn small, which
    /// these are.
    /// </remarks>
    private static void DrawIcon(DrawingContext drawing, string metric, Rect bounds)
    {
        if (VirtualDeckGlyphs.Shape(VirtualDeckMonitorIdentity.DeckIcon(metric))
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
        drawing.DrawGeometry(MutedBrush, null, shape);
        drawing.Pop(); drawing.Pop(); drawing.Pop();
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
