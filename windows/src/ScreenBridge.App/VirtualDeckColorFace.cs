using System.Windows.Media.Imaging;

namespace ScreenBridge.App;

internal sealed class VirtualDeckColorFace : FrameworkElement
{
    private static readonly BitmapSource Palette = CreatePalette();
    private double _hue, _saturation, _value;
    private bool _brightness;
    internal string Title { get; init; } = "";
    internal bool ShowTitle { get; init; }
    internal bool IsManipulating => IsMouseCaptured;
    internal event Action<string>? ColorChanged;
    internal event Action<string>? ColorCommitted;
    internal string SelectedColor => VirtualDeckColor.Hex(VirtualDeckColor.FromHsv(_hue, _saturation, _value));

    internal VirtualDeckColorFace(int rgb)
    {
        (_hue, _saturation, _value) = VirtualDeckColor.Hsv(rgb);
        Focusable = true;
        Cursor = Cursors.Cross;
        System.Windows.Automation.AutomationProperties.SetName(this,
            LocalizationManager.Text("RGB 選色器", "RGB colour picker"));
        System.Windows.Automation.AutomationProperties.SetHelpText(this,
            LocalizationManager.Text("方向鍵調整色相與飽和度；Page Up／Down 調整亮度。",
                "Arrow keys adjust hue and saturation; Page Up/Down adjust brightness."));
    }

    internal void UpdateColor(int rgb)
    {
        var hsv = VirtualDeckColor.Hsv(rgb);
        if (hsv.Saturation > 0) _hue = hsv.Hue;
        if (hsv.Value > 0) _saturation = hsv.Saturation;
        _value = hsv.Value;
        InvalidateVisual();
    }

    private (Rect Palette, Rect Bar, double Font) Geometry()
    {
        double unit = Math.Min(ActualWidth, ActualHeight);
        double pad = unit * .065;
        double font = Math.Max(1, unit * .06);
        double barHeight = Math.Max(1, unit * .06);
        var bar = new Rect(pad, Math.Max(pad, ActualHeight - pad - barHeight),
            Math.Max(1, ActualWidth - 2 * pad), barHeight);
        return (new Rect(RenderSize), bar, font);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (ActualWidth < 4 || ActualHeight < 4) return;
        var (palette, bar, font) = Geometry();
        double unit = Math.Min(ActualWidth, ActualHeight);
        drawing.PushClip(new RectangleGeometry(palette, unit * .1, unit * .1));
        drawing.DrawImage(Palette, palette);
        drawing.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Round((1 - _value) * 255), 0, 0, 0)),
            null, palette);
        // A titled key names itself over the palette; an untitled one shows
        // only the colour, as the receiver does, not its hex code.
        if (ShowTitle && Title.Length > 0)
        {
            var text = new FormattedText(Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Variable"), font, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { MaxTextWidth = Math.Max(1, ActualWidth - unit * .17), Trimming = TextTrimming.CharacterEllipsis };
            double textX = (ActualWidth - text.Width) / 2;
            drawing.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), null,
                new Rect(textX - font * .5, unit * .04, text.Width + font, text.Height + font * .4), font * .4, font * .4);
            drawing.DrawText(text, new Point(textX, unit * .04 + font * .2));
        }
        var marker = new Point(palette.Left + _hue / 360 * palette.Width,
            palette.Top + (1 - _saturation) * palette.Height);
        double markerRadius = Math.Max(4, unit * .023);
        drawing.DrawEllipse(new SolidColorBrush(ColorFromRgb(VirtualDeckColor.FromHsv(_hue, _saturation, _value))),
            new Pen(Brushes.Black, 4), marker, markerRadius, markerRadius);
        drawing.DrawEllipse(null, new Pen(Brushes.White, 2), marker, markerRadius, markerRadius);
        var gradient = new LinearGradientBrush(Colors.Black,
            ColorFromRgb(VirtualDeckColor.FromHsv(_hue, _saturation, 1)), 0);
        drawing.DrawRoundedRectangle(gradient, new Pen(new SolidColorBrush(Color.FromRgb(80, 86, 90)), 1),
            bar, bar.Height / 2, bar.Height / 2);
        double x = bar.Left + _value * bar.Width;
        drawing.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.Black, 1),
            new Rect(x - 3, bar.Top - 3, 6, bar.Height + 6), 2, 2);
        if (IsKeyboardFocused)
            drawing.DrawRoundedRectangle(null, new Pen(Brushes.White, 1),
                new Rect(2, 2, ActualWidth - 4, ActualHeight - 4), 10, 10);
        drawing.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var (palette, bar, _) = Geometry();
        Point at = e.GetPosition(this);
        Rect barHit = bar;
        barHit.Inflate(0, Math.Max(6, ActualHeight * .035));
        _brightness = barHit.Contains(at);
        if (!palette.Contains(at)) return;
        _ = Focus();
        _ = CaptureMouse();
        Change(at);
        e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        Change(e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        Change(e.GetPosition(this));
        ReleaseMouseCapture();
        ColorCommitted?.Invoke(SelectedColor);
        e.Handled = true;
    }
    private void Change(Point at)
    {
        var (palette, bar, _) = Geometry();
        if (_brightness) _value = Math.Clamp((at.X - bar.Left) / bar.Width, 0, 1);
        else
        {
            _hue = Math.Clamp((at.X - palette.Left) / palette.Width, 0, 1) * 360;
            _saturation = 1 - Math.Clamp((at.Y - palette.Top) / palette.Height, 0, 1);
        }
        InvalidateVisual();
        ColorChanged?.Invoke(SelectedColor);
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: _hue -= 5; break;
            case Key.Right: _hue += 5; break;
            case Key.Up: _saturation = Math.Clamp(_saturation + .05, 0, 1); break;
            case Key.Down: _saturation = Math.Clamp(_saturation - .05, 0, 1); break;
            case Key.PageUp: _value = Math.Clamp(_value + .05, 0, 1); break;
            case Key.PageDown: _value = Math.Clamp(_value - .05, 0, 1); break;
            default: return;
        }
        _hue = (_hue + 360) % 360;
        InvalidateVisual();
        ColorChanged?.Invoke(SelectedColor);
        e.Handled = true;
    }
    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            ColorCommitted?.Invoke(SelectedColor);
            e.Handled = true;
        }
    }
    internal static Color ColorFromRgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    private static BitmapSource CreatePalette()
    {
        const int size = 256;
        var pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int rgb = VirtualDeckColor.FromHsv(x * 360d / (size - 1), 1 - y / (size - 1d), 1);
                int index = (y * size + x) * 4;
                pixels[index] = (byte)rgb;
                pixels[index + 1] = (byte)(rgb >> 8);
                pixels[index + 2] = (byte)(rgb >> 16);
                pixels[index + 3] = 255;
            }
        BitmapSource image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        image.Freeze();
        return image;
    }
}
