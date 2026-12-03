using System.Windows.Shapes;

namespace Secondo.App;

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
        if (!fader)
        {
            // The knob draws its own name, sized with it.
            content.Children.Add(new Knob(value, known, (accent as SolidColorBrush)?.Color ?? Colors.White,
                key.ShowTitle ? key.Title : string.Empty));
            return;
        }
        Fader(content, key, value, accent, cellSize, known);
        if (key.ShowTitle && !string.IsNullOrWhiteSpace(key.Title))
        {
            content.Children.Add(new TextBlock
            {
                Text = key.Title,
                FontSize = Math.Max(1, cellSize * 0.12),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Effect = VirtualDeckStyle.TitleShadow(),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4, 0, 4, cellSize * 0.04),
            });
        }
    }

    /// <summary>
    /// A knob drawn straight on the panel: a ring of 21 LEDs lit up to the
    /// value, the knob with a white pointer at it, the reading in the ring's
    /// opening below the knob and the name at the foot. It spans nearly as
    /// much of its square as a key's cap does, a little less when a name has
    /// to fit under it. Fractions of the square it sits in, so a 2x2 knob is
    /// the 1x1 one grown; the receiver's DeckLevelPainter draws the same.
    /// </summary>
    /// <summary>Where a knob's centre sits in its square, shared by the drawing and the drag.</summary>
    internal static Point KnobCentre(Size size, bool named)
    {
        double u = Math.Min(size.Width, size.Height);
        return new Point(size.Width / 2, (size.Height - u) / 2 + u * (named ? .41 : .46));
    }

    /// <summary>
    /// The angle, in radians, of a point round the knob drawn in a key; null
    /// when the key has no knob or the point is too near its centre to tell.
    /// </summary>
    internal static double? KnobAngle(FrameworkElement key, Point at)
    {
        if (FindKnob(key) is not Knob knob) return null;
        Vector offset = key.TranslatePoint(at, knob) - KnobCentre(knob.RenderSize, knob.Named);
        // Close to the centre the angle swings under a pointer that barely moves.
        if (offset.Length < Math.Min(knob.ActualWidth, knob.ActualHeight) * .08) return null;
        return Math.Atan2(offset.Y, offset.X);
    }

    private static Knob? FindKnob(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is Knob knob) return knob;
            if (FindKnob(child) is Knob found) return found;
        }
        return null;
    }

    private sealed class Knob(double value, bool known, Color accent, string title) : FrameworkElement
    {
        internal bool Named => title.Length > 0;

        private static readonly Brush Unlit = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x2E, 0x33)));
        private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)));
        private static readonly Brush Shadow = Frozen(new SolidColorBrush(Color.FromArgb(0xF2, 0, 0, 0)));
        private static readonly Brush UnitInk = Frozen(new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255)));
        private static readonly Pen Rim = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255))), 1));
        private static readonly Typeface FigureFace = new(new FontFamily("Cascadia Mono, Consolas"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface NameFace = new(new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        protected override void OnRender(DrawingContext drawing)
        {
            double w = ActualWidth, h = ActualHeight, u = Math.Min(w, h);
            if (u <= 0) return;
            double top = (h - u) / 2;
            bool named = title.Length > 0;
            var c = KnobCentre(RenderSize, named);
            double body = u * (named ? .27 : .29), ring = u * (named ? .37 : .40), f = Math.Clamp(value, 0, 1);
            Brush lit = Frozen(new SolidColorBrush(accent));
            const int n = 21;
            for (int i = 0; i < n; i++)
            {
                double a = (135 + 270.0 * i / (n - 1)) * Math.PI / 180;
                drawing.DrawEllipse(known && (double)i / (n - 1) <= f ? lit : Unlit, null,
                    new Point(c.X + ring * Math.Cos(a), c.Y + ring * Math.Sin(a)), u * .028, u * .028);
            }
            drawing.DrawEllipse(Shade, null, new Point(c.X, c.Y + body * .12), body * 1.04, body * 1.04);
            drawing.DrawEllipse(Frozen(new RadialGradientBrush
            {
                GradientOrigin = new Point(.4, .32),
                Center = new Point(.4, .32),
                RadiusX = .75,
                RadiusY = .75,
                GradientStops =
                {
                    new GradientStop(Color.FromRgb(0x5A, 0x5A, 0x61), 0),
                    new GradientStop(Color.FromRgb(0x2C, 0x2C, 0x31), .55),
                    new GradientStop(Color.FromRgb(0x16, 0x16, 0x19), 1),
                },
            }), Rim, c, body, body);
            if (known)
            {
                double a = (135 + 270 * f) * Math.PI / 180;
                var along = new Vector(Math.Cos(a), Math.Sin(a));
                drawing.DrawLine(new Pen(Brushes.White, Math.Max(2, u * .036))
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                }, c + along * body * .3, c + along * body * .8);
            }
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var digits = new FormattedText(known ? Math.Round(f * 100).ToString(CultureInfo.InvariantCulture) : "—",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FigureFace, u * .15, Brushes.White, dpi);
            FormattedText? unit = known
                ? new FormattedText("%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FigureFace, u * .0675, UnitInk, dpi)
                : null;
            double x = c.X - (digits.WidthIncludingTrailingWhitespace + (unit?.WidthIncludingTrailingWhitespace ?? 0)) / 2;
            double y = c.Y + body + u * .02;
            Shadowed(drawing, digits, new Point(x, y), Brushes.White);
            if (unit != null)
                Shadowed(drawing, unit, new Point(x + digits.WidthIncludingTrailingWhitespace, y + digits.Baseline - unit.Baseline), UnitInk);
            if (title.Length > 0)
            {
                var name = new FormattedText(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, NameFace,
                    u * .125, Brushes.White, dpi)
                { MaxTextWidth = Math.Max(1, w), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                Shadowed(drawing, name, new Point(w / 2 - name.WidthIncludingTrailingWhitespace / 2,
                    top + u * .91 - name.Height / 2), Brushes.White);
            }
        }

        private static void Shadowed(DrawingContext drawing, FormattedText text, Point at, Brush ink)
        {
            text.SetForegroundBrush(Shadow);
            drawing.DrawText(text, new Point(at.X, at.Y + 1));
            text.SetForegroundBrush(ink);
            drawing.DrawText(text, at);
        }

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }

    /// <summary>
    /// The LCD filled from the bottom (or the left) to the level, the way a
    /// Stream Deck+ strip shows one: the reading on top, the mark below, a
    /// line along the fill's edge. It runs the long way of the key. A colour
    /// temperature key is its whole range with a line where it is set. The
    /// receiver's DeckLevelPainter draws the same.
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
        bool titled = key.ShowTitle && !string.IsNullOrWhiteSpace(key.Title);
        bool temperature = VirtualDeckColor.Mode(key) == "temperature";
        var (minimum, maximum) = VirtualDeckColor.TemperatureRange(key);
        Color ink = (accent as SolidColorBrush)?.Color ?? Colors.White;
        if (temperature)
        {
            content.Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(
                    VirtualDeckColorFace.ColorFromRgb(VirtualDeckColor.Temperature(minimum)),
                    VirtualDeckColorFace.ColorFromRgb(VirtualDeckColor.Temperature(maximum)),
                    upright ? new Point(.5, 1) : new Point(0, .5),
                    upright ? new Point(.5, 0) : new Point(1, .5)),
            });
        }
        if (known)
        {
            // Two star rows (or columns) split at the level; the fill is the
            // second, with its edge line on the side that faces the rest.
            var strip = new Grid();
            GridLength Share(double share) => new(Math.Max(1e-4, share), GridUnitType.Star);
            var fill = new Border
            {
                Background = temperature ? Brushes.Transparent : new LinearGradientBrush(
                    Color.FromArgb(205, ink.R, ink.G, ink.B),
                    Color.FromArgb(102, ink.R, ink.G, ink.B),
                    upright ? new Point(.5, 0) : new Point(1, .5),
                    upright ? new Point(.5, 1) : new Point(0, .5)),
                BorderBrush = temperature ? new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)) : Brushes.White,
                BorderThickness = upright ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 2, 0),
            };
            if (upright)
            {
                strip.RowDefinitions.Add(new RowDefinition { Height = Share(1 - value) });
                strip.RowDefinitions.Add(new RowDefinition { Height = Share(value) });
                Grid.SetRow(fill, 1);
            }
            else
            {
                strip.ColumnDefinitions.Add(new ColumnDefinition { Width = Share(value) });
                strip.ColumnDefinitions.Add(new ColumnDefinition { Width = Share(1 - value) });
            }
            strip.Children.Add(fill);
            content.Children.Add(strip);
        }
        if (temperature)
        {
            if (!known) return;
            content.Children.Add(new TextBlock
            {
                Text = $"{Math.Round(minimum + (maximum - minimum) * value)}K",
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                FontSize = Math.Max(1, cellSize * 0.13),
                Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0x3A, 0x12)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                // Above the title when there is one, not on top of it.
                Margin = new Thickness(0, 0, 0, cellSize * (titled ? 0.22 : 0.07)),
            });
            return;
        }
        content.Children.Add(new TextBlock
        {
            Text = known ? ((int)Math.Round(value * 100)).ToString(CultureInfo.InvariantCulture) : "—",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = Math.Max(1, cellSize * 0.15),
            Foreground = Brushes.White,
            Effect = VirtualDeckStyle.TitleShadow(),
            HorizontalAlignment = upright ? HorizontalAlignment.Center : HorizontalAlignment.Right,
            VerticalAlignment = upright ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = upright
                ? new Thickness(0, cellSize * 0.05, 0, 0)
                : new Thickness(0, 0, cellSize * 0.14, titled ? cellSize * 0.2 : 0),
        });
        double mark = cellSize * 0.24;
        content.Children.Add(new System.Windows.Shapes.Path
        {
            Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(key.Icon)),
            Fill = Brushes.White,
            Stretch = Stretch.Uniform,
            Width = mark,
            Height = mark,
            HorizontalAlignment = upright ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = upright ? VerticalAlignment.Bottom : VerticalAlignment.Center,
            Margin = upright
                ? new Thickness(0, 0, 0, (titled ? cellSize * 0.2 : 0) + cellSize * 0.08)
                : new Thickness(cellSize * 0.14, 0, 0, titled ? cellSize * 0.2 : 0),
        });
    }
}
