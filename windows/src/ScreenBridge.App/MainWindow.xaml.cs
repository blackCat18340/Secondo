using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Resources;
using System.Windows.Threading;
using ScreenBridge.Windows.Adb;
using ScreenBridge.Windows.Display;
using DrawingIcon = System.Drawing.Icon;
using Ellipse = System.Windows.Shapes.Ellipse;
using FormsContextMenuStrip = System.Windows.Forms.ContextMenuStrip;
using FormsNotifyIcon = System.Windows.Forms.NotifyIcon;
using FormsToolStripMenuItem = System.Windows.Forms.ToolStripMenuItem;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;

namespace ScreenBridge.App;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush ConnectedBrush =
        new(Color.FromRgb(47, 211, 154));
    private static readonly SolidColorBrush WaitingBrush =
        new(Color.FromRgb(255, 184, 107));
    private static readonly SolidColorBrush PhysicalDisplayBrush =
        new(Color.FromRgb(0x1C, 0x1C, 0x20));
    private static readonly SolidColorBrush ScreenBridgeDisplayBrush =
        new(Color.FromRgb(0x24, 0x23, 0x2E));
    private static readonly SolidColorBrush SelectedDisplayBrush =
        new(Color.FromRgb(0x2A, 0x28, 0x38));
    private static readonly SolidColorBrush PhysicalBorderBrush =
        new(Color.FromRgb(0x38, 0x38, 0x40));
    private static readonly SolidColorBrush ScreenBridgeBorderBrush =
        new(Color.FromRgb(0x4E, 0x4A, 0x62));
    private static readonly SolidColorBrush AccentBorderBrush =
        new(Color.FromRgb(0x7C, 0x5C, 0xFC));
    private static readonly int[] SupportedRefreshRates =
    {
        50,
        60,
        90,
        120,
        144,
        165,
    };
    private const int DefaultDeviceMaximumRefreshRate = 60;

    private readonly DisplayLayoutService _layout = new();
    private readonly PairingStore _pairingStore = new();
    private readonly DisplaySettingsStore _displaySettingsStore = new();
    private readonly Dictionary<string, DisplayPreference> _preferences =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _ownedMonitorIndices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _ownedMonitorDevicePaths = [];
    private readonly Dictionary<string, StreamProcessState> _streamProcesses =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _deviceRefreshTimer;

    private FormsNotifyIcon? _trayIcon;
    private FormsContextMenuStrip? _trayMenu;
    private DrawingIcon? _trayIconImage;
    private IReadOnlyList<DisplayInfo> _displays = Array.Empty<DisplayInfo>();
    private IReadOnlyList<DisplayModeInfo> _selectedDisplayModes =
        Array.Empty<DisplayModeInfo>();
    private IReadOnlyList<AdbDeviceInfo> _adbDevices =
        Array.Empty<AdbDeviceInfo>();
    private VirtualDisplayController? _displayController;
    private string? _settingsDisplayDeviceName;
    private bool _busy;
    private bool _refreshingDevices;
    private bool _updatingSettings;
    private bool _resolutionPortrait;
    private bool _closing;
    private bool _trayHintShown;

    private Border? _draggedCard;
    private DisplayInfo? _draggedDisplay;
    private WpfPoint _dragStartPointer;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _canvasScale = 1;
    private double _canvasOriginX;
    private double _canvasOriginY;

    public MainWindow()
    {
        InitializeComponent();
        AppVersionText.Text = GetApplicationVersionLabel();
        InitializeTrayIcon();
        _deviceRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4),
        };
        _deviceRefreshTimer.Tick += DeviceRefreshTimer_Tick;
    }

    private static string GetApplicationVersionLabel()
    {
        string? informationalVersion = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        string version = informationalVersion?
            .Split('+', 2, StringSplitOptions.TrimEntries)[0]
            ?? typeof(MainWindow).Assembly.GetName().Version?
                .ToString(3)
            ?? "0.0.0";
        return $"v{version}";
    }

    private void InitializeTrayIcon()
    {
        StreamResourceInfo? resource = System.Windows.Application
            .GetResourceStream(new Uri(
                "Assets/ScreenBridge-Windows.ico",
                UriKind.Relative));
        if (resource == null)
        {
            throw new InvalidOperationException(
                "找不到 ScreenBridge Windows 圖示資源。");
        }

        using (Stream stream = resource.Stream)
        using (var sourceIcon = new DrawingIcon(stream))
        {
            _trayIconImage = (DrawingIcon) sourceIcon.Clone();
        }

        var openItem = new FormsToolStripMenuItem("開啟 ScreenBridge");
        openItem.Click += (_, _) =>
            Dispatcher.BeginInvoke(new Action(RestoreFromTray));
        var exitItem = new FormsToolStripMenuItem("結束 ScreenBridge");
        exitItem.Click += (_, _) =>
            Dispatcher.BeginInvoke(new Action(ExitFromTray));

        _trayMenu = new FormsContextMenuStrip();
        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);

        _trayIcon = new FormsNotifyIcon
        {
            ContextMenuStrip = _trayMenu,
            Icon = _trayIconImage,
            Text = "ScreenBridge",
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) =>
            Dispatcher.BeginInvoke(new Action(RestoreFromTray));
    }

    private void Window_StateChanged(
        object? sender,
        EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Text = maximized ? "" : "";
        // A borderless maximized window overhangs the work area by the
        // resize border; inset the content so nothing is clipped.
        RootLayout.Margin = maximized
            ? new Thickness(7)
            : new Thickness(0);
        if (WindowState == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    private void MinimizeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void CloseButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        HideToTray();
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
        if (_trayHintShown || _trayIcon == null)
        {
            return;
        }

        _trayHintShown = true;
        _trayIcon.BalloonTipTitle = "ScreenBridge 仍在背景執行";
        _trayIcon.BalloonTipText =
            "雙擊右下角圖示可重新開啟；右鍵可完全結束。";
        _trayIcon.ShowBalloonTip(3000);
    }

    private void RestoreFromTray()
    {
        if (_closing)
        {
            return;
        }
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitFromTray()
    {
        Close();
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayMenu?.Dispose();
        _trayMenu = null;
        _trayIconImage?.Dispose();
        _trayIconImage = null;
    }

    private async void Window_Loaded(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            RefreshDisplayTopology();
            await RefreshConnectedDevicesAsync();
            _deviceRefreshTimer.Start();
        }
        catch (Exception)
        {
            UsbStatusText.Text = "找不到必要工具";
            UsbStatusDot.Fill = WaitingBrush;
        }
    }

    private async void DeviceRefreshTimer_Tick(
        object? sender,
        EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (!_busy && !_closing)
        {
            await RefreshConnectedDevicesAsync();
            CaptureOwnedDisplaySettings();
        }
    }

    private async void RefreshButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        RefreshDisplayTopology();
        await RefreshConnectedDevicesAsync();
    }

    private async void RefreshDevicesButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        await RefreshConnectedDevicesAsync();
    }

    private void DisplayCanvas_SizeChanged(
        object sender,
        SizeChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_draggedCard == null)
        {
            RenderDisplayTopology();
        }
    }

    private void RefreshDisplayTopology()
    {
        _displays = _layout.GetActiveDisplays();
        RebindOwnedDisplays(_displays);
        foreach (DisplayInfo display in _displays.Where(
                     display => display.IsScreenBridge))
        {
            EnsurePreference(display);
        }

        string? selected = _settingsDisplayDeviceName;
        if (selected != null
            && !_displays.Any(display => display.DeviceName.Equals(
                selected,
                StringComparison.OrdinalIgnoreCase)))
        {
            CloseSettingsPanel();
        }

        RenderDisplayTopology();
        UpdateActionStates();
        if (_settingsDisplayDeviceName != null)
        {
            PopulateSettingsPanel();
        }
    }

    private void RebindOwnedDisplays(
        IReadOnlyList<DisplayInfo> displays)
    {
        var renamed = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> owned in
                 _ownedMonitorIndices)
        {
            if (!_ownedMonitorDevicePaths.TryGetValue(
                    owned.Value,
                    out string? monitorDevicePath)
                || string.IsNullOrWhiteSpace(monitorDevicePath))
            {
                continue;
            }

            DisplayInfo? current = displays.FirstOrDefault(display =>
                display.IsScreenBridge
                && display.MonitorDevicePath.Equals(
                    monitorDevicePath,
                    StringComparison.OrdinalIgnoreCase));
            if (current == null)
            {
                continue;
            }
            _ownedMonitorDevicePaths[owned.Value] =
                current.MonitorDevicePath;
            renamed[owned.Key] = current.DeviceName;
        }

        if (renamed.Count == 0
            || renamed.All(entry => entry.Key.Equals(
                entry.Value,
                StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        KeyValuePair<string, int>[] ownedEntries =
            _ownedMonitorIndices.ToArray();
        string ResolveKey(string key) =>
            renamed.GetValueOrDefault(key, key);
        if (ownedEntries
                .Select(entry => ResolveKey(entry.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count()
            != ownedEntries.Length)
        {
            return;
        }
        KeyValuePair<string, DisplayPreference>[] preferenceEntries =
            _preferences.ToArray();
        if (preferenceEntries
                .Select(entry => ResolveKey(entry.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count()
            != preferenceEntries.Length)
        {
            return;
        }

        _ownedMonitorIndices.Clear();
        foreach (KeyValuePair<string, int> entry in ownedEntries)
        {
            string key = ResolveKey(entry.Key);
            _ownedMonitorIndices[key] = entry.Value;
        }

        _preferences.Clear();
        foreach (KeyValuePair<string, DisplayPreference> entry in
                 preferenceEntries)
        {
            string key = ResolveKey(entry.Key);
            _preferences[key] = entry.Value;
        }

        KeyValuePair<string, StreamProcessState>[] streamEntries =
            _streamProcesses.ToArray();
        _streamProcesses.Clear();
        foreach (KeyValuePair<string, StreamProcessState> entry in
                 streamEntries)
        {
            string key = ResolveKey(entry.Key);
            entry.Value.RebindDisplayDeviceName(key);
            _streamProcesses[key] = entry.Value;
        }

        if (_settingsDisplayDeviceName != null
            && renamed.TryGetValue(
                _settingsDisplayDeviceName,
                out string? selected))
        {
            _settingsDisplayDeviceName = selected;
        }
    }

    private void RenderDisplayTopology()
    {
        if (DisplayCanvas == null)
        {
            return;
        }
        DisplayCanvas.Children.Clear();
        if (_displays.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "Windows 目前沒有啟用的顯示器",
                Foreground = (Brush)FindResource("MutedTextBrush"),
                FontSize = 14,
            };
            Canvas.SetLeft(empty, 28);
            Canvas.SetTop(empty, 28);
            DisplayCanvas.Children.Add(empty);
            TopologyStatusText.Text = "找不到有效的 Windows 顯示配置";
            return;
        }

        double canvasWidth = Math.Max(620, DisplayCanvas.ActualWidth);
        double canvasHeight = Math.Max(330, DisplayCanvas.ActualHeight);
        int minimumX = _displays.Min(display => display.X);
        int minimumY = _displays.Min(display => display.Y);
        int maximumX = _displays.Max(
            display => display.X + display.Width);
        int maximumY = _displays.Max(
            display => display.Y + display.Height);
        int topologyWidth = Math.Max(1, maximumX - minimumX);
        int topologyHeight = Math.Max(1, maximumY - minimumY);
        const double padding = 54;
        _canvasScale = Math.Min(
            (canvasWidth - padding * 2) / topologyWidth,
            (canvasHeight - padding * 2) / topologyHeight);
        _canvasScale = Math.Clamp(_canvasScale, 0.035, 0.165);

        double renderedWidth = topologyWidth * _canvasScale;
        double renderedHeight = topologyHeight * _canvasScale;
        _canvasOriginX =
            (canvasWidth - renderedWidth) / 2 - minimumX * _canvasScale;
        _canvasOriginY =
            (canvasHeight - renderedHeight) / 2 - minimumY * _canvasScale;

        for (int index = 0; index < _displays.Count; index++)
        {
            DisplayInfo display = _displays[index];
            Border card = CreateMonitorCard(display, index + 1);
            Canvas.SetLeft(
                card,
                _canvasOriginX + display.X * _canvasScale);
            Canvas.SetTop(
                card,
                _canvasOriginY + display.Y * _canvasScale);
            DisplayCanvas.Children.Add(card);
        }

        int screenBridgeCount =
            _displays.Count(display => display.IsScreenBridge);
        TopologyStatusText.Text = string.Empty;
        if (screenBridgeCount == 0)
        {
            var hint = new TextBlock
            {
                Text = "按 ＋ 新增螢幕",
                Foreground = (Brush)FindResource("MutedTextBrush"),
                FontSize = 13,
                Width = canvasWidth,
                TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(hint, 0);
            Canvas.SetTop(hint, canvasHeight - 40);
            DisplayCanvas.Children.Add(hint);
        }
    }

    private Border CreateMonitorCard(DisplayInfo display, int number)
    {
        // Card bounds and Canvas coordinates must use the same global scale.
        // Enlarging individual cards to a minimum size makes their visual
        // rectangles overlap even though the Windows topology does not.
        double width = Math.Max(1, display.Width * _canvasScale);
        double height = Math.Max(1, display.Height * _canvasScale);
        bool selected = display.IsScreenBridge
            && display.DeviceName.Equals(
                _settingsDisplayDeviceName,
                StringComparison.OrdinalIgnoreCase);
        var card = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(6),
            Background = selected
                ? SelectedDisplayBrush
                : display.IsScreenBridge
                    ? ScreenBridgeDisplayBrush
                    : PhysicalDisplayBrush,
            BorderBrush = selected
                ? AccentBorderBrush
                : display.IsScreenBridge
                    ? ScreenBridgeBorderBrush
                    : PhysicalBorderBrush,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Cursor = display.IsScreenBridge
                ? Cursors.Hand
                : Cursors.Arrow,
            Tag = display,
            ToolTip =
                $"{display.FriendlyName}\n"
                + $"{display.Width} × {display.Height} @ "
                + $"{display.RefreshRate} Hz\n"
                + $"位置：{display.X}, {display.Y}",
        };
        if (display.IsScreenBridge)
        {
            card.MouseLeftButtonDown += MonitorCard_MouseLeftButtonDown;
            card.MouseMove += MonitorCard_MouseMove;
            card.MouseLeftButtonUp += MonitorCard_MouseLeftButtonUp;
        }

        var content = new Grid
        {
            Margin = new Thickness(10, 8, 10, 8),
        };
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(1, GridUnitType.Star),
        });
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });

        if (display.IsPrimary)
        {
            var primaryBadge = new Border
            {
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(
                    Color.FromArgb(26, 255, 255, 255)),
                Child = new TextBlock
                {
                    Text = "主要",
                    FontSize = 9.5,
                    Foreground = (Brush)FindResource("MutedTextBrush"),
                },
            };
            Grid.SetRow(primaryBadge, 0);
            content.Children.Add(primaryBadge);
        }

        var numberText = new TextBlock
        {
            Text = number.ToString(),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = Math.Clamp(height * 0.34, 26, 56),
            FontWeight = FontWeights.Light,
        };
        Grid.SetRow(numberText, 1);
        content.Children.Add(numberText);

        string displayName;
        if (display.IsScreenBridge)
        {
            string serial = _preferences.TryGetValue(
                display.DeviceName,
                out DisplayPreference? cardPreference)
                ? cardPreference.DeviceSerial
                : string.Empty;
            AdbDeviceInfo? assigned =
                string.IsNullOrWhiteSpace(serial)
                    ? null
                    : _adbDevices.FirstOrDefault(device =>
                        device.Serial.Equals(
                            serial,
                            StringComparison.OrdinalIgnoreCase));
            displayName = assigned?.Model ?? "未指派";
        }
        else
        {
            displayName = display.FriendlyName;
        }
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (HasActiveStream(display.DeviceName))
        {
            footer.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = ConnectedBrush,
            });
        }
        footer.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 10.5,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            MaxWidth = Math.Max(80, width - 30),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetRow(footer, 2);
        content.Children.Add(footer);

        card.Child = content;
        Panel.SetZIndex(card, display.IsScreenBridge ? 10 : 1);
        return card;
    }

    private void MonitorCard_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (_busy
            || sender is not Border card
            || card.Tag is not DisplayInfo display
            || !display.IsScreenBridge
            || IsInsideButton(eventArgs.OriginalSource as DependencyObject))
        {
            return;
        }

        _draggedCard = card;
        _draggedDisplay = display;
        _dragStartPointer = eventArgs.GetPosition(DisplayCanvas);
        _dragStartLeft = Canvas.GetLeft(card);
        _dragStartTop = Canvas.GetTop(card);
        card.Opacity = 0.9;
        Panel.SetZIndex(card, 100);
        card.CaptureMouse();
        eventArgs.Handled = true;
    }

    private void MonitorCard_MouseMove(
        object sender,
        WpfMouseEventArgs eventArgs)
    {
        if (_draggedCard == null
            || sender != _draggedCard
            || eventArgs.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        WpfPoint pointer = eventArgs.GetPosition(DisplayCanvas);
        double left = _dragStartLeft + pointer.X - _dragStartPointer.X;
        double top = _dragStartTop + pointer.Y - _dragStartPointer.Y;
        left = Math.Clamp(
            left,
            0,
            Math.Max(0, DisplayCanvas.ActualWidth - _draggedCard.Width));
        top = Math.Clamp(
            top,
            0,
            Math.Max(0, DisplayCanvas.ActualHeight - _draggedCard.Height));
        Canvas.SetLeft(_draggedCard, left);
        Canvas.SetTop(_draggedCard, top);
    }

    private async void MonitorCard_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (_draggedCard == null
            || _draggedDisplay == null
            || sender != _draggedCard)
        {
            return;
        }

        Border card = _draggedCard;
        DisplayInfo display = _draggedDisplay;
        double left = Canvas.GetLeft(card);
        double top = Canvas.GetTop(card);
        card.ReleaseMouseCapture();
        card.Opacity = 1;
        _draggedCard = null;
        _draggedDisplay = null;
        eventArgs.Handled = true;

        // A press without meaningful movement is a click: open settings
        // instead of applying a topology change.
        if (Math.Abs(left - _dragStartLeft) < 4
            && Math.Abs(top - _dragStartTop) < 4)
        {
            OpenSettingsPanel(display.DeviceName);
            return;
        }

        int targetX = checked((int)Math.Round(
            (left - _canvasOriginX) / _canvasScale));
        int targetY = checked((int)Math.Round(
            (top - _canvasOriginY) / _canvasScale));
        (targetX, targetY) = SnapDisplayPosition(
            display,
            targetX,
            targetY);
        if (targetX == display.X && targetY == display.Y)
        {
            RenderDisplayTopology();
            return;
        }
        await ApplyDisplayPositionAsync(display, targetX, targetY);
    }

    private (int X, int Y) SnapDisplayPosition(
        DisplayInfo display,
        int x,
        int y)
    {
        int threshold = Math.Max(
            40,
            checked((int)Math.Round(14 / _canvasScale)));
        int bestX = x;
        int bestY = y;
        int xDistance = threshold + 1;
        int yDistance = threshold + 1;
        foreach (DisplayInfo other in _displays.Where(
                     other => !other.DeviceName.Equals(
                         display.DeviceName,
                         StringComparison.OrdinalIgnoreCase)))
        {
            int[] xCandidates =
            {
                other.X - display.Width,
                other.X + other.Width,
                other.X,
                other.X + other.Width - display.Width,
            };
            foreach (int candidate in xCandidates)
            {
                int distance = Math.Abs(candidate - x);
                if (distance < xDistance)
                {
                    bestX = candidate;
                    xDistance = distance;
                }
            }

            int[] yCandidates =
            {
                other.Y - display.Height,
                other.Y + other.Height,
                other.Y,
                other.Y + other.Height - display.Height,
            };
            foreach (int candidate in yCandidates)
            {
                int distance = Math.Abs(candidate - y);
                if (distance < yDistance)
                {
                    bestY = candidate;
                    yDistance = distance;
                }
            }
        }
        return (bestX, bestY);
    }

    private async Task ApplyDisplayPositionAsync(
        DisplayInfo display,
        int x,
        int y)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        bool restartStream = HasActiveStream(display.DeviceName);
        DisplayPreference? restartPreference =
            _preferences.TryGetValue(
                display.DeviceName,
                out DisplayPreference? value)
                ? value
                : null;
        try
        {
            TopologyStatusText.Text = "正在安全套用顯示器位置…";
            if (restartStream)
            {
                await StopStreamingAsync(display.DeviceName);
            }
            DisplayInfo positioned = _layout.SetDisplayPosition(
                display.DeviceName,
                x,
                y);
            await Task.Delay(300);
            RefreshDisplayTopology();
            string activeDeviceName =
                _layout.FindDisplayByMonitorDevicePath(
                    positioned.MonitorDevicePath)
                ?.DeviceName
                ?? throw new InvalidOperationException(
                    "Windows 在變更位置後未保留選取的顯示器。");
            CaptureDisplaySettings(activeDeviceName);
            if (restartStream
                && restartPreference != null)
            {
                await StartStreamingAsync(
                    activeDeviceName,
                    restartPreference);
            }
        }
        catch (PairingCancelledException)
        {
            StreamStateText.Text = "配對已取消";
        }
        catch (Exception error)
        {
            RefreshDisplayTopology();
            MessageBox.Show(
                this,
                error.Message,
                "無法調整顯示器位置",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
        }
    }

    private async void AddDisplayButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }

        int existingCount = _displays.Count(
            display => display.IsScreenBridge);
        if (existingCount >= VirtualDisplayController.MaximumMonitors)
        {
            MessageBox.Show(
                this,
                $"目前最多可同時建立 "
                    + $"{VirtualDisplayController.MaximumMonitors} 個 "
                    + "ScreenBridge 顯示器。",
                "已達多螢幕上限",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _busy = true;
        int? addedMonitorIndex = null;
        IReadOnlyList<OwnedDisplaySnapshot> existingDisplaySnapshots =
            Array.Empty<OwnedDisplaySnapshot>();
        UpdateActionStates();
        TopologyStatusText.Text = "正在建立 ScreenBridge 顯示器…";
        try
        {
            existingDisplaySnapshots =
                CaptureOwnedDisplaySnapshots();
            string[] monitorDevicePathsBeforeCreate = _displays
                .Where(display =>
                    !string.IsNullOrWhiteSpace(
                        display.MonitorDevicePath))
                .Select(display => display.MonitorDevicePath)
                .ToArray();
            string displayAgent = ToolLocator.FindDisplayAgent();
            _displayController ??= await OpenDisplayControllerAsync(
                displayAgent,
                CancellationToken.None);
            int expectedMonitorIndex =
                _displayController.GetNextAvailableMonitorIndex();
            SavedDisplaySettings? saved =
                _displaySettingsStore.Find(expectedMonitorIndex);
            var assignedDevices = new HashSet<string>(
                _preferences.Values
                    .Where(preference =>
                        !string.IsNullOrWhiteSpace(
                            preference.DeviceSerial))
                    .Select(preference => preference.DeviceSerial),
                StringComparer.OrdinalIgnoreCase);
            bool restoreSavedDevice =
                saved != null
                && !string.IsNullOrWhiteSpace(saved.DeviceSerial)
                && !assignedDevices.Contains(saved.DeviceSerial);
            AdbDeviceInfo? assignedDevice = restoreSavedDevice
                ? _adbDevices.FirstOrDefault(device =>
                    device.Serial.Equals(
                        saved!.DeviceSerial,
                        StringComparison.OrdinalIgnoreCase))
                : _adbDevices.FirstOrDefault(device =>
                    !assignedDevices.Contains(device.Serial));
            string assignedSerial = restoreSavedDevice
                ? saved!.DeviceSerial
                : assignedDevice?.Serial ?? string.Empty;
            int nativeWidth = saved?.IsNative == true
                ? saved.Width
                : assignedDevice?.HasNativeResolution == true
                ? Math.Max(
                    assignedDevice.NativeWidth,
                    assignedDevice.NativeHeight)
                : saved?.NativeWidth > 0
                    ? Math.Max(saved.NativeWidth, saved.NativeHeight)
                : 0;
            int nativeHeight = saved?.IsNative == true
                ? saved.Height
                : assignedDevice?.HasNativeResolution == true
                ? Math.Min(
                    assignedDevice.NativeWidth,
                    assignedDevice.NativeHeight)
                : saved?.NativeHeight > 0
                    ? Math.Min(saved.NativeWidth, saved.NativeHeight)
                : 0;
            int physicalWidthMm =
                assignedDevice?.HasPhysicalSize == true
                    ? assignedDevice.PhysicalWidthMm
                    : saved?.PhysicalWidthMm ?? 0;
            int physicalHeightMm =
                assignedDevice?.HasPhysicalSize == true
                    ? assignedDevice.PhysicalHeightMm
                    : saved?.PhysicalHeightMm ?? 0;
            (physicalWidthMm, physicalHeightMm) =
                OrientPhysicalSize(
                    physicalWidthMm,
                    physicalHeightMm,
                    nativeWidth,
                    nativeHeight);
            addedMonitorIndex = await _displayController.AddMonitorAsync(
                TimeSpan.FromSeconds(10),
                CancellationToken.None,
                nativeWidth,
                nativeHeight,
                physicalWidthMm,
                physicalHeightMm);
            if (addedMonitorIndex.Value != expectedMonitorIndex)
            {
                throw new InvalidOperationException(
                    "ScreenBridge 驅動回傳了錯誤的顯示器插槽。");
            }
            DisplayInfo info =
                await _layout.WaitForScreenBridgeDisplayAsync(
                    CancellationToken.None,
                    monitorDevicePathsBeforeCreate);
            _ownedMonitorIndices[info.DeviceName] =
                addedMonitorIndex.Value;
            _ownedMonitorDevicePaths[addedMonitorIndex.Value] =
                info.MonitorDevicePath;
            if (saved != null)
            {
                _preferences[info.DeviceName] =
                    RestoreDeviceRefreshRate(
                        CreatePreference(
                            saved,
                            assignedSerial));
            }
            else
            {
                EnsurePreference(info);
            }
            await Task.Delay(600);
            await RestoreOwnedDisplaySnapshotsAsync(
                existingDisplaySnapshots);
            RebindOwnedDisplays(_layout.GetActiveDisplays());
            info = _layout.FindDisplayByMonitorDevicePath(
                    info.MonitorDevicePath)
                ?? throw new InvalidOperationException(
                    "Windows 在更新顯示拓撲後未保留新建立的 "
                    + "ScreenBridge 顯示器。");
            if (saved != null)
            {
                info = await RestoreSavedDisplaySettingsAsync(
                    info.DeviceName,
                    saved);
            }
            RefreshDisplayTopology();
            CaptureDisplaySettings(info.DeviceName);
            OpenSettingsPanel(info.DeviceName);
        }
        catch (Exception error)
        {
            if (addedMonitorIndex is int monitorIndex)
            {
                string? ownedDeviceName = _ownedMonitorIndices
                    .FirstOrDefault(entry =>
                        entry.Value == monitorIndex)
                    .Key;
                if (!string.IsNullOrWhiteSpace(ownedDeviceName))
                {
                    _ownedMonitorIndices.Remove(ownedDeviceName);
                    _preferences.Remove(ownedDeviceName);
                }
                _ownedMonitorDevicePaths.Remove(monitorIndex);
                try
                {
                    _displayController?.RemoveMonitor(monitorIndex);
                }
                catch
                {
                }
            }
            if (existingDisplaySnapshots.Count > 0)
            {
                await Task.Delay(500);
                try
                {
                    await RestoreOwnedDisplaySnapshotsAsync(
                        existingDisplaySnapshots);
                }
                catch (Exception)
                {
                }
            }
            RefreshDisplayTopology();
            MessageBox.Show(
                this,
                "無法啟用新的 ScreenBridge 顯示器。\n\n"
                    + error.Message,
                "無法新增顯示器",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
        }
    }

    private void OpenSettingsPanel(string deviceName)
    {
        DisplayInfo? display = _layout.FindDisplay(deviceName);
        if (display == null || !display.IsScreenBridge)
        {
            return;
        }
        _settingsDisplayDeviceName = display.DeviceName;
        EnsurePreference(display);
        SettingsPanel.Visibility = Visibility.Visible;
        PopulateSettingsPanel();
        RenderDisplayTopology();
    }

    private void CloseSettingsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        CloseSettingsPanel();
    }

    private void CloseSettingsPanel()
    {
        _settingsDisplayDeviceName = null;
        SettingsPanel.Visibility = Visibility.Collapsed;
        RenderDisplayTopology();
    }

    private void PopulateSettingsPanel()
    {
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        DisplayInfo? display =
            _layout.FindDisplay(_settingsDisplayDeviceName);
        if (display == null)
        {
            CloseSettingsPanel();
            return;
        }

        DisplayPreference preference = EnsurePreference(display);

        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(preference.DeviceSerial);
            PopulateResolutionChoices(display, preference);
            PopulateFpsChoices(
                GetPreferredDeviceRefreshRate(
                    DeviceComboBox.SelectedItem
                        as AdbDeviceInfo,
                    preference.Fps));
            int[] bitrates =
            {
                10, 20, 30, 40, 50, 60, 80, 100, 120, 150,
            };
            BitrateComboBox.ItemsSource = bitrates;
            BitrateComboBox.SelectedItem =
                bitrates.Contains(preference.BitrateMbps)
                    ? preference.BitrateMbps
                    : 120;
            StreamProcessState? activeStream =
                GetActiveStream(display.DeviceName);
            StreamStateText.Text = activeStream == null
                ? "待機中"
                : $"串流中 · {activeStream.DeviceDisplayName}";
        }
        finally
        {
            _updatingSettings = false;
        }
        UpdateActionStates();
    }

    private void DeviceComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        if (_updatingSettings || _settingsDisplayDeviceName == null)
        {
            return;
        }
        if (eventArgs.RemovedItems
                .OfType<AdbDeviceInfo>()
                .FirstOrDefault() is AdbDeviceInfo previousDevice
            && FpsComboBox.SelectedItem is int previousFps)
        {
            RememberDeviceRefreshRate(
                previousDevice.Serial,
                previousFps);
        }
        DisplayInfo? display =
            _layout.FindDisplay(_settingsDisplayDeviceName);
        if (display == null)
        {
            return;
        }

        ResolutionChoice? previousChoice =
            ResolutionComboBox.SelectedItem as ResolutionChoice;
        DisplayPreference preference = EnsurePreference(display);
        int preferredFps = GetPreferredDeviceRefreshRate(
            DeviceComboBox.SelectedItem as AdbDeviceInfo,
            preference.Fps);
        if (previousChoice != null)
        {
            preference = preference with
            {
                Width = previousChoice.Width,
                Height = previousChoice.Height,
                IsNative = previousChoice.IsNative,
            };
        }

        _updatingSettings = true;
        try
        {
            PopulateResolutionChoices(
                display,
                preference,
                previousChoice);
            PopulateFpsChoices(preferredFps);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private void PopulateResolutionChoices(
        DisplayInfo display,
        DisplayPreference preference,
        ResolutionChoice? preferredChoice = null)
    {
        _selectedDisplayModes = _layout.GetSupportedModes(
            display.DeviceName);
        ResolutionChoice[] standardResolutions = _selectedDisplayModes
            .Select(mode => new ResolutionChoice(
                mode.Width,
                mode.Height,
                false))
            .Distinct()
            .OrderByDescending(resolution =>
                resolution.Width >= resolution.Height)
            .ThenByDescending(resolution =>
                (long)resolution.Width * resolution.Height)
            .ThenByDescending(resolution => resolution.Width)
            .ToArray();

        ResolutionChoice[] nativeResolutions =
            CreateNativeResolutionChoices(
                display,
                DeviceComboBox.SelectedItem as AdbDeviceInfo);
        ResolutionChoice[] resolutions = nativeResolutions.Length == 0
            ? standardResolutions
            : nativeResolutions
                .Concat(standardResolutions.Where(resolution =>
                    !nativeResolutions.Any(native =>
                        resolution.Width == native.Width
                        && resolution.Height == native.Height)))
                .ToArray();

        int preferredWidth =
            preferredChoice?.Width ?? preference.Width;
        int preferredHeight =
            preferredChoice?.Height ?? preference.Height;
        _resolutionPortrait = preferredHeight > preferredWidth;
        UpdateOrientationButtons();
        ResolutionChoice[] oriented = resolutions
            .Where(resolution => _resolutionPortrait
                ? resolution.Height > resolution.Width
                : resolution.Width >= resolution.Height)
            .ToArray();
        if (oriented.Length > 0)
        {
            resolutions = oriented;
        }

        ResolutionComboBox.ItemsSource = resolutions;
        bool preferNative =
            preferredChoice?.IsNative == true
            || (preferredChoice == null && preference.IsNative);
        bool preferLandscape = !_resolutionPortrait;
        ResolutionChoice? preferredNative =
            nativeResolutions.FirstOrDefault(resolution =>
                resolution.Width == preferredWidth
                && resolution.Height == preferredHeight)
            ?? nativeResolutions.FirstOrDefault(resolution =>
                (resolution.Width >= resolution.Height)
                    == preferLandscape)
            ?? nativeResolutions.FirstOrDefault();
        ResolutionComboBox.SelectedItem =
            (preferNative ? preferredNative : null)
            ?? resolutions.FirstOrDefault(resolution =>
                !resolution.IsNative
                && resolution.Width
                    == preferredWidth
                && resolution.Height
                    == preferredHeight)
            ?? resolutions.FirstOrDefault(resolution =>
                resolution.Width == display.Width
                && resolution.Height == display.Height)
            ?? resolutions.FirstOrDefault();
    }

    private static ResolutionChoice[] CreateNativeResolutionChoices(
        DisplayInfo display,
        AdbDeviceInfo? device)
    {
        if (device == null || !device.HasNativeResolution)
        {
            return Array.Empty<ResolutionChoice>();
        }
        int longer = Math.Max(
            device.NativeWidth,
            device.NativeHeight);
        int shorter = Math.Min(
            device.NativeWidth,
            device.NativeHeight);
        var landscape =
            new ResolutionChoice(longer, shorter, true);
        if (longer == shorter)
        {
            return new[] { landscape };
        }
        var portrait =
            new ResolutionChoice(shorter, longer, true);
        return display.Width >= display.Height
            ? new[] { landscape, portrait }
            : new[] { portrait, landscape };
    }

    private void OrientationButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        bool portrait = ReferenceEquals(sender, PortraitButton);
        if (_resolutionPortrait == portrait
            || _settingsDisplayDeviceName == null)
        {
            return;
        }
        DisplayInfo? display =
            _layout.FindDisplay(_settingsDisplayDeviceName);
        if (display == null)
        {
            return;
        }
        DisplayPreference preference = EnsurePreference(display);
        ResolutionChoice swapped =
            ResolutionComboBox.SelectedItem is ResolutionChoice current
                ? current with
                {
                    Width = current.Height,
                    Height = current.Width,
                }
                : new ResolutionChoice(
                    preference.Height,
                    preference.Width,
                    preference.IsNative);
        int preferredFps = FpsComboBox.SelectedItem is int fps
            ? fps
            : preference.Fps;
        _updatingSettings = true;
        try
        {
            PopulateResolutionChoices(display, preference, swapped);
            PopulateFpsChoices(preferredFps);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private void UpdateOrientationButtons()
    {
        Brush active = new SolidColorBrush(
            Color.FromRgb(0x2E, 0x2E, 0x36));
        Brush inactive = Brushes.Transparent;
        Brush activeText = (Brush)FindResource("TextBrush");
        Brush inactiveText = (Brush)FindResource("MutedTextBrush");
        LandscapeButton.Background =
            _resolutionPortrait ? inactive : active;
        PortraitButton.Background =
            _resolutionPortrait ? active : inactive;
        LandscapeButton.Foreground =
            _resolutionPortrait ? inactiveText : activeText;
        PortraitButton.Foreground =
            _resolutionPortrait ? activeText : inactiveText;
    }

    private void ResolutionComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (!_updatingSettings)
        {
            int preferredFps =
                FpsComboBox.SelectedItem is int current
                    ? current
                    : 120;
            PopulateFpsChoices(preferredFps);
        }
    }

    private void PopulateFpsChoices(int preferredFps)
    {
        if (ResolutionComboBox.SelectedItem is not ResolutionChoice resolution)
        {
            FpsComboBox.ItemsSource = Array.Empty<int>();
            return;
        }
        int? deviceMaximumRefreshRate =
            GetSelectedDeviceMaximumRefreshRate();
        int[] frameRates = resolution.IsNative
            ? SupportedRefreshRates.ToArray()
            : _selectedDisplayModes
                .Where(mode =>
                    mode.Width == resolution.Width
                    && mode.Height == resolution.Height)
                .Select(mode => mode.RefreshRate)
                .Distinct()
                .OrderByDescending(fps => fps)
                .ToArray();
        if (deviceMaximumRefreshRate is int maximumRefreshRate)
        {
            frameRates = frameRates
                .Where(fps => fps <= maximumRefreshRate)
                .ToArray();
        }
        FpsComboBox.ItemsSource = frameRates;
        if (frameRates.Length == 0)
        {
            FpsComboBox.SelectedItem = null;
            return;
        }
        int selectedFps = frameRates.Contains(preferredFps)
            ? preferredFps
            : frameRates
                .Where(fps => fps <= preferredFps)
                .DefaultIfEmpty(frameRates.Max())
                .Max();
        FpsComboBox.SelectedItem = selectedFps;
    }

    private int? GetSelectedDeviceMaximumRefreshRate()
    {
        return DeviceComboBox.SelectedItem is AdbDeviceInfo device
            ? GetDeviceMaximumRefreshRate(device)
            : null;
    }

    private int GetDeviceMaximumRefreshRate(
        string deviceSerial)
    {
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(
            candidate => candidate.Serial.Equals(
                deviceSerial,
                StringComparison.OrdinalIgnoreCase));
        return device == null
            ? int.MaxValue
            : GetDeviceMaximumRefreshRate(device);
    }

    private static int GetDeviceMaximumRefreshRate(
        AdbDeviceInfo device)
    {
        return device.HasMaximumRefreshRate
            ? device.MaximumRefreshRate
            : DefaultDeviceMaximumRefreshRate;
    }

    private int GetPreferredDeviceRefreshRate(
        AdbDeviceInfo? device,
        int fallback)
    {
        if (device == null)
        {
            return fallback;
        }
        return _displaySettingsStore.FindDeviceRefreshRate(
                device.Serial)
            ?? GetDeviceMaximumRefreshRate(device);
    }

    private DisplayPreference RestoreDeviceRefreshRate(
        DisplayPreference preference)
    {
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            return preference;
        }
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(
            candidate => candidate.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        int fps = _displaySettingsStore.FindDeviceRefreshRate(
                preference.DeviceSerial)
            ?? (device == null
                ? preference.Fps
                : GetDeviceMaximumRefreshRate(device));
        return ClampPreferenceRefreshRate(
            preference with
            {
                Fps = fps,
            });
    }

    private void RememberDeviceRefreshRate(
        string deviceSerial,
        int refreshRate)
    {
        try
        {
            _displaySettingsStore.RememberDeviceRefreshRate(
                deviceSerial,
                refreshRate);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    private DisplayPreference ClampPreferenceRefreshRate(
        DisplayPreference preference)
    {
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            return preference;
        }
        int maximumRefreshRate = GetDeviceMaximumRefreshRate(
            preference.DeviceSerial);
        if (preference.Fps <= maximumRefreshRate)
        {
            return preference;
        }
        int fps = SupportedRefreshRates
            .Where(candidate => candidate <= maximumRefreshRate)
            .DefaultIfEmpty(DefaultDeviceMaximumRefreshRate)
            .Max();
        return preference with
        {
            Fps = fps,
        };
    }

    private void PopulateDeviceChoices(string preferredSerial)
    {
        var reservedDevices = new HashSet<string>(
            _preferences
                .Where(entry =>
                    !entry.Key.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(
                        entry.Value.DeviceSerial))
                .Select(entry => entry.Value.DeviceSerial),
            StringComparer.OrdinalIgnoreCase);
        AdbDeviceInfo[] availableDevices = _adbDevices
            .Where(device =>
                !reservedDevices.Contains(device.Serial)
                && !_streamProcesses.Values.Any(state =>
                    state.IsRunning
                    && !state.DisplayDeviceName.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase)
                    && state.DeviceSerial.Equals(
                        device.Serial,
                        StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        DeviceComboBox.ItemsSource = availableDevices;
        AdbDeviceInfo? selected = availableDevices.FirstOrDefault(
            device => device.Serial.Equals(
                preferredSerial,
                StringComparison.OrdinalIgnoreCase))
            ?? availableDevices.FirstOrDefault();
        DeviceComboBox.SelectedItem = selected;
    }

    private async void ApplySettingsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_settingsDisplayDeviceName == null || _busy)
        {
            return;
        }
        DisplayPreference? requested = ReadSettingsPanel();
        if (requested == null)
        {
            return;
        }
        await ApplyDisplaySettingsAsync(
            _settingsDisplayDeviceName,
            requested);
    }

    private async Task EnsureDisplayModeAvailableAsync(
        string deviceName,
        DisplayPreference requested)
    {
        bool IsAvailable()
        {
            return _layout.GetSupportedModes(deviceName)
                .Any(mode =>
                    mode.Width == requested.Width
                    && mode.Height == requested.Height
                    && mode.RefreshRate == requested.Fps);
        }

        if (IsAvailable())
        {
            return;
        }
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (IsAvailable())
            {
                return;
            }
            await Task.Delay(100);
        }
        if (!requested.IsNative)
        {
            throw new InvalidOperationException(
                $"ScreenBridge 驅動沒有提供 "
                    + $"{requested.Width}×{requested.Height} "
                    + $"@ {requested.Fps} Hz。");
        }
        throw new InvalidOperationException(
            $"Windows 未接受 {requested.Width}×"
                + $"{requested.Height} @ {requested.Fps} Hz "
                + "原生顯示模式。請重新套用裝置設定。");
    }

    private bool IsDisplayModeAvailable(
        string deviceName,
        DisplayPreference requested)
    {
        return _layout.GetSupportedModes(deviceName).Any(mode =>
            mode.Width == requested.Width
            && mode.Height == requested.Height
            && mode.RefreshRate == requested.Fps);
    }

    private async Task<MonitorReplacementProfile>
        CreateMonitorReplacementProfileAsync(
            DisplayPreference requested,
            SavedDisplaySettings? previousSettings,
            bool deviceChanged)
    {
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(candidate =>
            candidate.Serial.Equals(
                requested.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (device == null)
        {
            throw new InvalidOperationException(
                "找不到剛才選取的 Android 裝置，請重新整理 USB 裝置。");
        }
        if (!device.HasNativeResolution || !device.HasPhysicalSize)
        {
            device = await ReadDisplayMetricsAsync(
                ToolLocator.FindAdb(),
                device);
            _adbDevices = _adbDevices
                .Select(candidate => candidate.Serial.Equals(
                        device.Serial,
                        StringComparison.OrdinalIgnoreCase)
                    ? device
                    : candidate)
                .ToArray();
        }
        if (!device.HasNativeResolution)
        {
            throw new InvalidOperationException(
                "無法讀取選取裝置的原生解析度，"
                    + "請確認 USB 偵錯仍保持連線後再試一次。");
        }

        int nativeWidth;
        int nativeHeight;
        if (requested.IsNative)
        {
            bool matchesDevice =
                device.NativeWidth == requested.Width
                    && device.NativeHeight == requested.Height
                || device.NativeWidth == requested.Height
                    && device.NativeHeight == requested.Width;
            if (!matchesDevice)
            {
                throw new InvalidOperationException(
                    "裝置回報的原生解析度已變更，"
                        + "請重新選擇一次原生解析度。");
            }
            nativeWidth = requested.Width;
            nativeHeight = requested.Height;
        }
        else
        {
            int longer = Math.Max(
                device.NativeWidth,
                device.NativeHeight);
            int shorter = Math.Min(
                device.NativeWidth,
                device.NativeHeight);
            bool landscape = requested.Width >= requested.Height;
            nativeWidth = landscape ? longer : shorter;
            nativeHeight = landscape ? shorter : longer;
        }

        int physicalWidthMm = device.HasPhysicalSize
            ? device.PhysicalWidthMm
            : !deviceChanged
                ? previousSettings?.PhysicalWidthMm ?? 0
                : 0;
        int physicalHeightMm = device.HasPhysicalSize
            ? device.PhysicalHeightMm
            : !deviceChanged
                ? previousSettings?.PhysicalHeightMm ?? 0
                : 0;
        (physicalWidthMm, physicalHeightMm) = OrientPhysicalSize(
            physicalWidthMm,
            physicalHeightMm,
            nativeWidth,
            nativeHeight);
        return new MonitorReplacementProfile(
            nativeWidth,
            nativeHeight,
            physicalWidthMm,
            physicalHeightMm);
    }

    private async Task<string> ReplaceOwnedDisplayAsync(
        string deviceName,
        int monitorIndex,
        DisplayInfo previousDisplay,
        DisplayPreference requested,
        MonitorReplacementProfile profile,
        IReadOnlyList<OwnedDisplaySnapshot> otherDisplaySnapshots)
    {
        string displayAgent = ToolLocator.FindDisplayAgent();
        _displayController ??= await OpenDisplayControllerAsync(
            displayAgent,
            CancellationToken.None);

        string[] otherOwnedMonitorDevicePaths =
            _ownedMonitorDevicePaths
            .Where(entry => entry.Key != monitorIndex)
            .Select(entry => entry.Value)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        _displayController.ReplaceMonitor(
            monitorIndex,
            profile.NativeWidth,
            profile.NativeHeight,
            profile.PhysicalWidthMm,
            profile.PhysicalHeightMm);

        DisplayInfo replacement =
            await _layout.WaitForScreenBridgeReplacementAsync(
                CancellationToken.None,
                otherOwnedMonitorDevicePaths,
                profile.NativeWidth,
                profile.NativeHeight,
                requested.Fps);

        _preferences[deviceName] = requested;
        _ownedMonitorDevicePaths[monitorIndex] =
            replacement.MonitorDevicePath;
        RebindOwnedDisplays(_layout.GetActiveDisplays());

        await RestoreOwnedDisplaySnapshotsAsync(
            otherDisplaySnapshots);
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        replacement = _layout.FindDisplayByMonitorDevicePath(
                replacement.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "Windows 在切換裝置後未保留 ScreenBridge 顯示器。");
        await EnsureDisplayModeAvailableAsync(
            replacement.DeviceName,
            requested);
        int centeredX = previousDisplay.X
            + (previousDisplay.Width - requested.Width) / 2;
        int centeredY = previousDisplay.Y
            + (previousDisplay.Height - requested.Height) / 2;
        replacement = _layout.RestoreDisplayState(
            replacement.DeviceName,
            requested.Width,
            requested.Height,
            requested.Fps,
            centeredX,
            centeredY,
            previousDisplay.Orientation,
            previousDisplay.FixedOutput);
        await Task.Delay(450);
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        return _layout.FindDisplayByMonitorDevicePath(
                replacement.MonitorDevicePath)
            ?.DeviceName
            ?? throw new InvalidOperationException(
                "Windows 在套用顯示設定後未保留 ScreenBridge 顯示器。");
    }

    private async Task ApplyDisplaySettingsAsync(
        string deviceName,
        DisplayPreference requested,
        bool startStreamWhenStopped = false)
    {
        DisplayInfo? current = _layout.FindDisplay(deviceName);
        if (current == null)
        {
            throw new InvalidOperationException(
                "Windows 找不到選取的 ScreenBridge 顯示器。");
        }

        DisplayPreference previousPreference = EnsurePreference(current);
        bool restartStream = HasActiveStream(deviceName);
        bool shouldStartStream =
            restartStream || startStreamWhenStopped;
        string activeDeviceName = deviceName;
        string activeMonitorDevicePath =
            current.MonitorDevicePath;

        _busy = true;
        UpdateActionStates();
        try
        {
            if (shouldStartStream
                && string.IsNullOrWhiteSpace(
                    requested.DeviceSerial))
            {
                throw new InvalidOperationException(
                    "請先選擇要接收這個螢幕的 Android 裝置。");
            }
            if (!string.IsNullOrWhiteSpace(
                    requested.DeviceSerial))
            {
                EnsureDeviceAssignmentAvailable(
                    deviceName,
                    requested.DeviceSerial);
            }
            requested = ClampPreferenceRefreshRate(requested);

            bool deviceChanged =
                !previousPreference.DeviceSerial.Equals(
                    requested.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase);
            bool modeChanged =
                current.Width != requested.Width
                || current.Height != requested.Height
                || current.RefreshRate != requested.Fps;
            bool modeAvailable =
                IsDisplayModeAvailable(deviceName, requested);
            bool requiresReplacement =
                deviceChanged
                    && !string.IsNullOrWhiteSpace(
                        requested.DeviceSerial)
                || requested.IsNative && !modeAvailable;

            int monitorIndex = -1;
            MonitorReplacementProfile? replacementProfile = null;
            IReadOnlyList<OwnedDisplaySnapshot>
                otherDisplaySnapshots =
                    Array.Empty<OwnedDisplaySnapshot>();
            if (requiresReplacement)
            {
                if (!_ownedMonitorIndices.TryGetValue(
                        deviceName,
                        out monitorIndex))
                {
                    throw new InvalidOperationException(
                        "無法識別這個虛擬螢幕的驅動插槽。"
                            + "請移除後重新新增螢幕。");
                }
                CaptureDisplaySettings(deviceName);
                SavedDisplaySettings? previousSettings =
                    _displaySettingsStore.Find(monitorIndex);
                replacementProfile =
                    await CreateMonitorReplacementProfileAsync(
                        requested,
                        previousSettings,
                        deviceChanged);
                otherDisplaySnapshots =
                    CaptureOwnedDisplaySnapshots(deviceName);
            }
            else if (modeChanged)
            {
                await EnsureDisplayModeAvailableAsync(
                    deviceName,
                    requested);
            }
            if (restartStream)
            {
                await StopStreamingAsync(deviceName);
            }

            if (requiresReplacement)
            {
                StreamStateText.Text =
                    "正在切換 Android 顯示器…";
                activeDeviceName = await ReplaceOwnedDisplayAsync(
                    deviceName,
                    monitorIndex,
                    current,
                    requested,
                    replacementProfile!,
                    otherDisplaySnapshots);
                activeMonitorDevicePath =
                    _ownedMonitorDevicePaths[monitorIndex];
            }
            else
            {
                _preferences[activeDeviceName] = requested;
                if (modeChanged)
                {
                    StreamStateText.Text = "正在套用顯示模式…";
                    current = _layout.SetDisplayMode(
                        activeDeviceName,
                        requested.Width,
                        requested.Height,
                        requested.Fps);
                    activeMonitorDevicePath =
                        current.MonitorDevicePath;
                    await Task.Delay(400);
                }
            }

            RefreshDisplayTopology();
            activeDeviceName =
                _layout.FindDisplayByMonitorDevicePath(
                    activeMonitorDevicePath)
                ?.DeviceName
                ?? throw new InvalidOperationException(
                    "Windows 在套用設定後未保留選取的 "
                    + "ScreenBridge 顯示器。");
            CaptureDisplaySettings(activeDeviceName);
            if (shouldStartStream)
            {
                await StartStreamingAsync(
                    activeDeviceName,
                    requested);
            }
            PopulateSettingsPanel();
        }
        catch (PairingCancelledException)
        {
            StreamStateText.Text = "配對已取消";
        }
        catch (Exception error)
        {
            RefreshDisplayTopology();
            MessageBox.Show(
                this,
                error.Message,
                "無法套用顯示設定",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
        }
    }

    private DisplayPreference? ReadSettingsPanel()
    {
        if (ResolutionComboBox.SelectedItem is not ResolutionChoice resolution
            || FpsComboBox.SelectedItem is not int fps
            || BitrateComboBox.SelectedItem is not int bitrate)
        {
            MessageBox.Show(
                this,
                "請選擇解析度、FPS 與串流頻寬。",
                "顯示設定不完整",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return null;
        }
        string serial =
            (DeviceComboBox.SelectedItem as AdbDeviceInfo)?.Serial
            ?? string.Empty;
        return new DisplayPreference(
            resolution.Width,
            resolution.Height,
            fps,
            bitrate,
            serial,
            resolution.IsNative);
    }

    private async void StreamButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy || _settingsDisplayDeviceName == null)
        {
            return;
        }
        if (HasActiveStream(_settingsDisplayDeviceName))
        {
            await StopStreamingAsync(_settingsDisplayDeviceName);
            return;
        }

        DisplayPreference? preference = ReadSettingsPanel();
        if (preference == null)
        {
            return;
        }
        await ApplyDisplaySettingsAsync(
            _settingsDisplayDeviceName,
            preference,
            startStreamWhenStopped: true);
    }

    private async Task StartStreamingAsync(
        string displayDeviceName,
        DisplayPreference preference)
    {
        DisplayInfo? resolvedDisplay = null;
        if (_ownedMonitorIndices.TryGetValue(
                displayDeviceName,
                out int ownedMonitorIndex)
            && _ownedMonitorDevicePaths.TryGetValue(
                ownedMonitorIndex,
                out string? ownedMonitorDevicePath))
        {
            resolvedDisplay =
                _layout.FindDisplayByMonitorDevicePath(
                    ownedMonitorDevicePath);
        }
        DisplayInfo display = resolvedDisplay
            ?? _layout.FindDisplay(displayDeviceName)
            ?? throw new InvalidOperationException(
                "Windows 找不到 ScreenBridge 延伸螢幕。");
        if (!display.DeviceName.Equals(
                displayDeviceName,
                StringComparison.OrdinalIgnoreCase))
        {
            RebindOwnedDisplays(_layout.GetActiveDisplays());
            displayDeviceName = display.DeviceName;
        }
        if (string.IsNullOrWhiteSpace(display.MonitorDevicePath))
        {
            throw new InvalidOperationException(
                "找不到 ScreenBridge 對應的顯示器介面。");
        }

        if (HasActiveStream(displayDeviceName))
        {
            throw new InvalidOperationException(
                "這個螢幕已有串流程序。請先停止後再重新連線。");
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(
                "找不到可用的 Android USB 裝置。"
                + "請連接手機或平板並允許 USB 偵錯。");
        }
        EnsureDeviceAssignmentAvailable(
            displayDeviceName,
            preference.DeviceSerial);
        if (!_adbDevices.Any(device => device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase)))
        {
            await RefreshConnectedDevicesAsync();
            if (!_adbDevices.Any(device => device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "選取的 Android 裝置已中斷連線。");
            }
        }

        AdbDeviceInfo selectedDevice = _adbDevices.First(device =>
            device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        StreamProcessState? deviceInUse = _streamProcesses.Values
            .FirstOrDefault(state =>
                state.IsRunning
                && state.DeviceSerial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase));
        if (deviceInUse != null)
        {
            throw new InvalidOperationException(
                $"Android 裝置「{selectedDevice.Model}」目前已由 "
                + $"{deviceInUse.DisplayDeviceName} 使用。"
                + "每支手機或平板同時只能接收一個螢幕。");
        }
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            preference.Width,
            preference.Height);

        string host = ToolLocator.FindHost();
        string adb = ToolLocator.FindAdb();
        string capture = ToolLocator.FindCapture();
        int adbPort = AllocateAdbPort();
        var startInfo = new ProcessStartInfo
        {
            FileName = host,
            WorkingDirectory = ToolLocator.ApplicationRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        AddArguments(
            startInfo,
            "stream",
            "--monitor-path",
            display.MonitorDevicePath,
            "--width",
            preference.Width.ToString(),
            "--height",
            preference.Height.ToString(),
            "--fps",
            preference.Fps.ToString(),
            "--bitrate",
            preference.BitrateMbps.ToString(),
            "--adb",
            adb,
            "--adb-serial",
            preference.DeviceSerial,
            "--adb-port",
            adbPort.ToString(),
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--capture",
            capture);

        var process = new Process
        {
            StartInfo = startInfo,
        };
        var state = new StreamProcessState(
            display.DeviceName,
            selectedDevice.DisplayName,
            preference.DeviceSerial,
            adbPort,
            process);
        process.OutputDataReceived += (_, eventArgs) =>
            Process_OutputDataReceived(state, eventArgs);
        process.ErrorDataReceived += (_, eventArgs) =>
            Process_ErrorDataReceived(state, eventArgs);
        process.Exited += (_, eventArgs) =>
            StreamProcess_Exited(state, eventArgs);
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException(
                "無法啟動 ScreenBridge Host。");
        }

        _streamProcesses[display.DeviceName] = state;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        StreamButton.Content = "停止串流";
        StreamStateText.Text = "正在連線 Android 裝置…";
        process.EnableRaisingEvents = true;
        RenderDisplayTopology();
    }

    private async Task<PairingCredential> EnsureAndroidReadyAsync(
        AdbDeviceInfo device,
        int streamWidth,
        int streamHeight)
    {
        string adb = ToolLocator.FindAdb();
        bool allowDaemonRestart = !_streamProcesses.Values.Any(
            state => state.IsRunning);
        var service = new AndroidPairingService(
            adb,
            device.Serial,
            allowDaemonRestart);
        if (!await service.IsInstalledAsync(CancellationToken.None))
        {
            MessageBoxResult install = MessageBox.Show(
                this,
                $"選擇的裝置「{device.Model}」沒有安裝 ScreenBridge。"
                    + Environment.NewLine
                    + Environment.NewLine
                    + "是否現在透過 USB 安裝？",
                "裝置尚未安裝 ScreenBridge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (install != MessageBoxResult.Yes)
            {
                throw new PairingCancelledException();
            }

            StreamStateText.Text = "正在安裝 Android ScreenBridge…";
            await service.InstallAsync(
                ToolLocator.FindAndroidApk(),
                CancellationToken.None);
            if (!await service.IsInstalledAsync(CancellationToken.None))
            {
                throw new IOException(
                    "ADB 回報安裝完成，但裝置上仍找不到 ScreenBridge。");
            }
        }

        int? installedVersion =
            await service.GetInstalledVersionCodeAsync(
                CancellationToken.None);
        if (installedVersion is int versionCode
            && versionCode < AndroidPairingService.PackagedVersionCode)
        {
            MessageBoxResult update = MessageBox.Show(
                this,
                $"「{device.Model}」上的 ScreenBridge 需要更新。"
                    + Environment.NewLine
                    + Environment.NewLine
                    + "是否現在透過 USB 更新至 "
                    + $"{AndroidPairingService.PackagedVersionName}？",
                "需要更新 Android ScreenBridge",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (update != MessageBoxResult.Yes)
            {
                throw new PairingCancelledException();
            }

            StreamStateText.Text = "正在更新 Android ScreenBridge…";
            await service.InstallAsync(
                ToolLocator.FindAndroidApk(),
                CancellationToken.None);
            int? updatedVersion =
                await service.GetInstalledVersionCodeAsync(
                    CancellationToken.None);
            if (updatedVersion is int actualVersion
                && actualVersion
                    < AndroidPairingService.PackagedVersionCode)
            {
                throw new IOException(
                    "ADB 回報更新完成，但 Android ScreenBridge "
                    + "版本仍未更新。");
            }
        }

        TrustedAndroidDevice? remembered =
            _pairingStore.Find(device.Serial);
        string existingToken =
            remembered?.PairingToken
            ?? string.Empty;
        bool rememberOnWindows = remembered != null;

        PairingDecision? ShowChallenge(PairingChallenge challenge)
        {
            StreamStateText.Text = "等待使用者確認配對碼…";
            var dialog = new PairingDialog(
                challenge.DeviceName,
                challenge.Code)
            {
                Owner = this,
            };
            if (dialog.ShowDialog() != true)
            {
                return null;
            }
            rememberOnWindows = dialog.RememberDevice;
            StreamStateText.Text = "等待 Android 裝置確認配對…";
            return new PairingDecision(rememberOnWindows);
        }

        StreamStateText.Text = string.IsNullOrWhiteSpace(existingToken)
            ? "正在要求首次配對…"
            : "正在驗證已配對裝置…";
        PairingCredential credential = await service.PairAsync(
            _pairingStore.HostId,
            existingToken,
            streamWidth,
            streamHeight,
            ShowChallenge,
            CancellationToken.None);

        credential = credential with
        {
            RememberedDevice = rememberOnWindows,
        };
        if (rememberOnWindows)
        {
            _pairingStore.Remember(
                device.Serial,
                credential.DeviceId,
                credential.DeviceName,
                credential.PairingToken);
        }
        else
        {
            _pairingStore.Forget(device.Serial);
        }

        return credential;
    }

    private async Task StopStreamingAsync(string displayDeviceName)
    {
        if (!_streamProcesses.Remove(
                displayDeviceName,
                out StreamProcessState? state))
        {
            return;
        }

        try
        {
            if (!state.Process.HasExited)
            {
                state.Process.Kill(entireProcessTree: true);
                await state.Process.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            state.Process.Dispose();
        }
        await RemoveAdbForwardAsync(
            state.DeviceSerial,
            state.AdbPort);

        if (string.Equals(
                _settingsDisplayDeviceName,
                displayDeviceName,
                StringComparison.OrdinalIgnoreCase))
        {
            StreamButton.Content = "開始串流";
            StreamStateText.Text = "待機中";
        }
        RenderDisplayTopology();
        UpdateActionStates();
    }

    private static async Task RemoveAdbForwardAsync(
        string deviceSerial,
        int adbPort)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ToolLocator.FindAdb(),
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            AddArguments(
                startInfo,
                "-s",
                deviceSerial,
                "forward",
                "--remove",
                $"tcp:{adbPort}");
            using Process? process = Process.Start(startInfo);
            if (process == null)
            {
                return;
            }
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }
        catch (SystemException)
        {
        }
    }

    private void Process_OutputDataReceived(
        StreamProcessState state,
        DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not string outputData
            || !outputData.Contains(
                "fps",
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamStateText.Text =
                        $"串流中 · {outputData}";
                }
                UsbStatusText.Text =
                    $"{_streamProcesses.Count} 個 Android USB 串流";
                UsbStatusDot.Fill = ConnectedBrush;
            }));
    }

    private void Process_ErrorDataReceived(
        StreamProcessState state,
        DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not string errorData
            || string.IsNullOrWhiteSpace(errorData))
        {
            return;
        }
        string trimmedError = errorData.TrimStart();
        if (trimmedError.StartsWith(
                "at ",
                StringComparison.Ordinal)
            || trimmedError.StartsWith(
                "--- End of ",
                StringComparison.Ordinal))
        {
            return;
        }
        string failureStatus;
        if (errorData.Contains(
                "no devices",
                StringComparison.OrdinalIgnoreCase))
        {
            failureStatus =
                "找不到 Android USB 裝置，串流已停止";
        }
        else if (errorData.Contains(
                 "unauthorized",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus =
                "請在 Android 裝置允許 USB 偵錯，串流已停止";
        }
        else if (errorData.Contains(
                 "pairing",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = "Android 配對失效，串流已停止";
        }
        else
        {
            failureStatus = $"串流錯誤：{errorData}";
        }
        state.FailureStatus = failureStatus;

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamStateText.Text = failureStatus;
                }
            }));
    }

    private void StreamProcess_Exited(
        StreamProcessState state,
        EventArgs eventArgs)
    {
        _ = eventArgs;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!_streamProcesses.TryGetValue(
                        state.DisplayDeviceName,
                        out StreamProcessState? current)
                    || !ReferenceEquals(current, state))
                {
                    return;
                }
                _streamProcesses.Remove(state.DisplayDeviceName);
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamButton.Content = "開始串流";
                    StreamStateText.Text =
                        state.FailureStatus ?? "串流已停止";
                }
                state.Process.Dispose();
                RenderDisplayTopology();
                UpdateActionStates();
            }));
    }

    private async void RemoveDisplayButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy || _settingsDisplayDeviceName == null)
        {
            return;
        }
        if (_displayController == null
            || !_ownedMonitorIndices.TryGetValue(
                _settingsDisplayDeviceName,
                out int monitorIndex))
        {
            MessageBox.Show(
                this,
                "這個顯示器不是由目前的 ScreenBridge 視窗建立，"
                    + "無法安全移除。請關閉建立它的另一個 "
                    + "ScreenBridge 程序。",
                "無法移除顯示器",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _busy = true;
        UpdateActionStates();
        try
        {
            IReadOnlyList<OwnedDisplaySnapshot>
                remainingDisplaySnapshots =
                    CaptureOwnedDisplaySnapshots(
                        _settingsDisplayDeviceName);
            CaptureDisplaySettings(_settingsDisplayDeviceName);
            await StopStreamingAsync(_settingsDisplayDeviceName);
            _displayController.RemoveMonitor(monitorIndex);
            _ownedMonitorIndices.Remove(_settingsDisplayDeviceName);
            _ownedMonitorDevicePaths.Remove(monitorIndex);
            _preferences.Remove(_settingsDisplayDeviceName);
            await Task.Delay(500);
            CloseSettingsPanel();
            RefreshDisplayTopology();
            await RestoreOwnedDisplaySnapshotsAsync(
                remainingDisplaySnapshots);
            RefreshDisplayTopology();
        }
        catch (Exception error)
        {
            MessageBox.Show(
                this,
                error.Message,
                "無法移除顯示器",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
        }
    }

    private async Task RefreshConnectedDevicesAsync()
    {
        if (_refreshingDevices || _closing)
        {
            return;
        }
        _refreshingDevices = true;
        try
        {
            string adb = ToolLocator.FindAdb();
            var adbClient = new AdbClient(adb);
            bool allowDaemonRestart = !_streamProcesses.Values.Any(
                state => state.IsRunning);
            IReadOnlyList<AdbDeviceDescriptor> detected =
                await adbClient.ListDevicesAsync(
                    TimeSpan.FromSeconds(25),
                    allowDaemonRestart,
                    CancellationToken.None);

            AdbDeviceDescriptor[] offline = detected
                .Where(device => device.State.Equals(
                    "offline",
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (offline.Length > 0)
            {
                Task[] recoveryTasks = offline
                    .Select(async device =>
                    {
                        try
                        {
                            var deviceClient = new AdbClient(
                                adb,
                                device.Serial);
                            await deviceClient.WaitForDeviceAsync(
                                TimeSpan.FromSeconds(4),
                                allowDaemonRestart: false,
                                CancellationToken.None);
                        }
                        catch (IOException)
                        {
                        }
                        catch (TimeoutException)
                        {
                        }
                    })
                    .ToArray();
                await Task.WhenAll(recoveryTasks);
                detected = await adbClient.ListDevicesAsync(
                    TimeSpan.FromSeconds(5),
                    allowDaemonRestart: false,
                    CancellationToken.None);
            }

            AdbDeviceInfo[] devices = detected
                .Where(device => device.State.Equals(
                    "device",
                    StringComparison.OrdinalIgnoreCase))
                .Where(device =>
                    !device.Serial.StartsWith(
                        "emulator-",
                        StringComparison.OrdinalIgnoreCase)
                    && !device.Serial.Contains(
                        "_adb-tls-connect",
                        StringComparison.OrdinalIgnoreCase))
                .Select(device => new AdbDeviceInfo(
                    device.Serial,
                    device.Model))
                .ToArray();
            devices = await PopulateDisplayMetricsAsync(
                adb,
                devices);
            bool changed = !_adbDevices.SequenceEqual(devices);
            _adbDevices = devices;

            bool unauthorized = detected.Any(device =>
                device.State.Equals(
                    "unauthorized",
                    StringComparison.OrdinalIgnoreCase));
            bool reconnecting = detected.Any(device =>
                device.State.Equals(
                    "offline",
                    StringComparison.OrdinalIgnoreCase));
            UsbStatusText.Text = devices.Length switch
            {
                0 when unauthorized =>
                    "請在 Android 上允許 USB 偵錯",
                0 when reconnecting =>
                    "正在重新連接 Android USB…",
                0 => "等待 Android USB",
                1 => devices[0].DisplayName,
                _ => $"{devices.Length} 個 Android 裝置",
            };
            UsbStatusDot.Fill =
                devices.Length > 0 ? ConnectedBrush : WaitingBrush;

            var assignedDevices = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (string key in _preferences.Keys.ToArray())
            {
                DisplayPreference preference = _preferences[key];
                if (!string.IsNullOrWhiteSpace(
                        preference.DeviceSerial))
                {
                    if (assignedDevices.Add(
                            preference.DeviceSerial))
                    {
                        _preferences[key] =
                            ClampPreferenceRefreshRate(preference);
                        continue;
                    }
                    preference = preference with
                    {
                        DeviceSerial = string.Empty,
                    };
                    _preferences[key] = preference;
                }

                if (devices.FirstOrDefault(device =>
                        !assignedDevices.Contains(device.Serial))
                    is AdbDeviceInfo available)
                {
                    _preferences[key] = preference with
                    {
                        DeviceSerial = available.Serial,
                    };
                    assignedDevices.Add(available.Serial);
                }
                _preferences[key] =
                    ClampPreferenceRefreshRate(_preferences[key]);
            }
            if (changed && _settingsDisplayDeviceName != null)
            {
                DisplayPreference preference =
                    _preferences[_settingsDisplayDeviceName];
                ResolutionChoice? selectedResolution =
                    ResolutionComboBox.SelectedItem
                        as ResolutionChoice;
                int selectedFps =
                    FpsComboBox.SelectedItem is int fps
                        ? fps
                        : preference.Fps;
                string preferredSerial =
                    (DeviceComboBox.SelectedItem
                        as AdbDeviceInfo)?.Serial
                    ?? preference.DeviceSerial;
                DisplayInfo? display =
                    _layout.FindDisplay(
                        _settingsDisplayDeviceName);
                _updatingSettings = true;
                try
                {
                    PopulateDeviceChoices(preferredSerial);
                    if (display != null)
                    {
                        PopulateResolutionChoices(
                            display,
                            preference,
                            selectedResolution);
                        PopulateFpsChoices(selectedFps);
                    }
                }
                finally
                {
                    _updatingSettings = false;
                }
            }
            if (changed && _draggedCard == null)
            {
                RenderDisplayTopology();
            }
            UpdateActionStates();
        }
        catch (FileNotFoundException)
        {
            UsbStatusText.Text = "ScreenBridge 安裝不完整";
            UsbStatusDot.Fill = WaitingBrush;
        }
        catch (Exception)
        {
            UsbStatusText.Text = _adbDevices.Count > 0
                ? "正在重新確認 Android USB…"
                : "正在恢復 Android USB…";
            UsbStatusDot.Fill = WaitingBrush;
        }
        finally
        {
            _refreshingDevices = false;
        }
    }

    private async Task<AdbDeviceInfo[]>
        PopulateDisplayMetricsAsync(
            string adb,
            IReadOnlyList<AdbDeviceInfo> devices)
    {
        Task<AdbDeviceInfo>[] tasks = devices
            .Select(async device =>
            {
                AdbDeviceInfo? cached = _adbDevices
                    .FirstOrDefault(existing =>
                        existing.Serial.Equals(
                            device.Serial,
                            StringComparison.OrdinalIgnoreCase)
                        && existing.HasNativeResolution
                        && existing.HasPhysicalSize
                        && existing.HasMaximumRefreshRate);
                if (cached != null)
                {
                    return device with
                    {
                        NativeWidth = cached.NativeWidth,
                        NativeHeight = cached.NativeHeight,
                        PhysicalWidthMm = cached.PhysicalWidthMm,
                        PhysicalHeightMm = cached.PhysicalHeightMm,
                        MaximumRefreshRate =
                            cached.MaximumRefreshRate,
                    };
                }
                return await ReadDisplayMetricsAsync(
                    adb,
                    device);
            })
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private static async Task<AdbDeviceInfo>
        ReadDisplayMetricsAsync(
            string adb,
            AdbDeviceInfo device)
    {
        try
        {
            var adbClient = new AdbClient(adb, device.Serial);
            AdbCommandResult result =
                await adbClient.ExecuteDeviceAsync(
                    TimeSpan.FromSeconds(6),
                    allowDaemonRestart: false,
                    CancellationToken.None,
                    "shell",
                    "wm",
                    "size");
            if (!result.Succeeded)
            {
                return device;
            }
            Match match = Regex.Match(
                result.Output,
                @"Physical size:\s*(\d+)\s*x\s*(\d+)",
                RegexOptions.IgnoreCase
                    | RegexOptions.CultureInvariant);
            if (!match.Success
                || !int.TryParse(
                    match.Groups[1].Value,
                    out int width)
                || !int.TryParse(
                    match.Groups[2].Value,
                    out int height)
                || width <= 0
                || height <= 0)
            {
                return device;
            }
            (
                int physicalWidthMm,
                int physicalHeightMm,
                int maximumRefreshRate) =
                await ReadDisplayCharacteristicsAsync(
                    adbClient,
                    width,
                    height);
            return device with
            {
                NativeWidth = width,
                NativeHeight = height,
                PhysicalWidthMm = physicalWidthMm,
                PhysicalHeightMm = physicalHeightMm,
                MaximumRefreshRate = maximumRefreshRate,
            };
        }
        catch (InvalidOperationException)
        {
            return device;
        }
        catch (IOException)
        {
            return device;
        }
        catch (SystemException)
        {
            return device;
        }
    }

    private static async Task<(
        int WidthMm,
        int HeightMm,
        int MaximumRefreshRate)>
        ReadDisplayCharacteristicsAsync(
            AdbClient adbClient,
            int widthPixels,
            int heightPixels)
    {
        AdbCommandResult result =
            await adbClient.ExecuteDeviceAsync(
                TimeSpan.FromSeconds(6),
                allowDaemonRestart: false,
                CancellationToken.None,
                "shell",
                "dumpsys",
                "display");
        if (!result.Succeeded)
        {
            return (0, 0, 0);
        }

        int maximumRefreshRate = ReadMaximumRefreshRate(
            result.Output,
            widthPixels,
            heightPixels);
        MatchCollection modes = Regex.Matches(
            result.Output,
            @"DisplayMode\{[^\r\n}]*\bwidth=(\d+),\s*"
                + @"height=(\d+),\s*xDpi=([0-9]+(?:\.[0-9]+)?),\s*"
                + @"yDpi=([0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match mode in modes)
        {
            if (int.TryParse(mode.Groups[1].Value, out int modeWidth)
                && int.TryParse(mode.Groups[2].Value, out int modeHeight)
                && modeWidth == widthPixels
                && modeHeight == heightPixels)
            {
                (int WidthMm, int HeightMm) size =
                    CalculatePhysicalSize(
                        widthPixels,
                        heightPixels,
                        mode.Groups[3].Value,
                        mode.Groups[4].Value);
                if (size.WidthMm > 0)
                {
                    return (
                        size.WidthMm,
                        size.HeightMm,
                        maximumRefreshRate);
                }
            }
        }

        Match deviceInfo = Regex.Match(
            result.Output,
            $@"DisplayDeviceInfo\{{[^\r\n]*?\b{widthPixels}\s*x\s*"
                + $@"{heightPixels}\b[^\r\n]*?,\s*"
                + @"([0-9]+(?:\.[0-9]+)?)\s*x\s*"
                + @"([0-9]+(?:\.[0-9]+)?)\s*dpi\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        (int WidthMm, int HeightMm) physicalSize =
            deviceInfo.Success
            ? CalculatePhysicalSize(
                widthPixels,
                heightPixels,
                deviceInfo.Groups[1].Value,
                deviceInfo.Groups[2].Value)
            : (0, 0);
        return (
            physicalSize.WidthMm,
            physicalSize.HeightMm,
            maximumRefreshRate);
    }

    private static int ReadMaximumRefreshRate(
        string displayInfo,
        int widthPixels,
        int heightPixels)
    {
        double maximum = 0;
        MatchCollection modes = Regex.Matches(
            displayInfo,
            @"\bwidth=(\d+),\s*height=(\d+),[^\r\n}]*?"
                + @"\b(?:fps|refreshRate|peakRefreshRate)="
                + @"([0-9]+(?:\.[0-9]+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (Match mode in modes)
        {
            if (!int.TryParse(mode.Groups[1].Value, out int width)
                || !int.TryParse(
                    mode.Groups[2].Value,
                    out int height)
                || !(width == widthPixels
                        && height == heightPixels
                    || width == heightPixels
                        && height == widthPixels)
                || !double.TryParse(
                    mode.Groups[3].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double refreshRate)
                || refreshRate is < 20 or > 500)
            {
                continue;
            }
            maximum = Math.Max(maximum, refreshRate);
        }

        if (maximum == 0)
        {
            Match supportedRates = Regex.Match(
                displayInfo,
                @"\bmSupportedRefreshRates=\[([^\]]+)\]",
                RegexOptions.IgnoreCase
                    | RegexOptions.CultureInvariant);
            if (supportedRates.Success)
            {
                foreach (Match rate in Regex.Matches(
                    supportedRates.Groups[1].Value,
                    @"[0-9]+(?:\.[0-9]+)?",
                    RegexOptions.CultureInvariant))
                {
                    if (double.TryParse(
                            rate.Value,
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out double refreshRate)
                        && refreshRate is >= 20 and <= 500)
                    {
                        maximum = Math.Max(maximum, refreshRate);
                    }
                }
            }
        }

        return maximum > 0
            ? checked((int)Math.Round(
                maximum,
                MidpointRounding.AwayFromZero))
            : 0;
    }

    private static (int WidthMm, int HeightMm)
        CalculatePhysicalSize(
            int widthPixels,
            int heightPixels,
            string xDpiText,
            string yDpiText)
    {
        if (!double.TryParse(
                xDpiText,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double xDpi)
            || !double.TryParse(
                yDpiText,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double yDpi)
            || xDpi is < 40 or > 2000
            || yDpi is < 40 or > 2000)
        {
            return (0, 0);
        }

        int widthMm = checked((int)Math.Round(
            widthPixels * 25.4 / xDpi,
            MidpointRounding.AwayFromZero));
        int heightMm = checked((int)Math.Round(
            heightPixels * 25.4 / yDpi,
            MidpointRounding.AwayFromZero));
        if (widthMm is < 10 or > 2000
            || heightMm is < 10 or > 2000)
        {
            return (0, 0);
        }
        return (widthMm, heightMm);
    }

    private static (int WidthMm, int HeightMm) OrientPhysicalSize(
        int widthMm,
        int heightMm,
        int width,
        int height)
    {
        if (widthMm <= 0 || heightMm <= 0)
        {
            return (0, 0);
        }
        int longerMm = Math.Max(widthMm, heightMm);
        int shorterMm = Math.Min(widthMm, heightMm);
        return width >= height
            ? (longerMm, shorterMm)
            : (shorterMm, longerMm);
    }

    private IReadOnlyList<OwnedDisplaySnapshot>
        CaptureOwnedDisplaySnapshots(
            string? excludedDeviceName = null)
    {
        CaptureOwnedDisplaySettings();
        var snapshots = new List<OwnedDisplaySnapshot>();
        foreach (KeyValuePair<string, int> owned in
                 _ownedMonitorIndices)
        {
            if (owned.Key.Equals(
                    excludedDeviceName,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            SavedDisplaySettings? settings =
                _displaySettingsStore.Find(owned.Value);
            if (settings != null)
            {
                snapshots.Add(
                    new OwnedDisplaySnapshot(
                        owned.Value,
                        _ownedMonitorDevicePaths.GetValueOrDefault(
                            owned.Value,
                            string.Empty),
                        settings));
            }
        }
        return snapshots;
    }

    private async Task RestoreOwnedDisplaySnapshotsAsync(
        IReadOnlyList<OwnedDisplaySnapshot> snapshots)
    {
        foreach (OwnedDisplaySnapshot snapshot in snapshots)
        {
            IReadOnlyList<DisplayInfo> displays =
                _layout.GetActiveDisplays();
            RebindOwnedDisplays(displays);
            if (string.IsNullOrWhiteSpace(
                    snapshot.MonitorDevicePath))
            {
                throw new InvalidOperationException(
                    $"虛擬螢幕插槽 {snapshot.MonitorIndex} "
                    + "缺少穩定的顯示器識別。");
            }
            DisplayInfo? current = displays.FirstOrDefault(display =>
                display.MonitorDevicePath.Equals(
                    snapshot.MonitorDevicePath,
                    StringComparison.OrdinalIgnoreCase));
            if (current == null)
            {
                throw new InvalidOperationException(
                    $"虛擬螢幕插槽 {snapshot.MonitorIndex} "
                    + "在顯示拓撲更新後消失。");
            }
            if (!_ownedMonitorIndices.TryGetValue(
                    current.DeviceName,
                    out int monitorIndex)
                || monitorIndex != snapshot.MonitorIndex)
            {
                throw new InvalidOperationException(
                    $"無法識別虛擬螢幕插槽 {snapshot.MonitorIndex}。");
            }
            await RestoreSavedDisplaySettingsAsync(
                current.DeviceName,
                snapshot.Settings);
            RebindOwnedDisplays(_layout.GetActiveDisplays());
        }
    }

    private async Task<DisplayInfo> RestoreSavedDisplaySettingsAsync(
        string deviceName,
        SavedDisplaySettings saved)
    {
        DisplayInfo current = _layout.FindDisplay(deviceName)
            ?? throw new InvalidOperationException(
                "The ScreenBridge display disappeared while restoring it.");
        string monitorDevicePath = current.MonitorDevicePath;
        DisplayPreference preference =
            _preferences.TryGetValue(
                deviceName,
                out DisplayPreference? existing)
                ? existing with
                {
                    Width = saved.Width,
                    Height = saved.Height,
                    Fps = saved.RefreshRate,
                    BitrateMbps = saved.BitrateMbps,
                    IsNative = saved.IsNative,
                }
                : CreatePreference(saved, null);
        preference = RestoreDeviceRefreshRate(preference);
        _preferences[deviceName] = preference;
        int targetRefreshRate = preference.Fps;

        bool modeAvailable = _layout.GetSupportedModes(deviceName)
            .Any(mode =>
                mode.Width == saved.Width
                && mode.Height == saved.Height
                && mode.RefreshRate == targetRefreshRate);
        if (!modeAvailable)
        {
            await EnsureDisplayModeAvailableAsync(
                deviceName,
                preference);
            current = _layout.FindDisplayByMonitorDevicePath(
                    monitorDevicePath)
                ?? throw new InvalidOperationException(
                    "The ScreenBridge display disappeared after restoring "
                    + "its native mode.");
        }

        if (current.X != saved.X
            || current.Y != saved.Y
            || current.Width != saved.Width
            || current.Height != saved.Height
            || current.RefreshRate != targetRefreshRate
            || current.Orientation != saved.Orientation
            || current.FixedOutput != saved.FixedOutput)
        {
            current = _layout.RestoreDisplayState(
                current.DeviceName,
                saved.Width,
                saved.Height,
                targetRefreshRate,
                saved.X,
                saved.Y,
                saved.Orientation,
                saved.FixedOutput);
            await Task.Delay(400);
        }

        return _layout.FindDisplayByMonitorDevicePath(
                monitorDevicePath)
            ?? throw new InvalidOperationException(
                "Windows did not keep the restored display active.");
    }

    private static DisplayPreference CreatePreference(
        SavedDisplaySettings saved,
        string? assignedSerial)
    {
        return new DisplayPreference(
            saved.Width,
            saved.Height,
            saved.RefreshRate,
            saved.BitrateMbps,
            assignedSerial ?? saved.DeviceSerial,
            saved.IsNative);
    }

    private void CaptureOwnedDisplaySettings()
    {
        IReadOnlyList<DisplayInfo> displays;
        try
        {
            displays = _layout.GetActiveDisplays();
        }
        catch (SystemException)
        {
            return;
        }
        RebindOwnedDisplays(displays);

        foreach (KeyValuePair<string, int> owned in
                 _ownedMonitorIndices.ToArray())
        {
            DisplayInfo? display = displays.FirstOrDefault(candidate =>
                candidate.DeviceName.Equals(
                    owned.Key,
                    StringComparison.OrdinalIgnoreCase));
            if (display != null)
            {
                CaptureDisplaySettings(display, owned.Value);
            }
        }
    }

    private void CaptureDisplaySettings(string deviceName)
    {
        if (!_ownedMonitorIndices.TryGetValue(
                deviceName,
                out int monitorIndex))
        {
            return;
        }
        DisplayInfo? display = _layout.FindDisplay(deviceName);
        if (display != null)
        {
            CaptureDisplaySettings(display, monitorIndex);
        }
    }

    private void CaptureDisplaySettings(
        DisplayInfo display,
        int monitorIndex)
    {
        if (!string.IsNullOrWhiteSpace(display.MonitorDevicePath))
        {
            _ownedMonitorDevicePaths[monitorIndex] =
                display.MonitorDevicePath;
        }
        DisplayPreference preference = EnsurePreference(display);
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(candidate =>
            candidate.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        bool dimensionsMatchPreference =
            preference.Width == display.Width
            && preference.Height == display.Height;
        bool dimensionsMatchDevice =
            device?.HasNativeResolution == true
            && (device.NativeWidth == display.Width
                    && device.NativeHeight == display.Height
                || device.NativeWidth == display.Height
                    && device.NativeHeight == display.Width);
        preference = preference with
        {
            Width = display.Width,
            Height = display.Height,
            Fps = display.RefreshRate,
            IsNative =
                dimensionsMatchPreference && preference.IsNative
                || dimensionsMatchDevice,
        };
        _preferences[display.DeviceName] = preference;

        SavedDisplaySettings? previous =
            _displaySettingsStore.Find(monitorIndex);
        int nativeWidth = device?.HasNativeResolution == true
            ? device.NativeWidth
            : previous?.NativeWidth ?? 0;
        int nativeHeight = device?.HasNativeResolution == true
            ? device.NativeHeight
            : previous?.NativeHeight ?? 0;
        if (preference.IsNative
            && (nativeWidth == 0 || nativeHeight == 0))
        {
            nativeWidth = display.Width;
            nativeHeight = display.Height;
        }
        int physicalWidthMm = device?.HasPhysicalSize == true
            ? device.PhysicalWidthMm
            : previous?.PhysicalWidthMm ?? 0;
        int physicalHeightMm = device?.HasPhysicalSize == true
            ? device.PhysicalHeightMm
            : previous?.PhysicalHeightMm ?? 0;
        (physicalWidthMm, physicalHeightMm) = OrientPhysicalSize(
            physicalWidthMm,
            physicalHeightMm,
            nativeWidth,
            nativeHeight);

        try
        {
            _displaySettingsStore.Remember(
                new SavedDisplaySettings(
                    monitorIndex,
                    display.X,
                    display.Y,
                    display.Width,
                    display.Height,
                    display.RefreshRate,
                    display.Orientation,
                    display.FixedOutput,
                    display.IsPrimary,
                    preference.BitrateMbps,
                    preference.DeviceSerial,
                    preference.IsNative,
                    nativeWidth,
                    nativeHeight,
                    physicalWidthMm,
                    physicalHeightMm));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    private DisplayPreference EnsurePreference(DisplayInfo display)
    {
        if (_preferences.TryGetValue(
                display.DeviceName,
                out DisplayPreference? existing))
        {
            return existing;
        }
        if (_ownedMonitorIndices.TryGetValue(
                display.DeviceName,
                out int monitorIndex)
            && _displaySettingsStore.Find(monitorIndex)
                is SavedDisplaySettings saved)
        {
            DisplayPreference restored =
                RestoreDeviceRefreshRate(
                    CreatePreference(
                        saved,
                        FindOtherDisplayAssignedToDevice(
                            display.DeviceName,
                            saved.DeviceSerial) == null
                                ? saved.DeviceSerial
                                : string.Empty));
            _preferences[display.DeviceName] = restored;
            return restored;
        }
        var assignedDevices = new HashSet<string>(
            _preferences.Values
                .Where(preference =>
                    !string.IsNullOrWhiteSpace(
                        preference.DeviceSerial))
                .Select(preference => preference.DeviceSerial),
            StringComparer.OrdinalIgnoreCase);
        string serial = _adbDevices.FirstOrDefault(device =>
                !assignedDevices.Contains(device.Serial))?.Serial
            ?? string.Empty;
        DisplayPreference preference =
            RestoreDeviceRefreshRate(
                new DisplayPreference(
                    display.Width,
                    display.Height,
                    display.RefreshRate,
                    120,
                    serial));
        _preferences[display.DeviceName] = preference;
        return preference;
    }

    private StreamProcessState? GetActiveStream(
        string displayDeviceName)
    {
        return _streamProcesses.TryGetValue(
                displayDeviceName,
                out StreamProcessState? state)
            && state.IsRunning
                ? state
                : null;
    }

    private bool HasActiveStream(string displayDeviceName)
    {
        return GetActiveStream(displayDeviceName) != null;
    }

    private string? FindOtherDisplayAssignedToDevice(
        string displayDeviceName,
        string deviceSerial)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
        {
            return null;
        }
        foreach (KeyValuePair<string, DisplayPreference> entry in
                 _preferences)
        {
            if (!entry.Key.Equals(
                    displayDeviceName,
                    StringComparison.OrdinalIgnoreCase)
                && entry.Value.DeviceSerial.Equals(
                    deviceSerial,
                    StringComparison.OrdinalIgnoreCase))
            {
                return entry.Key;
            }
        }
        return null;
    }

    private void EnsureDeviceAssignmentAvailable(
        string displayDeviceName,
        string deviceSerial)
    {
        string? assignedDisplay =
            FindOtherDisplayAssignedToDevice(
                displayDeviceName,
                deviceSerial);
        if (assignedDisplay != null)
        {
            throw new InvalidOperationException(
                $"選取的 Android 裝置已指定給 {assignedDisplay}。"
                + "每個虛擬螢幕必須使用不同的 Android 裝置。");
        }
    }

    private int AllocateAdbPort()
    {
        const int firstStreamPort = 27183;
        var usedPorts = new HashSet<int>(
            _streamProcesses.Values
                .Where(state => state.IsRunning)
                .Select(state => state.AdbPort));
        for (int offset = 0;
             offset < VirtualDisplayController.MaximumMonitors;
             offset++)
        {
            int candidate = firstStreamPort + offset;
            if (!usedPorts.Contains(candidate))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException(
            "所有 ScreenBridge USB 串流埠都在使用中。");
    }

    private void UpdateActionStates()
    {
        int screenBridgeCount =
            _displays.Count(display => display.IsScreenBridge);
        bool reachedLimit =
            screenBridgeCount >= VirtualDisplayController.MaximumMonitors;
        AddDisplayButton.IsEnabled = !_busy && !reachedLimit;
        AddDisplayButton.ToolTip = reachedLimit
            ? $"目前最多支援 "
                + $"{VirtualDisplayController.MaximumMonitors} 個 "
                + "ScreenBridge 顯示器"
            : "新增 ScreenBridge Android 顯示器";

        bool settingsOpen =
            _settingsDisplayDeviceName != null
            && SettingsPanel.Visibility == Visibility.Visible;
        bool selectedStreamActive =
            settingsOpen
            && HasActiveStream(_settingsDisplayDeviceName!);
        ApplySettingsButton.IsEnabled = settingsOpen && !_busy;
        StreamButton.IsEnabled =
            settingsOpen
            && !_busy
            && (DeviceComboBox.SelectedItem is AdbDeviceInfo
                || selectedStreamActive);
        RemoveDisplayButton.IsEnabled =
            settingsOpen
            && !_busy
            && _ownedMonitorIndices.ContainsKey(
                _settingsDisplayDeviceName!);
        StreamButton.Content =
            selectedStreamActive
                ? "停止串流"
                : "開始串流";
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is Button)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void AddArguments(
        ProcessStartInfo startInfo,
        params string[] arguments)
    {
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    private void Window_Closing(
        object? sender,
        CancelEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _closing = true;
        CaptureOwnedDisplaySettings();
        DisposeTrayIcon();
        _deviceRefreshTimer.Stop();
        foreach (StreamProcessState state in _streamProcesses.Values)
        {
            if (state.Process is { HasExited: false })
            {
                state.Process.Kill(entireProcessTree: true);
            }
            state.Process.Dispose();
        }
        _streamProcesses.Clear();
        StopBundledAdbServer();
        _displayController?.Dispose();
        _displayController = null;
    }

    private static void StopBundledAdbServer()
    {
        try
        {
            string adbPath = ToolLocator.FindAdb();
            Process[] adbProcesses = Process.GetProcessesByName("adb");
            bool bundledServerIsRunning = false;
            try
            {
                foreach (Process process in adbProcesses)
                {
                    try
                    {
                        if (string.Equals(
                                process.MainModule?.FileName,
                                adbPath,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            bundledServerIsRunning = true;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (SystemException)
                    {
                    }
                }
            }
            finally
            {
                foreach (Process process in adbProcesses)
                {
                    process.Dispose();
                }
            }
            if (!bundledServerIsRunning)
            {
                return;
            }

            using var stopProcess = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = adbPath,
                    WorkingDirectory = Path.GetDirectoryName(adbPath)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            stopProcess.StartInfo.ArgumentList.Add("kill-server");
            if (!stopProcess.Start())
            {
                return;
            }
            if (!stopProcess.WaitForExit(3000))
            {
                stopProcess.Kill(entireProcessTree: true);
                stopProcess.WaitForExit();
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (SystemException)
        {
        }
    }

    private async Task<VirtualDisplayController>
        OpenDisplayControllerAsync(
            string displayAgent,
            CancellationToken cancellationToken)
    {
        VirtualDisplayController controller;
        try
        {
            controller = await VirtualDisplayController.OpenAsync(
                TimeSpan.FromMilliseconds(400),
                cancellationToken);
        }
        catch (COMException error)
            when (VirtualDisplayController.IsInterfaceUnavailable(
                error.HResult))
        {
            await DisplayAdapterBootstrap.EnsureAsync(
                displayAgent,
                cancellationToken);
            controller = await VirtualDisplayController.OpenAsync(
                TimeSpan.FromSeconds(15),
                cancellationToken);
        }
        if (controller.DriverVersion.Major < 10)
        {
            Version version = controller.DriverVersion;
            controller.Dispose();
            throw new InvalidOperationException(
                $"目前安裝的 ScreenBridge 驅動為 {version}，"
                + "需要 10.0 以上、支援同槽位裝置切換的驅動。"
                + "請重新執行 scripts\\install-driver.ps1。");
        }
        return controller;
    }

    private sealed record DisplayPreference(
        int Width,
        int Height,
        int Fps,
        int BitrateMbps,
        string DeviceSerial,
        bool IsNative = false);

    private sealed record OwnedDisplaySnapshot(
        int MonitorIndex,
        string MonitorDevicePath,
        SavedDisplaySettings Settings);

    private sealed record MonitorReplacementProfile(
        int NativeWidth,
        int NativeHeight,
        int PhysicalWidthMm,
        int PhysicalHeightMm);

    private sealed class StreamProcessState
    {
        internal StreamProcessState(
            string displayDeviceName,
            string deviceDisplayName,
            string deviceSerial,
            int adbPort,
            Process process)
        {
            DisplayDeviceName = displayDeviceName;
            DeviceDisplayName = deviceDisplayName;
            DeviceSerial = deviceSerial;
            AdbPort = adbPort;
            Process = process;
        }

        internal string DisplayDeviceName { get; private set; }
        internal string DeviceDisplayName { get; }
        internal string DeviceSerial { get; }
        internal int AdbPort { get; }
        internal Process Process { get; }
        internal string? FailureStatus { get; set; }

        internal void RebindDisplayDeviceName(string displayDeviceName)
        {
            DisplayDeviceName = displayDeviceName;
        }

        internal bool IsRunning
        {
            get
            {
                try
                {
                    return !Process.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }
    }

    private sealed record ResolutionChoice(
        int Width,
        int Height,
        bool IsNative)
    {
        public override string ToString()
        {
            return $"{Width} × {Height}";
        }
    }

    private sealed record AdbDeviceInfo(
        string Serial,
        string Model,
        int NativeWidth = 0,
        int NativeHeight = 0,
        int PhysicalWidthMm = 0,
        int PhysicalHeightMm = 0,
        int MaximumRefreshRate = 0)
    {
        internal string DisplayName => $"{Model} · USB";
        internal bool HasNativeResolution =>
            NativeWidth > 0 && NativeHeight > 0;
        internal bool HasPhysicalSize =>
            PhysicalWidthMm > 0 && PhysicalHeightMm > 0;
        internal bool HasMaximumRefreshRate =>
            MaximumRefreshRate > 0;

        public override string ToString()
        {
            return $"{Model} · {Serial}";
        }
    }
}

internal static class ToolLocator
{
    internal static string ApplicationRoot => AppContext.BaseDirectory;

    internal static string FindHost()
    {
        return RequiredFile("ScreenBridge.Host.exe");
    }

    internal static string FindCapture()
    {
        return RequiredFile("ScreenBridge.Capture.exe");
    }

    internal static string FindDisplayAgent()
    {
        return RequiredFile("ScreenBridge.DisplayAgent.exe");
    }

    internal static string FindAdb()
    {
        return RequiredFile(Path.Combine("tools", "adb", "adb.exe"));
    }

    internal static string FindAndroidApk()
    {
        string packaged = Path.GetFullPath(
            Path.Combine(
                ApplicationRoot,
                "..",
                "android",
                "ScreenBridge-Android.apk"));
        if (File.Exists(packaged))
        {
            return packaged;
        }
        throw new FileNotFoundException(
            "ScreenBridge 安裝不完整，缺少 Android APK："
                + "android\\ScreenBridge-Android.apk",
            packaged);
    }

    private static string RequiredFile(string relativePath)
    {
        string path = Path.Combine(ApplicationRoot, relativePath);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"ScreenBridge 安裝不完整，缺少：{relativePath}",
                path);
        }
        return path;
    }
}
