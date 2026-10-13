using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ScreenBridge.App;

internal sealed class MediaScreenColorPicker : Window
{
    private readonly System.Drawing.Bitmap _snapshot;
    private readonly System.Drawing.Rectangle _bounds;
    private readonly Border _swatch;
    private readonly TextBlock _hex;
    private readonly bool _previewOnly;
    private string? _selectedColor;

    private MediaScreenColorPicker(
        System.Drawing.Bitmap snapshot,
        System.Drawing.Rectangle bounds,
        bool previewOnly = false)
    {
        _snapshot = snapshot;
        _bounds = bounds;
        _previewOnly = previewOnly;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Cursor = Cursors.Cross;
        Background = (Brush)FindResource("PageBrush");
        Title = LocalizationManager.Text("吸色器", "Eyedropper");
        IntPtr bitmapHandle = snapshot.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmapHandle,
                IntPtr.Zero,
                Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions
                    .FromEmptyOptions());
            source.Freeze();
            var root = new Grid();
            root.Children.Add(new Image
            {
                Source = source,
                Stretch = Stretch.Fill,
            });
            _swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = (CornerRadius)FindResource("RadiusControl"),
                BorderBrush = (Brush)FindResource("TextBrush"),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 10, 0),
            };
            _hex = new TextBlock
            {
                Foreground = (Brush)FindResource("TextBrush"),
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = TextScale.Body,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var values = new StackPanel
            {
                Orientation = Orientation.Horizontal,
            };
            values.Children.Add(_swatch);
            values.Children.Add(_hex);
            var hudContent = new StackPanel();
            hudContent.Children.Add(values);
            hudContent.Children.Add(new TextBlock
            {
                Text = LocalizationManager.Text(
                    "按一下選取顏色，按 Esc 取消。",
                    "Click to pick a colour. Press Esc to cancel."),
                Foreground = (Brush)FindResource("MutedTextBrush"),
                FontSize = TextScale.Caption,
                Margin = new Thickness(0, 8, 0, 0),
            });
            root.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(24),
                Padding = new Thickness(14),
                CornerRadius = (CornerRadius)FindResource("RadiusCard"),
                Background = (Brush)FindResource("PanelBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = hudContent,
            });
            Content = root;
        }
        finally
        {
            DeleteObject(bitmapHandle);
        }
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            if (_previewOnly)
            {
                _hex.Text = "#56C8DA";
                _swatch.Background = (Brush)new BrushConverter()
                    .ConvertFromString("#56C8DA")!;
            }
            else
            {
                UpdateSample();
            }
        };
        MouseMove += (_, _) => UpdateSample();
        MouseLeftButtonDown += (_, args) =>
        {
            args.Handled = true;
            _selectedColor = SampleAtCursor();
            DialogResult = _selectedColor != null;
        };
        MouseRightButtonDown += (_, _) => DialogResult = false;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                DialogResult = false;
            }
        };
    }

    internal static string? Pick(Window owner)
    {
        var bounds = new System.Drawing.Rectangle(
            GetSystemMetrics(76),
            GetSystemMetrics(77),
            GetSystemMetrics(78),
            GetSystemMetrics(79));
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new Win32Exception("The desktop bounds are unavailable.");
        }
        using var snapshot = new System.Drawing.Bitmap(
            bounds.Width,
            bounds.Height,
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = System.Drawing.Graphics.FromImage(snapshot))
        {
            graphics.CopyFromScreen(
                bounds.Location,
                System.Drawing.Point.Empty,
                bounds.Size,
                System.Drawing.CopyPixelOperation.SourceCopy);
        }
        var picker = new MediaScreenColorPicker(snapshot, bounds)
        {
            Owner = owner,
        };
        return picker.ShowDialog() == true
            ? picker._selectedColor
            : null;
    }

    internal static Window CreatePreview()
    {
        const int width = 900;
        const int height = 520;
        var snapshot = new System.Drawing.Bitmap(
            width,
            height,
            System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (System.Drawing.Graphics graphics =
               System.Drawing.Graphics.FromImage(snapshot))
        {
            graphics.Clear(System.Drawing.Color.FromArgb(18, 22, 25));
            using var panel = new System.Drawing.SolidBrush(
                System.Drawing.Color.FromArgb(31, 37, 41));
            using var accent = new System.Drawing.SolidBrush(
                System.Drawing.Color.FromArgb(86, 200, 218));
            graphics.FillRectangle(panel, 52, 70, 520, 360);
            graphics.FillRectangle(accent, 96, 116, 230, 18);
            graphics.FillRectangle(panel, 610, 70, 230, 150);
        }
        var picker = new MediaScreenColorPicker(
            snapshot,
            new System.Drawing.Rectangle(0, 0, width, height),
            previewOnly: true)
        {
            Width = width,
            Height = height,
            Topmost = false,
        };
        picker.Closed += (_, _) => snapshot.Dispose();
        return picker;
    }

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        if (_previewOnly)
        {
            return;
        }
        if (!SetWindowPos(
                new WindowInteropHelper(this).Handle,
                new IntPtr(-1),
                _bounds.X,
                _bounds.Y,
                _bounds.Width,
                _bounds.Height,
                0x0040))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private string? SampleAtCursor()
    {
        if (!GetCursorPos(out NativePoint position))
        {
            return null;
        }
        int x = position.X - _bounds.X;
        int y = position.Y - _bounds.Y;
        if (x < 0 || y < 0
            || x >= _snapshot.Width || y >= _snapshot.Height)
        {
            return null;
        }
        System.Drawing.Color color = _snapshot.GetPixel(x, y);
        return $"#{color.R:x2}{color.G:x2}{color.B:x2}";
    }

    private void UpdateSample()
    {
        if (SampleAtCursor() is not string color)
        {
            return;
        }
        _hex.Text = color.ToUpperInvariant();
        _swatch.Background = (Brush)new BrushConverter()
            .ConvertFromString(color)!;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr window,
        IntPtr after,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
