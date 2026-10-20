using ScreenBridge.Protocol;
using System.Windows.Automation;

namespace ScreenBridge.App;

/// <summary>A shared, local-only editor picker: saturation/value plane, hue and exact hex.</summary>
internal sealed class EditorColorPicker : StackPanel
{
    private readonly ColorPlane _plane;
    private readonly Slider _hue;
    private readonly TextBox _hex;
    private readonly WrapPanel _recent = new();
    private static readonly List<int> Recent = [];
    private bool _updating;
    private int _color = 0xFFFFFF;
    internal event EventHandler? ColorChanged;
    internal int SelectedColor => _color;

    public EditorColorPicker()
    {
        _plane = new ColorPlane { Height = 170, Margin = new Thickness(0, 0, 0, 12) };
        Children.Add(_plane);
        var hueBrush = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        for (int index = 0; index <= 6; index++)
            hueBrush.GradientStops.Add(new GradientStop(ToColor(VirtualDeckColor.FromHsv(index * 60, 1, 1)), index / 6d));
        var hueWell = new Border { Background = hueBrush, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 0, 12) };
        _hue = new Slider { Minimum = 0, Maximum = 360, Height = 24, IsMoveToPointEnabled = true, Background = Brushes.Transparent };
        _plane.Changed += (_, _) => SetColor(VirtualDeckColor.FromHsv(_hue.Value, _plane.Saturation, _plane.Value));
        AutomationProperties.SetName(_hue, LocalizationManager.Text("色相", "Hue"));
        _hue.ValueChanged += (_, _) => { if (!_updating) SetColor(VirtualDeckColor.FromHsv(_hue.Value, _plane.Saturation, _plane.Value)); };
        hueWell.Child = _hue;
        Children.Add(hueWell);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var dropper = new Button { Width = 36, Height = 34, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), Content = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons"), Text = "\uE82D" }, ToolTip = LocalizationManager.Text("吸色器", "Eyedropper") };
        dropper.Style = (Style)Application.Current.FindResource("IconButton");
        AutomationProperties.SetName(dropper, (string)dropper.ToolTip);
        DockPanel.SetDock(dropper, Dock.Right);
        dropper.Click += (_, _) =>
        {
            // The existing picker captures the desktop before displaying its sampling overlay.
            var owner = Window.GetWindow(this) ?? Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
            if (owner == null) return;
            try
            {
                string? picked = MediaScreenColorPicker.Pick(owner);
                if (VirtualDeckColor.TryParse(picked, out int rgb)) { SetColor(rgb); Remember(); }
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(owner, LocalizationManager.Text("無法擷取螢幕顏色。", "Unable to sample the screen color."), (string)dropper.ToolTip, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        row.Children.Add(dropper);
        _hex = new TextBox { MaxLength = 7, FontFamily = new FontFamily("Cascadia Mono"), Text = "#FFFFFF" };
        AutomationProperties.SetName(_hex, LocalizationManager.Text("色碼", "Hex color"));
        _hex.TextChanged += (_, _) => { if (!_updating && VirtualDeckColor.TryParse(_hex.Text, out int rgb)) SetColor(rgb); };
        _hex.LostKeyboardFocus += (_, _) => { UpdateColor(_color); Remember(); };
        row.Children.Add(_hex);
        Children.Add(row);
        Children.Add(_recent);
        Loaded += (_, _) => RefreshRecent();
        _plane.MouseLeftButtonUp += (_, _) => Remember();
        UpdateColor(_color);
    }

    internal void UpdateColor(int color)
    {
        _updating = true;
        _color = color & 0xFFFFFF;
        var hsv = VirtualDeckColor.Hsv(_color);
        // Hue is retained when selecting white/black, so hue adjustment still has a useful direction.
        double hueDistance = Math.Abs(hsv.Hue - _hue.Value);
        if (hsv.Saturation > .001 && Math.Min(hueDistance, 360 - hueDistance) > .01) _hue.Value = hsv.Hue;
        _plane.Hue = _hue.Value;
        _plane.Saturation = hsv.Saturation;
        _plane.Value = hsv.Value;
        _plane.InvalidateVisual();
        // Do not replace a valid in-progress hex edit and move the caret.
        if (!_hex.IsKeyboardFocused || !VirtualDeckColor.TryParse(_hex.Text, out int entered) || entered != _color)
            _hex.Text = VirtualDeckColor.Hex(_color);
        _updating = false;
    }

    private void SetColor(int color)
    {
        if (_updating) return;
        UpdateColor(color);
        ColorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Remember()
    {
        Recent.Remove(_color);
        Recent.Insert(0, _color);
        if (Recent.Count > 10) Recent.RemoveAt(10);
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        _recent.Children.Clear();
        foreach (int color in Recent)
        {
            var button = new Button { Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 0, 7, 0), Background = new SolidColorBrush(ToColor(color)), ToolTip = VirtualDeckColor.Hex(color) };
            AutomationProperties.SetName(button, VirtualDeckColor.Hex(color));
            button.Click += (_, _) => SetColor(color);
            _recent.Children.Add(button);
        }
    }

    private static Color ToColor(int color) => Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color);

    private sealed class ColorPlane : FrameworkElement
    {
        internal double Hue, Saturation, Value = 1;
        internal event EventHandler? Changed;
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

        internal ColorPlane()
        {
            Focusable = true;
            Cursor = Cursors.Cross;
            AutomationProperties.SetName(this, LocalizationManager.Text("飽和度與明度", "Saturation and brightness"));
            AutomationProperties.SetHelpText(this, LocalizationManager.Text("左右方向鍵調整飽和度，上下方向鍵調整明度。", "Left/right adjust saturation; up/down adjust brightness."));
            MouseLeftButtonDown += (_, e) => { Focus(); CaptureMouse(); Pick(e.GetPosition(this)); e.Handled = true; };
            MouseMove += (_, e) => { if (IsMouseCaptured) Pick(e.GetPosition(this)); };
            MouseLeftButtonUp += (_, e) => { if (IsMouseCaptured) { Pick(e.GetPosition(this)); ReleaseMouseCapture(); e.Handled = true; } };
            KeyDown += (_, e) =>
            {
                double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : .01;
                switch (e.Key) { case Key.Left: Saturation -= step; break; case Key.Right: Saturation += step; break; case Key.Up: Value += step; break; case Key.Down: Value -= step; break; default: return; }
                Saturation = Math.Clamp(Saturation, 0, 1); Value = Math.Clamp(Value, 0, 1);
                Changed?.Invoke(this, EventArgs.Empty); InvalidateVisual(); e.Handled = true;
            };
        }
        private void Pick(Point point)
        {
            Saturation = Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1);
            Value = 1 - Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1);
            Changed?.Invoke(this, EventArgs.Empty); InvalidateVisual();
        }
        protected override void OnRender(DrawingContext drawing)
        {
            var rect = new Rect(RenderSize);
            drawing.DrawRoundedRectangle(new SolidColorBrush(ToColor(VirtualDeckColor.FromHsv(Hue, 1, 1))), null, rect, 5, 5);
            drawing.PushClip(new RectangleGeometry(rect, 5, 5));
            drawing.DrawRectangle(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0), null, rect);
            drawing.DrawRectangle(new LinearGradientBrush(Colors.Transparent, Colors.Black, 90), null, rect);
            drawing.Pop();
            var point = new Point(Saturation * ActualWidth, (1 - Value) * ActualHeight);
            drawing.DrawEllipse(null, new Pen(Brushes.Black, 3), point, 6, 6);
            drawing.DrawEllipse(null, new Pen(Brushes.White, 1.5), point, 6, 6);
        }
    }
}
