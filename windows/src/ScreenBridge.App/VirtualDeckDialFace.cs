using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScreenBridge.App;

/// <summary>
/// The face of a knob or a fader. Both are the same idea drawn two ways: a
/// value between nothing and everything, dragged rather than pressed. The
/// deck and the editor build them from here so they match.
/// </summary>
internal static class VirtualDeckDialFace
{
    internal static void Build(
        Grid content,
        VirtualDeckButton key,
        double level,
        Brush accent,
        double cellSize)
    {
        bool known = double.IsFinite(level) && level >= 0;
        double value = known ? Math.Clamp(level, 0, 1) : 0;
        if (VirtualDeckColor.Mode(key) == "temperature")
        {
            var (minimum, maximum) = VirtualDeckColor.TemperatureRange(key);
            accent = new SolidColorBrush(VirtualDeckColorFace.ColorFromRgb(
                VirtualDeckColor.Temperature(minimum + value * (maximum - minimum))));
        }
        bool fader = key.Control.Equals(
            VirtualDeckButton.FaderControl,
            StringComparison.OrdinalIgnoreCase);
        if (fader)
        {
            Fader(content, key, value, accent, cellSize, known);
        }
        else
        {
            Dial(content, key, value, accent, cellSize, known);
        }
        if (key.ShowTitle && !string.IsNullOrWhiteSpace(key.Title))
        {
            content.Children.Add(new TextBlock
            {
                Text = key.Title,
                FontSize = Math.Max(1, cellSize * 0.105),
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4, 0, 4, cellSize * 0.05),
            });
        }
    }

    /// <summary>
    /// A ring with a gap at the bottom, filled as far as the value goes, and
    /// the number in the middle. The gap is what makes it read as a knob
    /// rather than a progress circle.
    /// </summary>
    private static void Dial(
        Grid content,
        VirtualDeckButton key,
        double value,
        Brush accent,
        double cellSize,
        bool known)
    {
        double size = Math.Min(
            cellSize * key.ColumnSpan,
            cellSize * key.RowSpan) * 0.70;
        double thickness = Math.Max(0.5, size * 0.11);
        bool titled = key.ShowTitle && !string.IsNullOrWhiteSpace(key.Title);
        var holder = new Grid
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, titled ? cellSize * 0.14 : 0),
        };
        holder.Children.Add(Ring(size, thickness, 1, new SolidColorBrush(
            Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF))));
        if (value > 0)
        {
            holder.Children.Add(Ring(size, thickness, value, accent));
        }
        holder.Children.Add(new TextBlock
        {
            Text = known ? ((int)Math.Round(value * 100)).ToString(CultureInfo.InvariantCulture) : "—",
            FontSize = Math.Max(1, size * 0.30),
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(holder);
    }

    /// <summary>The 270 degree sweep a knob turns through, as an arc.</summary>
    private static System.Windows.Shapes.Path Ring(
        double size,
        double thickness,
        double share,
        Brush brush)
    {
        const double start = 135;
        const double sweep = 270;
        double radius = (size - thickness) / 2;
        double centre = size / 2;
        double end = start + (sweep * Math.Clamp(share, 0, 1));
        Point from = OnCircle(centre, radius, start);
        Point to = OnCircle(centre, radius, end);
        var figure = new PathFigure { StartPoint = from };
        figure.Segments.Add(new ArcSegment
        {
            Point = to,
            Size = new Size(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = (end - start) > 180,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new System.Windows.Shapes.Path
        {
            Data = geometry,
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
    }

    private static Point OnCircle(double centre, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        return new Point(
            centre + (radius * Math.Cos(radians)),
            centre + (radius * Math.Sin(radians)));
    }

    /// <summary>
    /// A track with a handle. It runs the long way of the key, so a tall key
    /// gets a vertical fader and a wide one a horizontal fader.
    /// </summary>
    private static void Fader(
        Grid content,
        VirtualDeckButton key,
        double value,
        Brush accent,
        double cellSize,
        bool known)
    {
        bool upright = key.RowSpan >= key.ColumnSpan;
        double width = cellSize * key.ColumnSpan;
        double height = cellSize * key.RowSpan;
        bool titled = key.ShowTitle && !string.IsNullOrWhiteSpace(key.Title);
        double pad = cellSize * 0.18;
        double thickness = Math.Max(0.5, cellSize * 0.10);
        double length = (upright ? height : width) - (pad * 2)
            - (titled ? cellSize * 0.18 : 0);

        var holder = new Grid
        {
            Width = upright ? thickness * 3 : length,
            Height = upright ? length : thickness * 3,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, titled ? cellSize * 0.16 : 0),
        };
        bool temperature = VirtualDeckColor.Mode(key) == "temperature";
        var (minimum, maximum) = VirtualDeckColor.TemperatureRange(key);
        holder.Children.Add(new Rectangle
        {
            Width = upright ? thickness : length,
            Height = upright ? length : thickness,
            RadiusX = thickness / 2,
            RadiusY = thickness / 2,
            Fill = temperature ? new LinearGradientBrush(
                VirtualDeckColorFace.ColorFromRgb(VirtualDeckColor.Temperature(minimum)),
                VirtualDeckColorFace.ColorFromRgb(VirtualDeckColor.Temperature(maximum)),
                upright ? new Point(.5, 1) : new Point(0, .5),
                upright ? new Point(.5, 0) : new Point(1, .5))
                : new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!known)
        {
            content.Children.Add(holder);
            return;
        }
        double filled = Math.Max(thickness, length * value);
        holder.Children.Add(new Rectangle
        {
            Width = upright ? thickness : filled,
            Height = upright ? filled : thickness,
            RadiusX = thickness / 2,
            RadiusY = thickness / 2,
            Fill = temperature ? Brushes.Transparent : accent,
            HorizontalAlignment = upright
                ? HorizontalAlignment.Center
                : HorizontalAlignment.Left,
            VerticalAlignment = upright
                ? VerticalAlignment.Bottom
                : VerticalAlignment.Center,
        });
        double handle = thickness * 2.1;
        holder.Children.Add(new Rectangle
        {
            Width = upright ? handle : thickness * 1.5,
            Height = upright ? thickness * 1.5 : handle,
            RadiusX = thickness * 0.4,
            RadiusY = thickness * 0.4,
            Fill = Brushes.White,
            HorizontalAlignment = upright
                ? HorizontalAlignment.Center
                : HorizontalAlignment.Left,
            VerticalAlignment = upright
                ? VerticalAlignment.Bottom
                : VerticalAlignment.Center,
            Margin = upright
                ? new Thickness(0, 0, 0, filled - (thickness * 0.75))
                : new Thickness(filled - (thickness * 0.75), 0, 0, 0),
        });
        content.Children.Add(holder);
    }
}
