namespace ScreenBridge.App;

internal static class MediaWidgetGeometry
{
    internal static bool Round(MediaWidget widget) => widget.Kind is "ring" or "dual-ring";
    internal static bool Gauge(MediaWidget widget) => Round(widget) || widget.Kind == "arc";
    internal static bool Graphic(MediaWidget widget) => Gauge(widget) || widget.Kind is "bar" or "chart";
    internal static bool Rule(MediaWidget widget) => widget.Kind == "text" && widget.Text.Trim() == "---";

    internal static Rect RuleBox(MediaWidget widget, double width, double height)
    {
        double thickness = Math.Max(1, Math.Min(width, height) * widget.Style.FontSize * 0.12);
        return new Rect(0, (height - thickness) / 2, width, thickness);
    }

    internal static Rect Frame(MediaWidget widget, Size canvas)
    {
        double edge = Math.Min(canvas.Width, canvas.Height);
        double width = widget.Width * edge;
        double height = widget.Height * edge;
        return new Rect(widget.CenterX * canvas.Width - width / 2,
            widget.CenterY * canvas.Height - height / 2, width, height);
    }

    internal static Rect Bounds(MediaWidget widget, Size canvas)
    {
        Rect frame = Frame(widget, canvas);
        if (Rule(widget) && !widget.ShowBorder)
        {
            Rect rule = RuleBox(widget, frame.Width, frame.Height);
            rule.Offset(frame.X, frame.Y);
            return rule;
        }
        if (!Gauge(widget)) return frame;
        Rect graphic = GraphicBox(widget, frame.Width, frame.Height);
        graphic.Offset(frame.X, frame.Y);
        return graphic;
    }

    internal static Point HandlePoint(MediaWidget widget, Rect bounds, Corner corner)
    {
        double inset = Round(widget) ? (1 - Math.Sqrt(0.5)) / 2 : 0;
        bool east = corner is Corner.NorthEast or Corner.SouthEast;
        bool south = corner is Corner.SouthWest or Corner.SouthEast;
        if (Rule(widget) && !widget.ShowBorder)
            return new Point(east ? bounds.Right : bounds.Left, bounds.Top + bounds.Height / 2);
        return new Point(bounds.Left + bounds.Width * (east ? 1 - inset : inset),
            bounds.Top + bounds.Height * (south ? 1 - inset : inset));
    }

    /// <summary>
    /// A value widget's box hugs its widest reading: its width follows its
    /// height, look, font and label. With <paramref name="anchor"/>, the edge
    /// the text is aligned to stays put; <paramref name="edgeOverWidth"/> is
    /// the canvas short edge over its width, the unit change from Width to CenterX.
    /// </summary>
    internal static MediaWidget FitValue(MediaWidget widget, double edgeOverWidth, bool anchor = true)
    {
        if (widget.Kind != "value") return widget;
        double width = Math.Clamp(widget.Height * MediaWidgetPreview.ValueWidthRatio(widget), 0.04, 2);
        if (Math.Abs(width - widget.Width) < 1e-6) return widget;
        double shift = !anchor ? 0 : (width - widget.Width) / 2 * edgeOverWidth * widget.Style.Alignment switch
        {
            "right" => -1, "center" => 0, _ => 1,
        };
        return widget with { Width = width, CenterX = widget.CenterX + shift };
    }

    internal static MediaWidget Resize(MediaWidget widget, Size canvas, Vector delta, Corner corner)
    {
        double edge = Math.Min(canvas.Width, canvas.Height);
        bool east = corner is Corner.NorthEast or Corner.SouthEast;
        bool south = corner is Corner.SouthWest or Corner.SouthEast;
        Corner opposite = corner switch
        {
            Corner.NorthWest => Corner.SouthEast,
            Corner.NorthEast => Corner.SouthWest,
            Corner.SouthWest => Corner.NorthEast,
            _ => Corner.NorthWest,
        };
        Rect bounds = Bounds(widget, canvas);
        Point fixedPoint = HandlePoint(widget, bounds, opposite);
        MediaWidget resized;
        if (Rule(widget) && !widget.ShowBorder)
        {
            resized = widget with
            {
                Width = Math.Clamp(widget.Width + (east ? delta.X : -delta.X) / edge, 0.04, 2),
            };
        }
        else if (widget.Kind == "value")
        {
            // The width follows the reading, so a corner drag sets the height.
            resized = FitValue(widget with
            {
                Height = Math.Clamp(widget.Height + (south ? delta.Y : -delta.Y) / edge, 0.04, 2),
            }, edge / canvas.Width, anchor: false);
        }
        else if (Gauge(widget))
        {
            Vector diagonal = HandlePoint(widget, bounds, corner) - fixedPoint;
            double scale = Math.Clamp(1 + Vector.Multiply(delta, diagonal) / diagonal.LengthSquared,
                0.04 / widget.Width, 2 / widget.Width);
            resized = widget with { Width = widget.Width * scale, Height = widget.Height * scale };
        }
        else
        {
            resized = widget with
            {
                Width = Math.Clamp(widget.Width + (east ? delta.X : -delta.X) / edge, 0.04, 2),
                Height = Math.Clamp(widget.Height + (south ? delta.Y : -delta.Y) / edge, 0.04, 2),
            };
        }
        Point movedAnchor = HandlePoint(resized, Bounds(resized, canvas), opposite);
        return resized with
        {
            CenterX = resized.CenterX + (fixedPoint.X - movedAnchor.X) / canvas.Width,
            CenterY = resized.CenterY + (fixedPoint.Y - movedAnchor.Y) / canvas.Height,
        };
    }

    internal static Rect GraphicBox(MediaWidget widget, double width, double height)
    {
        MediaWidgetStyle style = widget.Style;
        double graphicWidth = width * style.GraphicSize;
        double graphicHeight = height * style.GraphicSize;
        double y = (height - graphicHeight) / 2;
        if (Round(widget))
        {
            graphicWidth = graphicHeight = Math.Min(width, height) * style.GraphicSize;
            y = (height - graphicHeight) / 2;
        }
        else if (widget.Kind == "bar")
        {
            graphicWidth *= 0.9;
            graphicHeight = Math.Max(1, Math.Min(height * 0.3,
                Math.Min(width, height) * widget.StrokeWidth * style.GraphicSize));
            y = height * 0.72 - graphicHeight / 2;
        }
        else if (widget.Kind == "chart")
        {
            graphicWidth *= 0.9;
            graphicHeight = height * 0.62 * style.GraphicSize;
            y = height * 0.36;
        }
        return new Rect((width - graphicWidth) / 2 + graphicWidth * style.GraphicX,
            y + graphicHeight * style.GraphicY, graphicWidth, graphicHeight);
    }

    internal static bool Hit(MediaWidget widget, Rect frame, Point point)
    {
        if (Rule(widget) && !widget.ShowBorder)
        {
            Rect rule = RuleBox(widget, frame.Width, frame.Height);
            rule.Offset(frame.X, frame.Y);
            rule.Inflate(0, 3);
            return rule.Contains(point);
        }
        if (!Gauge(widget)) return frame.Contains(point);
        Rect graphic = GraphicBox(widget, frame.Width, frame.Height);
        graphic.Offset(frame.X, frame.Y);
        if (!Round(widget)) return graphic.Contains(point);
        double x = (point.X - graphic.X - graphic.Width / 2) / (graphic.Width / 2);
        double y = (point.Y - graphic.Y - graphic.Height / 2) / (graphic.Height / 2);
        return x * x + y * y <= 1;
    }
}
