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
    private static readonly SolidColorBrush StatusIdleBrush =
        new(Color.FromRgb(0x5A, 0x66, 0x6C));
    private static readonly SolidColorBrush StatusErrorBrush =
        new(Color.FromRgb(0xEF, 0x8C, 0x96));
    private static readonly SolidColorBrush WaitingBrush =
        new(Color.FromRgb(255, 184, 107));
    private static readonly SolidColorBrush PhysicalDisplayBrush =
        new(Color.FromRgb(0x1A, 0x1E, 0x21));
    private static readonly SolidColorBrush ScreenBridgeDisplayBrush =
        new(Color.FromRgb(0x18, 0x2A, 0x2F));
    private static readonly SolidColorBrush SelectedDisplayBrush =
        new(Color.FromRgb(0x20, 0x35, 0x3B));
    private static readonly SolidColorBrush PhysicalBorderBrush =
        new(Color.FromRgb(0x34, 0x3B, 0x40));
    private static readonly SolidColorBrush ScreenBridgeBorderBrush =
        new(Color.FromRgb(0x35, 0x5A, 0x62));
    private static readonly SolidColorBrush AccentBorderBrush =
        new(Color.FromRgb(0x23, 0xA0, 0xB5));
    private static readonly int[] SupportedRefreshRates =
    {
        50,
        60,
        90,
        120,
        144,
        165,
    };
    private static readonly CodecChoice[] CodecChoices =
    {
        new("h264", "H.264"),
        new("hevc", "HEVC"),
    };
    private const int DefaultDeviceMaximumRefreshRate = 60;
    private const string TouchpadSessionKey = "screenbridge:touchpad";

    private readonly DisplayLayoutService _layout = new();
    private readonly PairingStore _pairingStore = new();
    private readonly DisplaySettingsStore _displaySettingsStore = new();
    private readonly TouchpadSettingsStore _touchpadSettingsStore = new();
    private readonly ApplicationSettingsStore _applicationSettingsStore =
        new();
    private readonly HostProcessJob _hostProcessJob = new();
    private ApplicationPreferences _applicationPreferences;
    private TouchpadPreference _touchpadPreference;
    private readonly Dictionary<string, DisplayPreference> _preferences =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _ownedMonitorIndices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> _ownedMonitorDevicePaths = [];
    private readonly Dictionary<string, StreamProcessState> _streamProcesses =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NetworkDeviceSnapshot>
        _networkDeviceCache =
            new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _deviceRefreshTimer = new()
    {
        Interval = TimeSpan.FromSeconds(2),
    };
    private readonly DispatcherTimer _networkStatusRefreshTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1),
    };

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
    private bool _refreshingNetworkStatus;
    private bool _updatingSettings;
    private SettingsPanelMode _settingsMode = SettingsPanelMode.None;
    private bool _resolutionPortrait;
    private DeviceTransport _deviceTransport = DeviceTransport.Usb;
    private DeviceStatusKind _deviceStatus = DeviceStatusKind.Detecting;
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
        StopOrphanedHostProcesses();
        _applicationPreferences = _applicationSettingsStore.Load();
        _touchpadPreference = _touchpadSettingsStore.Load();
        InitializeComponent();
        AppVersionText.Text = GetApplicationVersionLabel();
        UpdateTouchpadCard();
        InitializeTrayIcon();
        _deviceRefreshTimer.Tick += DeviceRefreshTimer_Tick;
        _networkStatusRefreshTimer.Tick +=
            NetworkStatusRefreshTimer_Tick;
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

        var openItem = new FormsToolStripMenuItem(
            LocalizationManager.Text(
                "開啟 ScreenBridge",
                "Open ScreenBridge"));
        openItem.Click += (_, _) =>
            Dispatcher.BeginInvoke(new Action(RestoreFromTray));
        var exitItem = new FormsToolStripMenuItem(
            LocalizationManager.Text(
                "結束 ScreenBridge",
                "Exit ScreenBridge"));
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        IntPtr handle =
            new System.Windows.Interop.WindowInteropHelper(this).Handle;
        const int useImmersiveDarkMode = 20;
        const int systemBackdropType = 38;
        const int acrylicBackdrop = 3;
        int darkMode = 1;
        _ = DwmSetWindowAttribute(
            handle,
            useImmersiveDarkMode,
            ref darkMode,
            sizeof(int));
        int backdrop = acrylicBackdrop;
        if (DwmSetWindowAttribute(
                handle,
                systemBackdropType,
                ref backdrop,
                sizeof(int)) == 0)
        {
            Background = Brushes.Transparent;
        }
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
        if (_applicationPreferences.RunInBackground)
        {
            HideToTray();
        }
        else
        {
            Close();
        }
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
        _trayIcon.BalloonTipTitle = LocalizationManager.Text(
            "ScreenBridge 仍在背景執行",
            "ScreenBridge is still running");
        _trayIcon.BalloonTipText = LocalizationManager.Text(
            "雙擊右下角圖示可重新開啟；右鍵可完全結束。",
            "Double-click the tray icon to reopen ScreenBridge, or right-click to exit.");
        _trayIcon.ShowBalloonTip(3000);
    }

    private void RestoreFromTray()
    {
        ActivateFromExternalLaunch();
    }

    internal void ActivateFromExternalLaunch()
    {
        if (_closing)
        {
            return;
        }

        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Window target = OwnedWindows
            .Cast<Window>()
            .FirstOrDefault(window => window.IsVisible)
            ?? this;
        _ = target.Activate();
        target.Topmost = true;
        target.Topmost = false;
        _ = target.Focus();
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
            if (_applicationPreferences.AutoDetectDevices)
            {
                _networkStatusRefreshTimer.Start();
            }
            await RefreshConnectedDevicesAsync();
            if (_applicationPreferences.AutoDetectDevices)
            {
                _deviceRefreshTimer.Start();
            }
        }
        catch (Exception)
        {
            _deviceStatus = DeviceStatusKind.MissingTools;
            UpdateDeviceStatus();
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

    private async void NetworkStatusRefreshTimer_Tick(
        object? sender,
        EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        await RefreshNetworkDeviceStatusAsync();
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

    private async void SettingsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        var dialog = new SettingsDialog(
            _applicationPreferences,
            GetApplicationVersionLabel())
        {
            Owner = this,
        };
        // The dialog switches language live and stays open, so refresh the
        // main window as it happens instead of waiting for Save.
        dialog.LanguageChanged += ApplyLanguageToMainWindow;
        bool saved;
        try
        {
            saved = ModalBlur.ShowDialog(dialog, RootLayout) == true;
        }
        finally
        {
            dialog.LanguageChanged -= ApplyLanguageToMainWindow;
        }
        if (!saved)
        {
            return;
        }

        _applicationPreferences = dialog.Preferences;
        _applicationSettingsStore.Save(_applicationPreferences);
        await RefreshConnectedDevicesAsync();
        if (_applicationPreferences.AutoDetectDevices)
        {
            _deviceRefreshTimer.Start();
            _networkStatusRefreshTimer.Start();
        }
        else
        {
            _deviceRefreshTimer.Stop();
            _networkStatusRefreshTimer.Stop();
        }
    }

    private void ApplyLanguageToMainWindow(string language)
    {
        _ = language;
        DisposeTrayIcon();
        InitializeTrayIcon();
        UpdateDeviceStatus();
        RefreshDisplayTopology();
        UpdateTouchpadCard();
        if (_settingsDisplayDeviceName != null)
        {
            PopulateSettingsPanel();
        }
        else if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            PopulateTouchpadSettingsPanel();
        }
        UpdateActionStates();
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
                     display => IsOwnedDisplay(display, out _)))
        {
            EnsurePreference(display);
        }

        string? selected = _settingsDisplayDeviceName;
        if (selected != null)
        {
            DisplayInfo? selectedDisplay = _displays.FirstOrDefault(
                display => display.DeviceName.Equals(
                    selected,
                    StringComparison.OrdinalIgnoreCase));
            if (selectedDisplay == null
                || !IsOwnedDisplay(selectedDisplay, out _))
            {
                CloseSettingsPanel();
            }
        }

        RenderDisplayTopology();
        UpdateActionStates();
        if (_settingsDisplayDeviceName != null)
        {
            PopulateSettingsPanel();
        }
    }

    private DisplayInfo? FindOwnedDisplay(
        IReadOnlyList<DisplayInfo> displays,
        int monitorIndex)
    {
        if (!_ownedMonitorDevicePaths.TryGetValue(
                monitorIndex,
                out string? monitorDevicePath)
            || string.IsNullOrWhiteSpace(monitorDevicePath))
        {
            return null;
        }
        return displays.FirstOrDefault(display =>
            display.IsScreenBridge
            && display.MonitorDevicePath.Equals(
                monitorDevicePath,
                StringComparison.OrdinalIgnoreCase));
    }

    private bool IsOwnedDisplay(
        DisplayInfo display,
        out int monitorIndex)
    {
        if (!display.IsScreenBridge
            || !_ownedMonitorIndices.TryGetValue(
                display.DeviceName,
                out monitorIndex)
            || !_ownedMonitorDevicePaths.TryGetValue(
                monitorIndex,
                out string? monitorDevicePath)
            || string.IsNullOrWhiteSpace(monitorDevicePath))
        {
            monitorIndex = -1;
            return false;
        }
        return display.MonitorDevicePath.Equals(
            monitorDevicePath,
            StringComparison.OrdinalIgnoreCase);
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
                Text = LocalizationManager.Text(
                    "Windows 目前沒有啟用的顯示器",
                    "Windows has no active displays"),
                Foreground = (Brush)FindResource("MutedTextBrush"),
                FontSize = 14,
            };
            Canvas.SetLeft(empty, 28);
            Canvas.SetTop(empty, 28);
            DisplayCanvas.Children.Add(empty);
            TopologyStatusText.Text = LocalizationManager.Text(
                "找不到有效的 Windows 顯示配置",
                "No valid Windows display layout was found");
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
                Text = LocalizationManager.Text(
                    "按 ＋ 新增螢幕",
                    "Select + to add a display"),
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
        bool isOwnedScreenBridge =
            IsOwnedDisplay(display, out _);
        bool selected = isOwnedScreenBridge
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
            Cursor = isOwnedScreenBridge
                ? Cursors.Hand
                : Cursors.Arrow,
            Tag = display,
            ToolTip =
                $"{display.FriendlyName}\n"
                + $"{display.Width} × {display.Height} @ "
                + $"{display.RefreshRate} Hz\n"
                + LocalizationManager.Text(
                    $"位置：{display.X}, {display.Y}",
                    $"Position: {display.X}, {display.Y}"),
        };
        if (isOwnedScreenBridge)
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
                    Text = LocalizationManager.Text(
                        "主要",
                        "Primary"),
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

        StreamProcessState? activeStream = display.IsScreenBridge
            ? GetActiveStream(display.DeviceName)
            : null;
        string displayName;
        if (display.IsScreenBridge)
        {
            displayName =
                activeStream?.DeviceDisplayName
                ?? LocalizationManager.Text(
                    "尚未串流",
                    "Not streaming");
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
        if (activeStream != null)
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
        int? knownMonitorIndex =
            _ownedMonitorIndices.TryGetValue(
                display.DeviceName,
                out int monitorIndex)
                ? monitorIndex
                : null;
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? current = knownMonitorIndex is int ownedIndex
            ? FindOwnedDisplay(displays, ownedIndex)
            : null;
        if (current == null)
        {
            RefreshDisplayTopology();
            return;
        }
        display = current;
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
            TopologyStatusText.Text = LocalizationManager.Text(
                "正在安全套用顯示器位置…",
                "Applying the display position…");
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
            SetStreamStatus(
                StreamStatusKind.Error,
                LocalizationManager.Text("配對已取消", "Pairing cancelled"));
        }
        catch (AndroidUpdatePendingException)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android App 更新",
                    "Waiting for the Android app update"));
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
        bool canAddDisplay =
            existingCount < VirtualDisplayController.MaximumMonitors;
        bool canAddTouchpad = !_touchpadPreference.Added;
        if (!canAddDisplay && !canAddTouchpad)
        {
            return;
        }

        var modeDialog = new AddModeDialog(
            canAddDisplay,
            canAddTouchpad)
        {
            Owner = this,
        };
        if (ModalBlur.ShowDialog(modeDialog, RootLayout) != true)
        {
            return;
        }
        if (modeDialog.SelectedMode == AccessoryMode.Touchpad)
        {
            _touchpadPreference = _touchpadPreference with
            {
                Added = true,
            };
            _touchpadSettingsStore.Save(_touchpadPreference);
            UpdateTouchpadCard();
            UpdateActionStates();
            OpenTouchpadSettingsPanel();
            return;
        }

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
        TopologyStatusText.Text = LocalizationManager.Text(
            "正在建立 ScreenBridge 顯示器…",
            "Creating a ScreenBridge display…");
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
            var assignedDeviceKeys = new HashSet<string>(
                _preferences.Values
                    .Where(preference =>
                        !string.IsNullOrWhiteSpace(
                            preference.DeviceSerial))
                    .Select(preference =>
                        GetDeviceAssignmentKey(
                            preference.DeviceSerial)),
                StringComparer.OrdinalIgnoreCase);
            assignedDeviceKeys.UnionWith(
                _streamProcesses.Values
                    .Where(state => state.IsRunning)
                    .Select(state => state.DeviceAssignmentKey));
            assignedDeviceKeys.UnionWith(
                _adbDevices
                    .Where(device => device.IsStreaming)
                    .Select(GetDeviceAssignmentKey));
            AdbDeviceInfo? savedDevice = saved == null
                ? null
                : _adbDevices.FirstOrDefault(device =>
                    device.Serial.Equals(
                        saved.DeviceSerial,
                        StringComparison.OrdinalIgnoreCase));
            bool restoreSavedDevice =
                savedDevice != null
                && !assignedDeviceKeys.Contains(
                    GetDeviceAssignmentKey(savedDevice));
            AdbDeviceInfo? assignedDevice = restoreSavedDevice
                ? savedDevice
                : _adbDevices.FirstOrDefault(device =>
                    !assignedDeviceKeys.Contains(
                        GetDeviceAssignmentKey(device)));
            string assignedSerial =
                assignedDevice?.Serial ?? string.Empty;
            SavedDisplaySettings? effectiveSaved = saved == null
                ? null
                : AdaptSavedSettingsToDevice(
                    saved,
                    assignedDevice);
            int nativeWidth = effectiveSaved?.IsNative == true
                ? effectiveSaved.Width
                : assignedDevice?.HasNativeResolution == true
                ? Math.Max(
                    assignedDevice.NativeWidth,
                    assignedDevice.NativeHeight)
                : effectiveSaved?.NativeWidth > 0
                    ? Math.Max(
                        effectiveSaved.NativeWidth,
                        effectiveSaved.NativeHeight)
                : 0;
            int nativeHeight = effectiveSaved?.IsNative == true
                ? effectiveSaved.Height
                : assignedDevice?.HasNativeResolution == true
                ? Math.Min(
                    assignedDevice.NativeWidth,
                    assignedDevice.NativeHeight)
                : effectiveSaved?.NativeHeight > 0
                    ? Math.Min(
                        effectiveSaved.NativeWidth,
                        effectiveSaved.NativeHeight)
                : 0;
            int physicalWidthMm =
                assignedDevice?.HasPhysicalSize == true
                    ? assignedDevice.PhysicalWidthMm
                    : effectiveSaved?.PhysicalWidthMm ?? 0;
            int physicalHeightMm =
                assignedDevice?.HasPhysicalSize == true
                    ? assignedDevice.PhysicalHeightMm
                    : effectiveSaved?.PhysicalHeightMm ?? 0;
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
            if (effectiveSaved != null)
            {
                _preferences[info.DeviceName] =
                    RestoreDeviceRefreshRate(
                        CreatePreference(
                            effectiveSaved,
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
            if (effectiveSaved != null)
            {
                info = await RestoreSavedDisplaySettingsAsync(
                    info.DeviceName,
                    effectiveSaved);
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

    private void TouchpadCardButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy || !_touchpadPreference.Added)
        {
            return;
        }
        OpenTouchpadSettingsPanel();
    }

    private void OpenTouchpadSettingsPanel()
    {
        _settingsDisplayDeviceName = null;
        _settingsMode = SettingsPanelMode.Touchpad;
        SettingsPanelTitle.Text = LocalizationManager.Text(
            "觸控板設定",
            "Touchpad settings");
        DisplaySettingsContent.Visibility = Visibility.Collapsed;
        TouchpadSettingsContent.Visibility = Visibility.Visible;
        SettingsPanel.Visibility = Visibility.Visible;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除觸控板",
            "Remove touchpad");
        PopulateTouchpadSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
    }

    private void PopulateTouchpadSettingsPanel()
    {
        _updatingSettings = true;
        try
        {
            IReadOnlyList<TouchpadDeviceChoice> devices =
                BuildTouchpadDeviceChoices();
            TouchpadDeviceComboBox.ItemsSource = devices;
            TouchpadDeviceComboBox.SelectedValue =
                _touchpadPreference.DeviceSerial;
            if (TouchpadDeviceComboBox.SelectedItem == null
                && devices.Count > 0)
            {
                TouchpadDeviceComboBox.SelectedItem =
                    devices.FirstOrDefault(device => device.IsSelectable)
                    ?? devices[0];
            }
            PointerSpeedSlider.Value = _touchpadPreference.PointerSpeed;
            NaturalScrollCheckBox.IsChecked =
                _touchpadPreference.NaturalScrolling;
            TapToClickCheckBox.IsChecked = _touchpadPreference.TapToClick;
            TapDragCheckBox.IsChecked = _touchpadPreference.TapDrag;
            ThreeFingerDragCheckBox.IsChecked =
                _touchpadPreference.ThreeFingerDrag;
            HapticsCheckBox.IsChecked = _touchpadPreference.Haptics;
            GesturesCheckBox.IsChecked =
                _touchpadPreference.MultiFingerGestures;
            UpdatePointerSpeedText();

            StreamProcessState? active =
                GetActiveStream(TouchpadSessionKey);
            if (active == null)
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text("尚未連線", "Not connected"));
            }
            else
            {
                SetStreamStatus(
                    active.IsReady
                        ? StreamStatusKind.Live
                        : StreamStatusKind.Busy,
                    active.IsReady
                        ? LocalizationManager.Text("已就緒", "Ready")
                        : LocalizationManager.Text("連線中", "Connecting"),
                    active.DeviceDisplayName);
            }
        }
        finally
        {
            _updatingSettings = false;
        }
        UpdateActionStates();
    }

    private TouchpadPreference ReadTouchpadSettingsPanel()
    {
        return _touchpadPreference with
        {
            Added = true,
            DeviceSerial =
                (TouchpadDeviceComboBox.SelectedItem
                    as TouchpadDeviceChoice)?.Serial
                ?? string.Empty,
            PointerSpeed = PointerSpeedSlider.Value,
            NaturalScrolling = NaturalScrollCheckBox.IsChecked == true,
            TapToClick = TapToClickCheckBox.IsChecked == true,
            TapDrag = TapDragCheckBox.IsChecked == true,
            ThreeFingerDrag = ThreeFingerDragCheckBox.IsChecked == true,
            Haptics = HapticsCheckBox.IsChecked == true,
            MultiFingerGestures = GesturesCheckBox.IsChecked == true,
        };
    }

    private void PointerSpeedSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdatePointerSpeedText();
    }

    private void UpdatePointerSpeedText()
    {
        if (PointerSpeedText == null)
        {
            return;
        }
        PointerSpeedText.Text = PointerSpeedSlider.Value.ToString(
            "0.00",
            CultureInfo.InvariantCulture);
    }

    private async Task RunTouchpadActionAsync(Func<Task> action)
    {
        _busy = true;
        UpdateActionStates();
        try
        {
            await action();
        }
        catch (PairingCancelledException)
        {
            SetStreamStatus(
                StreamStatusKind.Error,
                LocalizationManager.Text("配對已取消", "Pairing cancelled"));
        }
        catch (Exception error)
        {
            SetStreamStatus(
                StreamStatusKind.Error,
                error.Message);
        }
        finally
        {
            _busy = false;
            UpdateTouchpadCard();
            if (_settingsMode == SettingsPanelMode.Touchpad)
            {
                PopulateTouchpadSettingsPanel();
            }
            UpdateActionStates();
        }
    }

    private async Task ApplyTouchpadSettingsAsync(bool restartSession)
    {
        _touchpadPreference = ReadTouchpadSettingsPanel();
        _touchpadSettingsStore.Save(_touchpadPreference);
        if (!restartSession)
        {
            return;
        }
        await StopStreamingAsync(TouchpadSessionKey);
        await StartTouchpadAsync(_touchpadPreference);
    }

    private IReadOnlyList<TouchpadDeviceChoice>
        BuildTouchpadDeviceChoices()
    {
        StreamProcessState? active =
            GetActiveStream(TouchpadSessionKey);
        return _adbDevices
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                bool isCurrentSession = active != null
                    && active.DeviceAssignmentKey.Equals(
                        deviceKey,
                        StringComparison.OrdinalIgnoreCase);
                bool usedByAnotherLocalSession =
                    _streamProcesses.Values.Any(state =>
                        state.IsRunning
                        && !state.DisplayDeviceName.Equals(
                            TouchpadSessionKey,
                            StringComparison.OrdinalIgnoreCase)
                        && state.DeviceAssignmentKey.Equals(
                            deviceKey,
                            StringComparison.OrdinalIgnoreCase));
                bool streamingElsewhere =
                    device.IsStreaming && !isCurrentSession;
                bool selectable =
                    isCurrentSession
                    || (device.IsSelectable
                        && !usedByAnotherLocalSession
                        && !streamingElsewhere);
                string streamingSuffix =
                    device.IsStreaming
                        ? LocalizationManager.Text(
                            "（串流中）",
                            " (Streaming)")
                        : string.Empty;
                return new TouchpadDeviceChoice(
                    device.Serial,
                    device.DisplayName + streamingSuffix,
                    device.IsStreaming,
                    selectable);
            })
            .OrderByDescending(device =>
                device.Serial.Equals(
                    _touchpadPreference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase))
            .ThenBy(device => device.DisplayName)
            .ToArray();
    }

    private async Task StartTouchpadAsync(
        TouchpadPreference preference)
    {
        if (HasActiveStream(TouchpadSessionKey))
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(preference.DeviceSerial))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "請先選擇 Android 裝置。",
                    "Select an Android device first."));
        }

        AdbDeviceInfo? selectedDevice = _adbDevices.FirstOrDefault(
            device => device.Serial.Equals(
                preference.DeviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (selectedDevice == null)
        {
            await RefreshConnectedDevicesAsync();
            selectedDevice = _adbDevices.FirstOrDefault(device =>
                device.Serial.Equals(
                    preference.DeviceSerial,
                    StringComparison.OrdinalIgnoreCase));
        }
        if (selectedDevice == null)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "選擇的 Android 裝置已中斷連線。",
                    "The selected Android device is no longer connected."));
        }

        EnsureDeviceAssignmentAvailable(
            TouchpadSessionKey,
            selectedDevice.Serial);
        string selectedDeviceKey =
            GetDeviceAssignmentKey(selectedDevice);
        PairingCredential pairing = await EnsureAndroidReadyAsync(
            selectedDevice,
            1600,
            1000);
        selectedDeviceKey = CreatePhysicalDeviceKey(
            pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            TouchpadSessionKey,
            selectedDeviceKey);

        string host = ToolLocator.FindHost();
        int adbPort = selectedDevice.IsUsb
            ? AllocateAdbPort()
            : 0;
        var startInfo = new ProcessStartInfo
        {
            FileName = host,
            WorkingDirectory = Path.GetDirectoryName(host)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        AddArguments(
            startInfo,
            "touchpad",
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--pointer-speed",
                preference.PointerSpeed.ToString(
                    "0.###",
                    CultureInfo.InvariantCulture));
        if (!preference.NaturalScrolling)
        {
            startInfo.ArgumentList.Add("--no-natural-scroll");
        }
        if (!preference.TapToClick)
        {
            startInfo.ArgumentList.Add("--no-tap-to-click");
        }
        if (!preference.TapDrag)
        {
            startInfo.ArgumentList.Add("--no-tap-drag");
        }
        if (preference.ThreeFingerDrag)
        {
            startInfo.ArgumentList.Add("--three-finger-drag");
        }
        if (!preference.Haptics)
        {
            startInfo.ArgumentList.Add("--no-haptics");
        }
        if (!preference.MultiFingerGestures)
        {
            startInfo.ArgumentList.Add(
                "--no-multifinger-gestures");
        }
        if (selectedDevice.IsUsb)
        {
            AddArguments(
                startInfo,
                "--transport",
                "usb",
                "--adb",
                ToolLocator.FindAdb(),
                "--adb-serial",
                selectedDevice.Serial,
                "--adb-port",
                adbPort.ToString(
                    CultureInfo.InvariantCulture));
        }
        else
        {
            AddArguments(
                startInfo,
                "--transport",
                "network",
                "--network-address",
                selectedDevice.NetworkAddress,
                "--network-port",
                selectedDevice.NetworkPort.ToString(
                    CultureInfo.InvariantCulture));
        }

        var process = new Process
        {
            StartInfo = startInfo,
        };
        var state = new StreamProcessState(
            TouchpadSessionKey,
            selectedDevice.DisplayName,
            selectedDevice.Serial,
            selectedDeviceKey,
            adbPort,
            selectedDevice.Transport,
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
                LocalizationManager.Text(
                    "無法啟動 ScreenBridge Host。",
                    "Unable to start ScreenBridge Host."));
        }
        try
        {
            _hostProcessJob.Assign(process);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
            throw;
        }

        _streamProcesses[TouchpadSessionKey] = state;
        SetDeviceStreamingState(selectedDeviceKey, true);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.EnableRaisingEvents = true;
        UpdateTouchpadCard();
        UpdateActionStates();
    }

    private void UpdateTouchpadCard()
    {
        if (TouchpadCardButton == null)
        {
            return;
        }
        TouchpadCardButton.Visibility = _touchpadPreference.Added
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!_touchpadPreference.Added)
        {
            return;
        }

        bool selected = _settingsMode == SettingsPanelMode.Touchpad;
        TouchpadCardButton.Background = selected
            ? SelectedDisplayBrush
            : ScreenBridgeDisplayBrush;
        TouchpadCardButton.BorderBrush = selected
            ? AccentBorderBrush
            : ScreenBridgeBorderBrush;

        StreamProcessState? active =
            GetActiveStream(TouchpadSessionKey);
        if (active == null)
        {
            // A glow keeps the label centred; a status dot would shift it.
            TouchpadCardButton.Effect = null;
            TouchpadCardButton.ToolTip = LocalizationManager.Text(
                "觸控板 · 尚未連線",
                "Touchpad · Not connected");
            return;
        }

        SolidColorBrush statusBrush = active.IsReady
            ? ConnectedBrush
            : WaitingBrush;
        TouchpadCardButton.Effect = CreateStatusGlow(statusBrush.Color);
        // Selection owns the border, so only tint it when unselected.
        if (!selected)
        {
            TouchpadCardButton.BorderBrush = statusBrush;
        }
        TouchpadCardButton.ToolTip = active.IsReady
            ? LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 已就緒",
                $"{active.DeviceDisplayName} · Ready")
            : LocalizationManager.Text(
                $"{active.DeviceDisplayName} · 連線中",
                $"{active.DeviceDisplayName} · Connecting");
    }

    private static System.Windows.Media.Effects.DropShadowEffect
        CreateStatusGlow(Color color)
    {
        return new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = color,
            BlurRadius = 26,
            ShadowDepth = 0,
            Opacity = 0.95,
        };
    }

    private void OpenSettingsPanel(string deviceName)
    {
        IReadOnlyList<DisplayInfo> displays = _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display = displays.FirstOrDefault(candidate =>
            candidate.DeviceName.Equals(
                deviceName,
                StringComparison.OrdinalIgnoreCase));
        if (display == null || !IsOwnedDisplay(display, out _))
        {
            return;
        }
        _settingsDisplayDeviceName = display.DeviceName;
        _settingsMode = SettingsPanelMode.Display;
        SettingsPanelTitle.Text = LocalizationManager.Text(
            "螢幕設定",
            "Display settings");
        DisplaySettingsContent.Visibility = Visibility.Visible;
        TouchpadSettingsContent.Visibility = Visibility.Collapsed;
        RemoveDisplayMenuItem.Header = LocalizationManager.Text(
            "移除顯示器",
            "Remove display");
        EnsurePreference(display);
        SettingsPanel.Visibility = Visibility.Visible;
        PopulateSettingsPanel();
        RenderDisplayTopology();
        UpdateTouchpadCard();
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
        _settingsMode = SettingsPanelMode.None;
        SettingsPanel.Visibility = Visibility.Collapsed;
        RenderDisplayTopology();
        UpdateTouchpadCard();
    }

    private void PopulateSettingsPanel()
    {
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        IReadOnlyList<DisplayInfo> displays = _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display = displays.FirstOrDefault(candidate =>
            candidate.DeviceName.Equals(
                _settingsDisplayDeviceName,
                StringComparison.OrdinalIgnoreCase));
        if (display == null || !IsOwnedDisplay(display, out _))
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
            CodecComboBox.ItemsSource = CodecChoices;
            CodecComboBox.SelectedItem =
                CodecChoices.First(choice =>
                    choice.Id.Equals(
                        NormalizeCodec(preference.Codec),
                        StringComparison.OrdinalIgnoreCase));
            TouchEnabledCheckBox.IsChecked =
                preference.TouchEnabled;
            GpuNameText.Text =
                VirtualDisplayController.GetDisplayGpuName(
                    display.MonitorDevicePath)
                ?? LocalizationManager.Text(
                    "無法辨識",
                    "Unknown");
            StreamProcessState? activeStream =
                GetActiveStream(display.DeviceName);
            if (activeStream == null)
            {
                SetStreamStatus(
                    StreamStatusKind.Idle,
                    LocalizationManager.Text("待機中", "Idle"));
            }
            else
            {
                SetStreamStatus(
                    StreamStatusKind.Live,
                    LocalizationManager.Text("串流中", "Streaming"),
                    activeStream.DeviceDisplayName);
            }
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
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display =
            _settingsDisplayDeviceName != null
            && _ownedMonitorIndices.TryGetValue(
                _settingsDisplayDeviceName,
                out int monitorIndex)
                ? FindOwnedDisplay(displays, monitorIndex)
                : null;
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
            .Where(mode =>
                SavedDisplaySettings.IsBuiltInResolution(
                    mode.Width,
                    mode.Height))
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
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display =
            _settingsDisplayDeviceName != null
            && _ownedMonitorIndices.TryGetValue(
                _settingsDisplayDeviceName,
                out int monitorIndex)
                ? FindOwnedDisplay(displays, monitorIndex)
                : null;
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
        Brush active = (Brush)FindResource("SegmentSelectedBrush");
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
        AdbDeviceInfo[] availableDevices = _adbDevices
            .Select(device =>
            {
                string assignmentKey = GetDeviceAssignmentKey(device);
                StreamProcessState[] localAssignments = _streamProcesses
                    .Values
                    .Where(state =>
                        state.IsRunning
                        && state.DeviceAssignmentKey.Equals(
                            assignmentKey,
                            StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                bool assignedToCurrentDisplay = localAssignments.Any(state =>
                    state.DisplayDeviceName.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase));
                bool assignedToAnotherDisplay = localAssignments.Any(state =>
                    !state.DisplayDeviceName.Equals(
                        _settingsDisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase));
                bool streamingOnAnotherHost =
                    device.IsStreaming && localAssignments.Length == 0;
                return device with
                {
                    IsStreaming =
                        device.IsStreaming || localAssignments.Length > 0,
                    IsSelectable = assignedToCurrentDisplay
                        || (!assignedToAnotherDisplay
                            && !streamingOnAnotherHost),
                };
            })
            .ToArray();

        AdbDeviceInfo? assigned = availableDevices.FirstOrDefault(
            device => device.IsSelectable
                && device.Serial.Equals(
                    preferredSerial,
                    StringComparison.OrdinalIgnoreCase));
        if (assigned != null)
        {
            _deviceTransport = assigned.Transport;
        }
        else if (!availableDevices.Any(
                     device => device.Transport == _deviceTransport))
        {
            _deviceTransport = availableDevices.FirstOrDefault()?.Transport
                ?? DeviceTransport.Usb;
        }
        UpdateTransportButtons(availableDevices);

        AdbDeviceInfo[] listedDevices = availableDevices
            .Where(device => device.Transport == _deviceTransport)
            .OrderBy(device => device.Model, StringComparer.CurrentCulture)
            .ToArray();
        DeviceComboBox.ItemsSource = listedDevices;
        DeviceComboBox.SelectedItem = listedDevices.FirstOrDefault(
            device => device.IsSelectable
                && device.Serial.Equals(
                    preferredSerial,
                    StringComparison.OrdinalIgnoreCase))
            ?? listedDevices.FirstOrDefault(device => device.IsSelectable);
    }

    private void UpdateTransportButtons(
        IReadOnlyList<AdbDeviceInfo> availableDevices)
    {
        bool usbSelected = _deviceTransport == DeviceTransport.Usb;
        Brush active = new SolidColorBrush(
            Color.FromRgb(0x29, 0x3A, 0x3F));
        Brush activeText = (Brush)FindResource("TextBrush");
        Brush inactiveText = (Brush)FindResource("MutedTextBrush");
        UsbTransportButton.Background =
            usbSelected ? active : Brushes.Transparent;
        NetworkTransportButton.Background =
            usbSelected ? Brushes.Transparent : active;
        UsbTransportButton.Foreground =
            usbSelected ? activeText : inactiveText;
        NetworkTransportButton.Foreground =
            usbSelected ? inactiveText : activeText;

        int usbCount = availableDevices.Count(device => device.IsUsb);
        int networkCount = availableDevices.Count - usbCount;
        UsbTransportButton.IsEnabled = usbCount > 0 || !usbSelected;
        NetworkTransportButton.IsEnabled = networkCount > 0 || usbSelected;
        UsbTransportButton.ToolTip = LocalizationManager.Text(
            $"USB：{usbCount} 台裝置",
            $"USB: {usbCount} device(s)");
        NetworkTransportButton.ToolTip = LocalizationManager.Text(
            $"Wi-Fi：{networkCount} 台裝置",
            $"Wi-Fi: {networkCount} device(s)");
    }

    private void TransportButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        DeviceTransport transport =
            ReferenceEquals(sender, NetworkTransportButton)
                ? DeviceTransport.Network
                : DeviceTransport.Usb;
        if (_deviceTransport == transport
            || _settingsDisplayDeviceName == null)
        {
            return;
        }

        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display =
            _ownedMonitorIndices.TryGetValue(
                _settingsDisplayDeviceName,
                out int monitorIndex)
                ? FindOwnedDisplay(displays, monitorIndex)
                : null;
        if (display == null)
        {
            return;
        }

        _deviceTransport = transport;
        ResolutionChoice? previousChoice =
            ResolutionComboBox.SelectedItem as ResolutionChoice;
        DisplayPreference preference = EnsurePreference(display);
        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(string.Empty);
            PopulateResolutionChoices(display, preference, previousChoice);
            PopulateFpsChoices(
                GetPreferredDeviceRefreshRate(
                    DeviceComboBox.SelectedItem as AdbDeviceInfo,
                    preference.Fps));
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private async void ApplySettingsButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            await RunTouchpadActionAsync(() =>
                ApplyTouchpadSettingsAsync(
                    HasActiveStream(TouchpadSessionKey)));
            return;
        }
        if (_settingsDisplayDeviceName == null)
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

    private static MonitorReplacementProfile
        CreateMonitorRollbackProfile(
            DisplayInfo display,
            DisplayPreference preference,
            SavedDisplaySettings? settings)
    {
        int nativeWidth = settings?.NativeWidth ?? 0;
        int nativeHeight = settings?.NativeHeight ?? 0;
        if ((nativeWidth <= 0 || nativeHeight <= 0)
            && preference.IsNative)
        {
            nativeWidth = display.Width;
            nativeHeight = display.Height;
        }
        if (nativeWidth > 0 && nativeHeight > 0)
        {
            int longer = Math.Max(nativeWidth, nativeHeight);
            int shorter = Math.Min(nativeWidth, nativeHeight);
            bool landscape = display.Width >= display.Height;
            nativeWidth = landscape ? longer : shorter;
            nativeHeight = landscape ? shorter : longer;
        }
        else
        {
            nativeWidth = 0;
            nativeHeight = 0;
        }

        int physicalWidthMm = settings?.PhysicalWidthMm ?? 0;
        int physicalHeightMm = settings?.PhysicalHeightMm ?? 0;
        (physicalWidthMm, physicalHeightMm) = OrientPhysicalSize(
            physicalWidthMm,
            physicalHeightMm,
            display.Width,
            display.Height);
        return new MonitorReplacementProfile(
            nativeWidth,
            nativeHeight,
            physicalWidthMm,
            physicalHeightMm);
    }

    private async Task<string> ReplaceOwnedDisplayAsync(
        int monitorIndex,
        DisplayInfo previousDisplay,
        DisplayPreference previousPreference,
        DisplayPreference requested,
        MonitorReplacementProfile profile,
        MonitorReplacementProfile rollbackProfile,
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
        bool replacementStarted = false;
        try
        {
            _displayController.ReplaceMonitor(
                monitorIndex,
                profile.NativeWidth,
                profile.NativeHeight,
                profile.PhysicalWidthMm,
                profile.PhysicalHeightMm);
            replacementStarted = true;

            DisplayInfo replacement =
                await _layout.WaitForScreenBridgeReplacementAsync(
                    CancellationToken.None,
                    otherOwnedMonitorDevicePaths,
                    profile.NativeWidth,
                    profile.NativeHeight,
                    requested.Fps);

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
            string activeDeviceName =
                _layout.FindDisplayByMonitorDevicePath(
                    replacement.MonitorDevicePath)
                ?.DeviceName
                ?? throw new InvalidOperationException(
                    "Windows 在套用顯示設定後未保留 ScreenBridge 顯示器。");
            _preferences[activeDeviceName] = requested;
            return activeDeviceName;
        }

        catch (Exception replacementError) when (replacementStarted)
        {
            try
            {
                await RollbackOwnedDisplayAsync(
                    monitorIndex,
                    previousDisplay,
                    previousPreference,
                    rollbackProfile,
                    otherDisplaySnapshots);
            }
            catch (Exception rollbackError)
            {
                bool slotReleased =
                    TryReleaseFailedMonitorSlot(monitorIndex);
                throw new InvalidOperationException(
                    replacementError.Message
                        + "\n\n切換失敗後也無法自動還原原本的 "
                        + $"ScreenBridge 顯示器：{rollbackError.Message}"
                        + (slotReleased
                            ? "\n\n失敗的顯示器插槽已安全釋放，"
                                + "可以重新按＋新增。"
                            : "\n\n驅動沒有釋放失敗的顯示器插槽，"
                                + "請重新啟動 ScreenBridge。"),
                    replacementError);
            }
            throw;
        }
    }

    private bool TryReleaseFailedMonitorSlot(int monitorIndex)
    {
        if (_displayController == null)
        {
            return false;
        }
        try
        {
            _displayController.RemoveMonitor(monitorIndex);
        }
        catch (COMException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        foreach (string deviceName in _ownedMonitorIndices
                     .Where(entry => entry.Value == monitorIndex)
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _ownedMonitorIndices.Remove(deviceName);
            _preferences.Remove(deviceName);
        }
        _ownedMonitorDevicePaths.Remove(monitorIndex);
        return true;
    }

    private async Task RollbackOwnedDisplayAsync(
        int monitorIndex,
        DisplayInfo previousDisplay,
        DisplayPreference previousPreference,
        MonitorReplacementProfile rollbackProfile,
        IReadOnlyList<OwnedDisplaySnapshot> otherDisplaySnapshots)
    {
        if (_displayController == null)
        {
            throw new InvalidOperationException(
                "ScreenBridge 顯示驅動控制器已關閉。");
        }
        string[] otherOwnedMonitorDevicePaths =
            _ownedMonitorDevicePaths
                .Where(entry => entry.Key != monitorIndex)
                .Select(entry => entry.Value)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();
        _displayController.ReplaceMonitor(
            monitorIndex,
            rollbackProfile.NativeWidth,
            rollbackProfile.NativeHeight,
            rollbackProfile.PhysicalWidthMm,
            rollbackProfile.PhysicalHeightMm);
        DisplayInfo restored =
            await _layout.WaitForScreenBridgeReplacementAsync(
                CancellationToken.None,
                otherOwnedMonitorDevicePaths,
                rollbackProfile.NativeWidth,
                rollbackProfile.NativeHeight,
                previousDisplay.RefreshRate);
        _ownedMonitorDevicePaths[monitorIndex] =
            restored.MonitorDevicePath;
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        await RestoreOwnedDisplaySnapshotsAsync(
            otherDisplaySnapshots);
        RebindOwnedDisplays(_layout.GetActiveDisplays());

        restored = _layout.FindDisplayByMonitorDevicePath(
                restored.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "Windows 沒有保留還原後的 ScreenBridge 顯示器。");
        var previousMode = previousPreference with
        {
            Width = previousDisplay.Width,
            Height = previousDisplay.Height,
            Fps = previousDisplay.RefreshRate,
        };
        await EnsureDisplayModeAvailableAsync(
            restored.DeviceName,
            previousMode);
        restored = _layout.RestoreDisplayState(
            restored.DeviceName,
            previousDisplay.Width,
            previousDisplay.Height,
            previousDisplay.RefreshRate,
            previousDisplay.X,
            previousDisplay.Y,
            previousDisplay.Orientation,
            previousDisplay.FixedOutput);
        await Task.Delay(450);
        RebindOwnedDisplays(_layout.GetActiveDisplays());
        string activeDeviceName =
            _layout.FindDisplayByMonitorDevicePath(
                restored.MonitorDevicePath)
            ?.DeviceName
            ?? throw new InvalidOperationException(
                "Windows 在還原設定後移除了 ScreenBridge 顯示器。");
        _preferences[activeDeviceName] = previousPreference;
        _settingsDisplayDeviceName = activeDeviceName;
    }

    private async Task ApplyDisplaySettingsAsync(
        string deviceName,
        DisplayPreference requested,
        bool startStreamWhenStopped = false)
    {
        int? knownMonitorIndex =
            _ownedMonitorIndices.TryGetValue(
                deviceName,
                out int existingMonitorIndex)
                ? existingMonitorIndex
                : null;
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        if (knownMonitorIndex == null
            && _ownedMonitorIndices.TryGetValue(
                deviceName,
                out int reboundMonitorIndex))
        {
            knownMonitorIndex = reboundMonitorIndex;
        }
        DisplayInfo? current = knownMonitorIndex is int ownedIndex
            ? FindOwnedDisplay(displays, ownedIndex)
            : null;
        if (current == null)
        {
            throw new InvalidOperationException(
                "Windows 找不到選取的 ScreenBridge 顯示器。");
        }
        deviceName = current.DeviceName;
        _settingsDisplayDeviceName = deviceName;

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
                !GetDeviceAssignmentKey(
                    previousPreference.DeviceSerial).Equals(
                    GetDeviceAssignmentKey(
                        requested.DeviceSerial),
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
            MonitorReplacementProfile? rollbackProfile = null;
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
                rollbackProfile =
                    CreateMonitorRollbackProfile(
                        current,
                        previousPreference,
                        previousSettings);
                otherDisplaySnapshots =
                    CaptureOwnedDisplaySnapshots(monitorIndex);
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
                SetStreamStatus(
                    StreamStatusKind.Busy,
                    LocalizationManager.Text(
                        "正在切換 Android 顯示器…",
                        "Switching the Android display…"));
                activeDeviceName = await ReplaceOwnedDisplayAsync(
                    monitorIndex,
                    current,
                    previousPreference,
                    requested,
                    replacementProfile!,
                    rollbackProfile!,
                    otherDisplaySnapshots);
                activeMonitorDevicePath =
                    _ownedMonitorDevicePaths[monitorIndex];
            }
            else
            {
                _preferences[activeDeviceName] = requested;
                if (modeChanged)
                {
                    SetStreamStatus(
                    StreamStatusKind.Busy,
                    LocalizationManager.Text(
                        "正在套用顯示模式…",
                        "Applying the display mode…"));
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
            SetStreamStatus(
                StreamStatusKind.Error,
                LocalizationManager.Text("配對已取消", "Pairing cancelled"));
        }
        catch (AndroidUpdatePendingException)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android App 更新",
                    "Waiting for the Android app update"));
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
            || BitrateComboBox.SelectedItem is not int bitrate
            || CodecComboBox.SelectedItem is not CodecChoice codec)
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
            resolution.IsNative,
            TouchEnabledCheckBox.IsChecked == true,
            codec.Id);
    }

    private async void StreamButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            await RunTouchpadActionAsync(async () =>
            {
                if (HasActiveStream(TouchpadSessionKey))
                {
                    await StopStreamingAsync(TouchpadSessionKey);
                    return;
                }
                _touchpadPreference = ReadTouchpadSettingsPanel();
                _touchpadSettingsStore.Save(_touchpadPreference);
                await StartTouchpadAsync(_touchpadPreference);
            });
            return;
        }
        if (_settingsDisplayDeviceName == null)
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
        int? knownMonitorIndex =
            _ownedMonitorIndices.TryGetValue(
                displayDeviceName,
                out int existingMonitorIndex)
                ? existingMonitorIndex
                : null;
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        if (knownMonitorIndex == null
            && _ownedMonitorIndices.TryGetValue(
                displayDeviceName,
                out int reboundMonitorIndex))
        {
            knownMonitorIndex = reboundMonitorIndex;
        }
        DisplayInfo display = knownMonitorIndex is int ownedIndex
            ? FindOwnedDisplay(displays, ownedIndex)
                ?? throw new InvalidOperationException(
                    "Windows 找不到 ScreenBridge 延伸螢幕。")
            : throw new InvalidOperationException(
                "無法識別這個 ScreenBridge 顯示器的驅動插槽。");
        if (!display.IsScreenBridge)
        {
            throw new InvalidOperationException(
                "選取的顯示器不是 ScreenBridge 虛擬螢幕。");
        }
        displayDeviceName = display.DeviceName;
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
                "找不到可用的 Android 裝置。"
                + "請接上 USB，或讓已開啟 ScreenBridge 的裝置"
                + "連到相同區域網路。");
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
        string selectedDeviceKey =
            GetDeviceAssignmentKey(selectedDevice);
        StreamProcessState? deviceInUse = _streamProcesses.Values
            .FirstOrDefault(state =>
                state.IsRunning
                && state.DeviceAssignmentKey.Equals(
                    selectedDeviceKey,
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
        selectedDeviceKey = CreatePhysicalDeviceKey(pairing.DeviceId);
        EnsureDeviceAssignmentKeyAvailable(
            displayDeviceName,
            selectedDeviceKey);
        deviceInUse = _streamProcesses.Values.FirstOrDefault(state =>
            state.IsRunning
            && state.DeviceAssignmentKey.Equals(
                selectedDeviceKey,
                StringComparison.OrdinalIgnoreCase));
        if (deviceInUse != null)
        {
            throw new InvalidOperationException(
                $"Android 裝置「{selectedDevice.Model}」目前已由 "
                + $"{deviceInUse.DisplayDeviceName} 使用。"
                + "每支手機或平板同時只能接收一個螢幕。");
        }

        string host = ToolLocator.FindHost();
        string capture = ToolLocator.FindCapture();
        int adbPort = selectedDevice.IsUsb
            ? AllocateAdbPort()
            : 0;
        var startInfo = new ProcessStartInfo
        {
            FileName = host,
            WorkingDirectory = Path.GetDirectoryName(host)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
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
            "--codec",
            NormalizeCodec(preference.Codec),
            "--host-id",
            pairing.HostId,
            "--pairing-token",
            pairing.PairingToken,
            "--capture",
            capture);
        if (selectedDevice.IsUsb)
        {
            AddArguments(
                startInfo,
                "--transport",
                "usb",
                "--adb",
                ToolLocator.FindAdb(),
                "--adb-serial",
                preference.DeviceSerial,
                "--adb-port",
                adbPort.ToString());
        }
        else
        {
            AddArguments(
                startInfo,
                "--transport",
                "network",
                "--network-address",
                selectedDevice.NetworkAddress,
                "--network-port",
                selectedDevice.NetworkPort.ToString());
        }
        if (preference.TouchEnabled)
        {
            startInfo.ArgumentList.Add("--touch");
        }

        var process = new Process
        {
            StartInfo = startInfo,
        };
        var state = new StreamProcessState(
            display.DeviceName,
            selectedDevice.DisplayName,
            preference.DeviceSerial,
            selectedDeviceKey,
            adbPort,
            selectedDevice.Transport,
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
                LocalizationManager.Text(
                    "無法啟動 ScreenBridge Host。",
                    "Unable to start ScreenBridge Host."));
        }
        try
        {
            _hostProcessJob.Assign(process);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
            throw;
        }

        _streamProcesses[display.DeviceName] = state;
        SetDeviceStreamingState(selectedDeviceKey, true);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        StreamButton.Content = LocalizationManager.Text(
            "停止串流",
            "Stop streaming");
        SetStreamStatus(
            StreamStatusKind.Busy,
            LocalizationManager.Text(
                "正在連線 Android 裝置…",
                "Connecting to the Android device…"));
        process.EnableRaisingEvents = true;
        RenderDisplayTopology();
        UpdateActionStates();
    }

    private async Task<PairingCredential> EnsureAndroidReadyAsync(
        AdbDeviceInfo device,
        int streamWidth,
        int streamHeight)
    {
        if (!device.IsUsb)
        {
            return await EnsureNetworkReadyAsync(device);
        }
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
                LocalizationManager.Text(
                    $"選擇的裝置「{device.Model}」沒有安裝 ScreenBridge。"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "是否現在透過 USB 安裝？",
                    $"ScreenBridge is not installed on “{device.Model}”."
                        + Environment.NewLine
                        + Environment.NewLine
                        + "Install it over USB now?"),
                LocalizationManager.Text(
                    "裝置尚未安裝 ScreenBridge",
                    "ScreenBridge is not installed"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (install != MessageBoxResult.Yes)
            {
                throw new PairingCancelledException();
            }

            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在安裝 Android ScreenBridge…",
                    "Installing ScreenBridge on Android…"));
            await service.InstallAsync(
                ToolLocator.FindAndroidApk(),
                CancellationToken.None);
            if (!await service.IsInstalledAsync(CancellationToken.None))
            {
                throw new IOException(
                    LocalizationManager.Text(
                        "ADB 回報安裝完成，但裝置上仍找不到 ScreenBridge。",
                        "ADB reported a successful install, but ScreenBridge is still unavailable on the device."));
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
                LocalizationManager.Text(
                    $"「{device.Model}」上的 ScreenBridge 需要更新。"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "是否現在透過 USB 更新至 "
                        + $"{AndroidPairingService.PackagedVersionName}？",
                    $"ScreenBridge on “{device.Model}” must be updated."
                        + Environment.NewLine
                        + Environment.NewLine
                        + "Update it over USB to "
                        + $"{AndroidPairingService.PackagedVersionName} now?"),
                LocalizationManager.Text(
                    "需要更新 Android ScreenBridge",
                    "Android ScreenBridge update required"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (update != MessageBoxResult.Yes)
            {
                throw new PairingCancelledException();
            }

            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在更新 Android ScreenBridge…",
                    "Updating Android ScreenBridge…"));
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
                    LocalizationManager.Text(
                        "ADB 回報更新完成，但 Android ScreenBridge "
                            + "版本仍未更新。",
                        "ADB reported a successful update, but the Android ScreenBridge version did not change."));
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
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待使用者確認配對碼…",
                    "Waiting for pairing code confirmation…"));
            var dialog = new PairingDialog(
                challenge.DeviceName,
                challenge.Code)
            {
                Owner = this,
            };
            if (ModalBlur.ShowDialog(dialog, RootLayout) != true)
            {
                return null;
            }
            rememberOnWindows = dialog.RememberDevice;
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android 裝置確認配對…",
                    "Waiting for the Android device to confirm pairing…"));
            return new PairingDecision(rememberOnWindows);
        }

        SetStreamStatus(
            StreamStatusKind.Busy,
            string.IsNullOrWhiteSpace(existingToken)
                ? LocalizationManager.Text(
                    "正在要求首次配對…",
                    "Requesting first-time pairing…")
                : LocalizationManager.Text(
                    "正在驗證已配對裝置…",
                    "Verifying the paired device…"));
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

    private async Task<PairingCredential> EnsureNetworkReadyAsync(
        AdbDeviceInfo device)
    {
        if (device.RequiresUpdate
            && !device.SupportsNetworkUpdate)
        {
            MessageBoxResult openDownload = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"「{device.Model}」上的 ScreenBridge 需要更新。"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "目前安裝的版本尚不支援直接 Wi-Fi 更新。"
                        + "是否開啟 QR 下載視窗？",
                    $"ScreenBridge on “{device.Model}” must be updated."
                        + Environment.NewLine
                        + Environment.NewLine
                        + "The installed version does not support direct "
                        + "Wi-Fi updates yet. Open the QR download window?"),
                LocalizationManager.Text(
                    "需要更新 Android ScreenBridge",
                    "Android ScreenBridge update required"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openDownload == MessageBoxResult.Yes)
            {
                var download = new AndroidAppDownloadDialog(
                    ToolLocator.FindAndroidApk())
                {
                    Owner = this,
                };
                ModalBlur.ShowDialog(download, RootLayout);
            }
            throw new AndroidUpdatePendingException();
        }

        TrustedAndroidDevice? remembered =
            _pairingStore.Find(device.Serial)
            ?? _pairingStore.FindByDeviceId(
                device.Serial["network:".Length..]);
        string existingToken =
            remembered?.PairingToken
            ?? string.Empty;
        bool rememberOnWindows = remembered != null;

        PairingDecision? ShowChallenge(PairingChallenge challenge)
        {
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "請確認兩端顯示相同的配對碼",
                    "Confirm the pairing code on both sides"));
            var dialog = new PairingDialog(
                challenge.DeviceName,
                challenge.Code)
            {
                Owner = this,
            };
            if (ModalBlur.ShowDialog(dialog, RootLayout) != true)
            {
                return null;
            }
            rememberOnWindows = dialog.RememberDevice;
            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "等待 Android 裝置確認配對…",
                    "Waiting for the Android device to confirm pairing…"));
            return new PairingDecision(rememberOnWindows);
        }

        SetStreamStatus(
            StreamStatusKind.Busy,
            string.IsNullOrWhiteSpace(existingToken)
                ? LocalizationManager.Text(
                    "正在透過區域網路配對…",
                    "Pairing over the local network…")
                : LocalizationManager.Text(
                    "正在驗證已記住的網路裝置…",
                    "Verifying the remembered network device…"));
        var service = new NetworkPairingService(
            device.NetworkAddress,
            device.NetworkPort);
        PairingCredential credential = await service.PairAsync(
            _pairingStore.HostId,
            existingToken,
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

        if (device.RequiresUpdate)
        {
            string installedVersion =
                string.IsNullOrWhiteSpace(device.AppVersionName)
                    ? LocalizationManager.Text(
                        "較舊版本",
                        "an earlier version")
                    : device.AppVersionName;
            MessageBoxResult update = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"「{device.Model}」目前是 {installedVersion}。"
                        + Environment.NewLine
                        + $"是否透過 Wi-Fi 更新至 "
                        + $"{AndroidPairingService.PackagedVersionName}？"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "APK 會透過已驗證的加密連線傳送，"
                        + "Android 仍會要求你確認安裝。",
                    $"“{device.Model}” currently has "
                        + $"{installedVersion}. Update it over Wi-Fi to "
                        + $"{AndroidPairingService.PackagedVersionName}?"
                        + Environment.NewLine
                        + Environment.NewLine
                        + "The APK will be sent through the authenticated "
                        + "encrypted connection. Android will still ask "
                        + "you to confirm installation."),
                LocalizationManager.Text(
                    "透過 Wi-Fi 更新 Android ScreenBridge",
                    "Update Android ScreenBridge over Wi-Fi"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (update != MessageBoxResult.Yes)
            {
                throw new AndroidUpdatePendingException();
            }

            SetStreamStatus(
                StreamStatusKind.Busy,
                LocalizationManager.Text(
                    "正在透過 Wi-Fi 傳送 Android 更新…",
                    "Sending the Android update over Wi-Fi…"));
            var updateService = new NetworkUpdateService(
                device.NetworkAddress,
                device.NetworkPort);
            await updateService.SendAsync(
                credential.HostId,
                credential.PairingToken,
                ToolLocator.FindAndroidApk(),
                CancellationToken.None);
            MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "APK 已安全傳送。請在 Android 裝置確認安裝，"
                        + "更新完成並重新開啟 App 後再開始串流。",
                    "The APK was transferred securely. Confirm the "
                        + "installation on Android, then reopen the app "
                        + "before starting the stream."),
                LocalizationManager.Text(
                    "等待 Android 安裝更新",
                    "Waiting for Android to install the update"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            throw new AndroidUpdatePendingException();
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
            await StopHostProcessAsync(state.Process);
        }
        finally
        {
            state.Process.Dispose();
        }
        if (state.Transport == DeviceTransport.Usb)
        {
            await RemoveAdbForwardAsync(
                state.DeviceSerial,
                state.AdbPort);
        }
        SetDeviceStreamingState(state.DeviceAssignmentKey, false);
        if (displayDeviceName.Equals(
                TouchpadSessionKey,
                StringComparison.OrdinalIgnoreCase))
        {
            UpdateTouchpadCard();
        }

        if (string.Equals(
                _settingsDisplayDeviceName,
                displayDeviceName,
                StringComparison.OrdinalIgnoreCase))
        {
            StreamButton.Content = LocalizationManager.Text(
                "開始串流",
                "Start streaming");
            SetStreamStatus(
                StreamStatusKind.Idle,
                LocalizationManager.Text("待機中", "Idle"));
        }
        RenderDisplayTopology();
        UpdateActionStates();
    }

    private static async Task StopHostProcessAsync(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            SignalHostProcessStop(process);
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromMilliseconds(1500));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private static void SignalHostProcessStop(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            process.StandardInput.WriteLine("stop");
            process.StandardInput.Flush();
            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void StopOrphanedHostProcesses()
    {
        string hostPath;
        try
        {
            hostPath = ToolLocator.FindHost();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        int sessionId;
        using (Process current = Process.GetCurrentProcess())
        {
            sessionId = current.SessionId;
        }
        foreach (Process process in
                 Process.GetProcessesByName("ScreenBridge.Host"))
        {
            try
            {
                if (process.SessionId != sessionId
                    || !string.Equals(
                        process.MainModule?.FileName,
                        hostPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
            }
            catch (SystemException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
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
        if (eventArgs.Data is not string outputData)
        {
            return;
        }
        if (state.DisplayDeviceName.Equals(
                TouchpadSessionKey,
                StringComparison.OrdinalIgnoreCase)
            && outputData.Contains(
                "touchpad ready",
                StringComparison.OrdinalIgnoreCase))
        {
            state.IsReady = true;
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(UpdateTouchpadCard));
            return;
        }
        if (!outputData.Contains(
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
                    StreamMetrics? metrics =
                        ParseStreamMetrics(outputData);
                    SetStreamStatus(
                        StreamStatusKind.Live,
                        LocalizationManager.Text("串流中", "Streaming"),
                        outputData.Replace(", ", " · "),
                        metrics);
                }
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
        string failureDetail;
        if (errorData.Contains(
                "no devices",
                StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "找不到 Android USB 裝置",
                "Android USB device not found");
        }
        else if (errorData.Contains(
                 "unauthorized",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "請在 Android 裝置允許 USB 偵錯",
                "Allow USB debugging on the Android device");
        }
        else if (errorData.Contains(
                 "pairing",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "Android 配對已失效",
                "Android pairing is no longer valid");
        }
        else
        {
            failureStatus = LocalizationManager.Text(
                "串流錯誤",
                "Streaming error");
            failureDetail = errorData;
        }
        state.FailureStatus = failureStatus;
        state.FailureDetail = failureDetail;

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (state.DisplayDeviceName.Equals(
                        TouchpadSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    TouchpadCardButton.Effect = CreateStatusGlow(
                        StatusErrorBrush.Color);
                    TouchpadCardButton.ToolTip = failureDetail;
                }
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    SetStreamStatus(
                        StreamStatusKind.Error,
                        failureStatus,
                        failureDetail);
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
                SetDeviceStreamingState(
                    state.DeviceAssignmentKey,
                    false);
                if (state.DisplayDeviceName.Equals(
                        TouchpadSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    UpdateTouchpadCard();
                }
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamButton.Content = LocalizationManager.Text(
                        "開始串流",
                        "Start streaming");
                    SetStreamStatus(
                        state.FailureStatus == null
                            ? StreamStatusKind.Idle
                            : StreamStatusKind.Error,
                        state.FailureStatus
                            ?? LocalizationManager.Text(
                                "串流已停止",
                                "Streaming stopped"),
                        state.FailureDetail ?? string.Empty);
                }
                state.Process.Dispose();
                RenderDisplayTopology();
                UpdateActionStates();
            }));
    }

    private enum DeviceStatusKind
    {
        Detecting,
        Connected,
        Waiting,
        Unauthorized,
        Reconnecting,
        MissingTools,
        IncompleteInstallation,
        Reconfirming,
        Recovering,
    }

    private void UpdateDeviceStatus()
    {
        int deviceCount = _adbDevices
            .GroupBy(
                GetDeviceAssignmentKey,
                StringComparer.OrdinalIgnoreCase)
            .Count();
        UsbStatusText.Text = _deviceStatus switch
        {
            DeviceStatusKind.Connected => LocalizationManager.Text(
                $"{deviceCount} 個 Android 裝置",
                deviceCount == 1
                    ? "1 Android device"
                    : $"{deviceCount} Android devices"),
            DeviceStatusKind.Unauthorized => LocalizationManager.Text(
                "請在 Android 上允許 USB 偵錯",
                "Allow USB debugging on Android"),
            DeviceStatusKind.Reconnecting => LocalizationManager.Text(
                "正在重新連接 Android USB…",
                "Reconnecting Android USB…"),
            DeviceStatusKind.MissingTools => LocalizationManager.Text(
                "找不到必要工具",
                "Required tools are missing"),
            DeviceStatusKind.IncompleteInstallation =>
                LocalizationManager.Text(
                    "ScreenBridge 安裝不完整",
                    "The ScreenBridge installation is incomplete"),
            DeviceStatusKind.Reconfirming => LocalizationManager.Text(
                "正在重新確認 Android 連線…",
                "Rechecking Android connections…"),
            DeviceStatusKind.Recovering => LocalizationManager.Text(
                "正在恢復 Android 連線…",
                "Recovering Android connections…"),
            DeviceStatusKind.Detecting => LocalizationManager.Text(
                "偵測 Android 裝置…",
                "Detecting Android devices…"),
            _ => LocalizationManager.Text(
                "等待 Android 裝置",
                "Waiting for an Android device"),
        };
        UsbStatusDot.Fill = _deviceStatus == DeviceStatusKind.Connected
            ? ConnectedBrush
            : WaitingBrush;
    }

    private enum SettingsPanelMode
    {
        None,
        Display,
        Touchpad,
    }

    private enum StreamStatusKind
    {
        Idle,
        Busy,
        Live,
        Error,
    }

    private void SetStreamStatus(
        StreamStatusKind kind,
        string state,
        string detail = "",
        StreamMetrics? metrics = null)
    {
        StreamStateText.Text = state;
        StreamDetailText.Text = detail;
        bool showMetrics = metrics != null;
        StreamDetailText.Visibility = showMetrics
            ? Visibility.Collapsed
            : Visibility.Visible;
        StreamMetricsGrid.Visibility = showMetrics
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (metrics != null)
        {
            StreamFpsValueText.Text =
                metrics.ActualFps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture)
                + "/"
                + metrics.TargetFps.ToString(
                    CultureInfo.InvariantCulture);
            StreamBitrateValueText.Text =
                metrics.BitrateMbps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture);
            SetNetworkMetricsVisible(metrics.HasNetworkMetrics);
            StreamLatencyValueText.Text =
                FormatOptionalMetric(metrics.NetworkLatencyMs, "F1");
            StreamJitterValueText.Text =
                FormatOptionalMetric(metrics.JitterP95Ms, "F2");
            StreamRecoveredValueText.Text =
                metrics.RecoveredFragments.ToString(
                    CultureInfo.InvariantCulture);
            StreamDroppedValueText.Text =
                metrics.DroppedFrames.ToString(
                    CultureInfo.InvariantCulture);
        }
        else
        {
            SetNetworkMetricsVisible(false);
        }
        StreamStateDot.Fill = kind switch
        {
            StreamStatusKind.Live => ConnectedBrush,
            StreamStatusKind.Busy => WaitingBrush,
            StreamStatusKind.Error => StatusErrorBrush,
            _ => StatusIdleBrush,
        };
        StreamStatusRow.ToolTip = metrics != null
            ? FormatStreamMetricsToolTip(state, metrics)
            : detail.Length == 0
                ? state
                : $"{state} · {detail}";
    }

    private void SetNetworkMetricsVisible(bool visible)
    {
        // Wi-Fi-only rows share the metrics grid, so collapse them together
        // to keep it a tidy 1x2 for USB and 3x2 for network streams.
        Visibility visibility = visible
            ? Visibility.Visible
            : Visibility.Collapsed;
        LatencyMetricCell.Visibility = visibility;
        JitterMetricCell.Visibility = visibility;
        RecoveredMetricCell.Visibility = visibility;
        DroppedMetricCell.Visibility = visibility;
    }

    private static StreamMetrics? ParseStreamMetrics(string output)
    {
        Match match = Regex.Match(
            output,
            @"(?<actual>\d+(?:\.\d+)?)/(?<target>\d+)\s*fps,\s*"
                + @"(?<bitrate>\d+(?:\.\d+)?)\s*Mbps",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success
            || !double.TryParse(
                match.Groups["actual"].Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double actualFps)
            || !int.TryParse(
                match.Groups["target"].Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int targetFps)
            || !double.TryParse(
                match.Groups["bitrate"].Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double bitrateMbps))
        {
            return null;
        }
        double? latencyMs = ParseOptionalMetric(
            output,
            @"\bready\s+(?<value>\d+(?:\.\d+)?)\s*ms");
        double? jitterP95Ms = ParseOptionalMetric(
            output,
            @"\bjitter\s+P95\s+(?<value>\d+(?:\.\d+)?)\s*ms");
        double? assemblyP95Ms = ParseOptionalMetric(
            output,
            @"\bassembly\s+P95\s+(?<value>\d+(?:\.\d+)?)\s*ms");
        bool hasNetworkMetrics =
            latencyMs != null
            || jitterP95Ms != null
            || assemblyP95Ms != null;
        long recoveredFragments = ParseOptionalCount(
            output,
            @"\brecovered\s+(?<value>\d+)");
        long droppedFrames = ParseOptionalCount(
            output,
            @"\bdropped\s+(?<value>\d+)");
        return new StreamMetrics(
            actualFps,
            targetFps,
            bitrateMbps,
            latencyMs,
            jitterP95Ms,
            assemblyP95Ms,
            recoveredFragments,
            droppedFrames,
            hasNetworkMetrics);
    }

    private static double? ParseOptionalMetric(
        string output,
        string pattern)
    {
        Match match = Regex.Match(
            output,
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success
            && double.TryParse(
                match.Groups["value"].Value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double value)
                    ? value
                    : null;
    }

    private static long ParseOptionalCount(
        string output,
        string pattern)
    {
        Match match = Regex.Match(
            output,
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success
            && long.TryParse(
                match.Groups["value"].Value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long value)
                    ? value
                    : 0;
    }

    private static string FormatOptionalMetric(
        double? value,
        string format)
    {
        return value?.ToString(
            format,
            CultureInfo.InvariantCulture)
            ?? "—";
    }

    private static string FormatStreamMetricsToolTip(
        string state,
        StreamMetrics metrics)
    {
        var details = new List<string>
        {
            LocalizationManager.Text("幀率", "FPS")
                + " "
                + metrics.ActualFps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture)
                + "/"
                + metrics.TargetFps.ToString(
                    CultureInfo.InvariantCulture)
                + " fps",
            LocalizationManager.Text("位元率", "Bitrate")
                + " "
                + metrics.BitrateMbps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture)
                + " Mbps",
        };
        if (metrics.HasNetworkMetrics)
        {
            details.Add(
                LocalizationManager.Text("延遲", "Latency")
                    + " "
                    + FormatOptionalMetric(
                        metrics.NetworkLatencyMs,
                        "F1")
                    + " ms");
            details.Add(
                LocalizationManager.Text("抖動 P95", "Jitter P95")
                    + " "
                    + FormatOptionalMetric(
                        metrics.JitterP95Ms,
                        "F2")
                    + " ms");
            details.Add(
                LocalizationManager.Text("組幀 P95", "Frame P95")
                    + " "
                    + FormatOptionalMetric(
                        metrics.AssemblyP95Ms,
                        "F2")
                    + " ms");
            details.Add(
                LocalizationManager.Text("修復", "Recovered")
                    + " "
                    + metrics.RecoveredFragments.ToString(
                        CultureInfo.InvariantCulture)
                    + " "
                    + LocalizationManager.Text("片段", "fragments"));
            details.Add(
                LocalizationManager.Text("遺失", "Dropped")
                    + " "
                    + metrics.DroppedFrames.ToString(
                        CultureInfo.InvariantCulture)
                    + " "
                    + LocalizationManager.Text("幀", "frames"));
        }
        return state + "\n" + string.Join(" · ", details);
    }

    private void DisplayMenuButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button button
            || button.ContextMenu is not ContextMenu menu)
        {
            return;
        }
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives
            .PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void RemoveDisplayButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_busy)
        {
            return;
        }
        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            await RunTouchpadActionAsync(async () =>
            {
                _touchpadPreference = ReadTouchpadSettingsPanel() with
                {
                    Added = false,
                };
                _touchpadSettingsStore.Save(_touchpadPreference);
                await StopStreamingAsync(TouchpadSessionKey);
                CloseSettingsPanel();
                UpdateTouchpadCard();
            });
            return;
        }
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        string selectedDeviceName = _settingsDisplayDeviceName;
        if (_displayController == null
            || !_ownedMonitorIndices.TryGetValue(
                selectedDeviceName,
                out int monitorIndex)
            || FindOwnedDisplay(displays, monitorIndex) == null)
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
                        monitorIndex);
            CaptureDisplaySettings(selectedDeviceName);
            await StopStreamingAsync(selectedDeviceName);
            _displayController.RemoveMonitor(monitorIndex);
            _ownedMonitorIndices.Remove(selectedDeviceName);
            _ownedMonitorDevicePaths.Remove(monitorIndex);
            _preferences.Remove(selectedDeviceName);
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
            await RefreshNetworkDeviceStatusAsync();
            IReadOnlyList<NetworkDeviceInfo> networkDevices =
                GetCachedNetworkDevices(DateTime.UtcNow);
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
            networkDevices =
                GetCachedNetworkDevices(DateTime.UtcNow);
            devices = await PopulatePhysicalDeviceIdsAsync(
                adb,
                devices,
                networkDevices);
            devices = devices
                .Concat(networkDevices.Select(device =>
                    CreateNetworkDevice(device)))
                .Select(device =>
                {
                    string deviceKey =
                        GetDeviceAssignmentKey(device);
                    bool locallyStreaming =
                        _streamProcesses.Values.Any(state =>
                            state.IsRunning
                            && state.DeviceAssignmentKey.Equals(
                                deviceKey,
                                StringComparison.OrdinalIgnoreCase));
                    return locallyStreaming
                        ? device with
                        {
                            IsStreaming = true,
                        }
                        : device;
                })
                .ToArray();
            devices = NormalizePhysicalDeviceNames(devices);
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
            _deviceStatus = devices.Length > 0
                ? DeviceStatusKind.Connected
                : unauthorized
                    ? DeviceStatusKind.Unauthorized
                    : reconnecting
                        ? DeviceStatusKind.Reconnecting
                        : DeviceStatusKind.Waiting;
            UpdateDeviceStatus();

            foreach (string key in _preferences.Keys.ToArray())
            {
                DisplayPreference preference = _preferences[key];
                if (string.IsNullOrWhiteSpace(
                        preference.DeviceSerial))
                {
                    continue;
                }
                _preferences[key] =
                    ClampPreferenceRefreshRate(preference);
            }
            if (changed && _settingsDisplayDeviceName != null)
            {
                IReadOnlyList<DisplayInfo> activeDisplays =
                    _layout.GetActiveDisplays();
                RebindOwnedDisplays(activeDisplays);
                _displays = activeDisplays;
                DisplayInfo? display = null;
                if (_settingsDisplayDeviceName != null
                    && _ownedMonitorIndices.TryGetValue(
                        _settingsDisplayDeviceName,
                        out int monitorIndex))
                {
                    display = FindOwnedDisplay(
                        activeDisplays,
                        monitorIndex);
                }
                if (display == null)
                {
                    CloseSettingsPanel();
                }
                else
                {
                    DisplayPreference preference =
                        EnsurePreference(display);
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
                    string previousSelectedSerial = preferredSerial;
                    _updatingSettings = true;
                    try
                    {
                        PopulateDeviceChoices(preferredSerial);
                        AdbDeviceInfo? selectedDevice =
                            DeviceComboBox.SelectedItem
                                as AdbDeviceInfo;
                        if (selectedDevice != null)
                        {
                            bool selectedDeviceChanged =
                                !string.Equals(
                                    previousSelectedSerial,
                                    selectedDevice.Serial,
                                    StringComparison.OrdinalIgnoreCase);
                            bool resetNativeResolution =
                                selectedDeviceChanged
                                && (selectedResolution?.IsNative == true
                                    || preference.IsNative);
                            PopulateResolutionChoices(
                                display,
                                preference,
                                resetNativeResolution
                                    ? null
                                    : selectedResolution);
                            PopulateFpsChoices(
                                selectedDeviceChanged
                                    ? GetPreferredDeviceRefreshRate(
                                        selectedDevice,
                                        preference.Fps)
                                    : selectedFps);
                        }
                    }
                    finally
                    {
                        _updatingSettings = false;
                    }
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
            _deviceStatus = DeviceStatusKind.IncompleteInstallation;
            UpdateDeviceStatus();
        }
        catch (Exception)
        {
            _deviceStatus = _adbDevices.Count > 0
                ? DeviceStatusKind.Reconfirming
                : DeviceStatusKind.Recovering;
            UpdateDeviceStatus();
        }
        finally
        {
            _refreshingDevices = false;
        }
    }

    private async Task RefreshNetworkDeviceStatusAsync()
    {
        if (_refreshingNetworkStatus || _closing)
        {
            return;
        }
        _refreshingNetworkStatus = true;
        try
        {
            IReadOnlyList<NetworkDeviceInfo> discovered =
                await NetworkDeviceDiscovery.DiscoverAsync(
                    TimeSpan.FromMilliseconds(700),
                    CancellationToken.None);
            DateTime now = DateTime.UtcNow;
            UpdateNetworkDeviceCache(discovered, now);
            ApplyCachedNetworkDevices(now);
        }
        catch (Exception)
        {
            ApplyCachedNetworkDevices(DateTime.UtcNow);
        }
        finally
        {
            _refreshingNetworkStatus = false;
        }
    }

    private void UpdateNetworkDeviceCache(
        IReadOnlyList<NetworkDeviceInfo> devices,
        DateTime observedAt)
    {
        var observedDeviceIds = new HashSet<string>(
            devices.Select(device => device.DeviceId),
            StringComparer.OrdinalIgnoreCase);
        foreach (NetworkDeviceInfo device in devices)
        {
            _networkDeviceCache[device.DeviceId] =
                new NetworkDeviceSnapshot(device, observedAt);
        }
        foreach (string deviceId in _networkDeviceCache.Keys.ToArray())
        {
            NetworkDeviceSnapshot snapshot =
                _networkDeviceCache[deviceId];
            if (!observedDeviceIds.Contains(deviceId)
                && snapshot.Device.IsStreaming)
            {
                _networkDeviceCache[deviceId] = snapshot with
                {
                    Device = snapshot.Device with
                    {
                        IsStreaming = false,
                    },
                };
            }
        }
        foreach (string deviceId in _networkDeviceCache
                     .Where(entry =>
                         observedAt - entry.Value.LastSeen
                             > TimeSpan.FromSeconds(15))
                     .Select(entry => entry.Key)
                     .ToArray())
        {
            _networkDeviceCache.Remove(deviceId);
        }
    }

    private NetworkDeviceInfo[] GetCachedNetworkDevices(DateTime now)
    {
        UpdateNetworkDeviceCache(
            Array.Empty<NetworkDeviceInfo>(),
            now);
        return _networkDeviceCache.Values
            .Select(snapshot => snapshot.Device)
            .OrderBy(
                device => device.DeviceName,
                StringComparer.CurrentCulture)
            .ThenBy(
                device => device.DeviceId,
                StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void ApplyCachedNetworkDevices(DateTime now)
    {
        NetworkDeviceInfo[] networkDevices =
            GetCachedNetworkDevices(now);
        var remoteStreamingKeys = new HashSet<string>(
            networkDevices
                .Where(device => device.IsStreaming)
                .Select(device =>
                    CreatePhysicalDeviceKey(device.DeviceId)),
            StringComparer.OrdinalIgnoreCase);
        var localStreamingKeys = new HashSet<string>(
            _streamProcesses.Values
                .Where(state => state.IsRunning)
                .Select(state => state.DeviceAssignmentKey),
            StringComparer.OrdinalIgnoreCase);

        AdbDeviceInfo[] devices = _adbDevices
            .Where(device => device.IsUsb)
            .Concat(networkDevices.Select(CreateNetworkDevice))
            .Select(device =>
            {
                string deviceKey = GetDeviceAssignmentKey(device);
                return device with
                {
                    IsStreaming =
                        remoteStreamingKeys.Contains(deviceKey)
                        || localStreamingKeys.Contains(deviceKey),
                };
            })
            .ToArray();
        devices = NormalizePhysicalDeviceNames(devices);
        if (_adbDevices.SequenceEqual(devices))
        {
            return;
        }

        _adbDevices = devices;
        if (devices.Length > 0)
        {
            _deviceStatus = DeviceStatusKind.Connected;
            UpdateDeviceStatus();
        }
        RefreshOpenDeviceChoices();
        UpdateActionStates();
    }

    private static AdbDeviceInfo CreateNetworkDevice(
        NetworkDeviceInfo device)
    {
        return new AdbDeviceInfo(
            $"network:{device.DeviceId}",
            device.DeviceName,
            device.NativeWidth,
            device.NativeHeight,
            device.PhysicalWidthMm,
            device.PhysicalHeightMm,
            device.MaximumRefreshRate,
            DeviceTransport.Network,
            device.Address,
            device.ControlPort,
            device.DeviceId,
            device.AppVersionCode,
            device.AppVersionName,
            device.NetworkUpdateVersion,
            device.IsStreaming);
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
                        PhysicalDeviceId =
                            cached.PhysicalDeviceId,
                    };
                }
                return await ReadDisplayMetricsAsync(
                    adb,
                    device);
            })
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private async Task<AdbDeviceInfo[]>
        PopulatePhysicalDeviceIdsAsync(
            string adb,
            IReadOnlyList<AdbDeviceInfo> usbDevices,
            IReadOnlyList<NetworkDeviceInfo> networkDevices)
    {
        Task<AdbDeviceInfo>[] tasks = usbDevices
            .Select(async device =>
            {
                string rememberedDeviceId =
                    _pairingStore.Find(device.Serial)?.DeviceId
                    ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(rememberedDeviceId))
                {
                    return device with
                    {
                        PhysicalDeviceId = rememberedDeviceId,
                    };
                }
                if (networkDevices.Count == 0)
                {
                    return device;
                }

                IReadOnlySet<string> addresses =
                    await ReadDeviceIpv4AddressesAsync(
                        adb,
                        device.Serial);
                NetworkDeviceInfo? matchingDevice =
                    networkDevices.FirstOrDefault(candidate =>
                        addresses.Contains(candidate.Address));
                return matchingDevice == null
                    ? device
                    : device with
                    {
                        PhysicalDeviceId = matchingDevice.DeviceId,
                    };
            })
            .ToArray();
        return await Task.WhenAll(tasks);
    }

    private AdbDeviceInfo[] NormalizePhysicalDeviceNames(
        IReadOnlyList<AdbDeviceInfo> devices)
    {
        var names = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (IGrouping<string, AdbDeviceInfo> group in
                 devices.GroupBy(
                     GetDeviceAssignmentKey,
                     StringComparer.OrdinalIgnoreCase))
        {
            AdbDeviceInfo[] connections = group.ToArray();
            string name = connections
                .FirstOrDefault(device => !device.IsUsb)
                ?.Model
                ?? string.Empty;
            TrustedAndroidDevice? remembered = connections
                .Select(device => _pairingStore.Find(device.Serial))
                .FirstOrDefault(device => device != null);
            string physicalDeviceId = connections
                .Select(device => device.PhysicalDeviceId)
                .FirstOrDefault(deviceId =>
                    !string.IsNullOrWhiteSpace(deviceId))
                ?? string.Empty;
            remembered ??= string.IsNullOrWhiteSpace(physicalDeviceId)
                ? null
                : _pairingStore.FindByDeviceId(physicalDeviceId);
            if (string.IsNullOrWhiteSpace(name))
            {
                name = remembered?.DeviceName ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                name = connections[0].Model;
            }
            names[group.Key] = name;
        }
        return devices
            .Select(device => device with
            {
                Model = names[GetDeviceAssignmentKey(device)],
                IsStreaming = devices
                    .Where(candidate =>
                        GetDeviceAssignmentKey(candidate).Equals(
                            GetDeviceAssignmentKey(device),
                            StringComparison.OrdinalIgnoreCase))
                    .Any(candidate => candidate.IsStreaming),
            })
            .ToArray();
    }

    private void SetDeviceStreamingState(
        string deviceKey,
        bool isStreaming)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return;
        }

        _adbDevices = _adbDevices
            .Select(device =>
                GetDeviceAssignmentKey(device).Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase)
                    ? device with
                    {
                        IsStreaming = isStreaming,
                    }
                    : device)
            .ToArray();

        foreach (string deviceId in _networkDeviceCache.Keys.ToArray())
        {
            NetworkDeviceSnapshot snapshot =
                _networkDeviceCache[deviceId];
            if (!CreatePhysicalDeviceKey(deviceId).Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            _networkDeviceCache[deviceId] = snapshot with
            {
                Device = snapshot.Device with
                {
                    IsStreaming = isStreaming,
                },
            };
        }

        RefreshOpenDeviceChoices();
    }

    private void RefreshOpenDeviceChoices()
    {
        if (_settingsDisplayDeviceName == null)
        {
            return;
        }
        string preferredSerial =
            (DeviceComboBox.SelectedItem as AdbDeviceInfo)?.Serial
            ?? _preferences.GetValueOrDefault(
                _settingsDisplayDeviceName)?.DeviceSerial
            ?? string.Empty;
        _updatingSettings = true;
        try
        {
            PopulateDeviceChoices(preferredSerial);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private static async Task<IReadOnlySet<string>>
        ReadDeviceIpv4AddressesAsync(
            string adb,
            string serial)
    {
        var addresses = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        try
        {
            var adbClient = new AdbClient(adb, serial);
            AdbCommandResult result =
                await adbClient.ExecuteDeviceAsync(
                    TimeSpan.FromSeconds(6),
                    allowDaemonRestart: false,
                    CancellationToken.None,
                    "shell",
                    "ip",
                    "-o",
                    "-4",
                    "addr",
                    "show");
            if (!result.Succeeded)
            {
                return addresses;
            }
            foreach (Match match in Regex.Matches(
                         result.Output,
                         @"\binet\s+((?:\d{1,3}\.){3}\d{1,3})/",
                         RegexOptions.IgnoreCase
                             | RegexOptions.CultureInvariant))
            {
                addresses.Add(match.Groups[1].Value);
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
        return addresses;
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
            int? excludedMonitorIndex = null)
    {
        IReadOnlyList<DisplayInfo> displays =
            _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        var snapshots = new List<OwnedDisplaySnapshot>();
        foreach (KeyValuePair<string, int> owned in
                  _ownedMonitorIndices)
        {
            if (owned.Value == excludedMonitorIndex)
            {
                continue;
            }
            DisplayInfo? display = FindOwnedDisplay(
                displays,
                owned.Value);
            if (display == null)
            {
                continue;
            }
            CaptureDisplaySettings(display, owned.Value);
            SavedDisplaySettings? settings =
                _displaySettingsStore.Find(owned.Value);
            if (settings != null)
            {
                snapshots.Add(
                    new OwnedDisplaySnapshot(
                        owned.Value,
                        display.MonitorDevicePath,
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
                display.IsScreenBridge
                && display.MonitorDevicePath.Equals(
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
        if (!IsOwnedDisplay(current, out _))
        {
            throw new InvalidOperationException(
                "Windows 將虛擬螢幕名稱重新指派給其他顯示器，"
                    + "已停止還原以保護實體螢幕設定。");
        }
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
                    Codec = NormalizeCodec(saved.Codec),
                    IsNative = saved.IsNative,
                    TouchEnabled = saved.TouchEnabled,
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
            saved.IsNative,
            saved.TouchEnabled,
            NormalizeCodec(saved.Codec));
    }

    private SavedDisplaySettings AdaptSavedSettingsToDevice(
        SavedDisplaySettings saved,
        AdbDeviceInfo? device)
    {
        SavedDisplaySettings adapted = saved.Clone();
        if (device == null)
        {
            adapted.DeviceSerial = string.Empty;
            return adapted;
        }

        adapted.DeviceSerial = device.Serial;
        adapted.RefreshRate = GetPreferredDeviceRefreshRate(
            device,
            saved.RefreshRate);
        bool landscape = saved.Width >= saved.Height;
        if (device.HasNativeResolution)
        {
            int longer = Math.Max(
                device.NativeWidth,
                device.NativeHeight);
            int shorter = Math.Min(
                device.NativeWidth,
                device.NativeHeight);
            adapted.NativeWidth = device.NativeWidth;
            adapted.NativeHeight = device.NativeHeight;
            if (saved.IsNative)
            {
                adapted.Width = landscape ? longer : shorter;
                adapted.Height = landscape ? shorter : longer;
            }
        }
        else
        {
            adapted.NativeWidth = 0;
            adapted.NativeHeight = 0;
            if (saved.IsNative)
            {
                adapted.Width = landscape ? 1920 : 1080;
                adapted.Height = landscape ? 1080 : 1920;
                adapted.IsNative = false;
            }
        }

        adapted.PhysicalWidthMm = device.HasPhysicalSize
            ? device.PhysicalWidthMm
            : 0;
        adapted.PhysicalHeightMm = device.HasPhysicalSize
            ? device.PhysicalHeightMm
            : 0;
        (
            adapted.PhysicalWidthMm,
            adapted.PhysicalHeightMm) = OrientPhysicalSize(
                adapted.PhysicalWidthMm,
                adapted.PhysicalHeightMm,
                adapted.Width,
                adapted.Height);
        return adapted;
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
            DisplayInfo? display = FindOwnedDisplay(
                displays,
                owned.Value);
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
        IReadOnlyList<DisplayInfo> displays = _layout.GetActiveDisplays();
        RebindOwnedDisplays(displays);
        DisplayInfo? display = FindOwnedDisplay(
            displays,
            monitorIndex);
        if (display != null)
        {
            CaptureDisplaySettings(display, monitorIndex);
        }
    }

    private void CaptureDisplaySettings(
        DisplayInfo display,
        int monitorIndex)
    {
        if (!display.IsScreenBridge
            || !_ownedMonitorDevicePaths.TryGetValue(
                monitorIndex,
                out string? ownedMonitorDevicePath)
            || string.IsNullOrWhiteSpace(ownedMonitorDevicePath)
            || !display.MonitorDevicePath.Equals(
                ownedMonitorDevicePath,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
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
                    NormalizeCodec(preference.Codec),
                    preference.DeviceSerial,
                    preference.IsNative,
                    preference.TouchEnabled,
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
        var assignedDeviceKeys = new HashSet<string>(
            _preferences.Values
                .Where(preference =>
                    !string.IsNullOrWhiteSpace(
                        preference.DeviceSerial))
                .Select(preference =>
                    GetDeviceAssignmentKey(
                        preference.DeviceSerial)),
            StringComparer.OrdinalIgnoreCase);
        string serial = _adbDevices.FirstOrDefault(device =>
                !assignedDeviceKeys.Contains(
                    GetDeviceAssignmentKey(device)))?.Serial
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
        return FindOtherDisplayAssignedToDeviceKey(
            displayDeviceName,
            GetDeviceAssignmentKey(deviceSerial));
    }

    private string? FindOtherDisplayAssignedToDeviceKey(
        string displayDeviceName,
        string deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return null;
        }
        foreach (StreamProcessState state in _streamProcesses.Values)
        {
            if (state.IsRunning
                && !state.DisplayDeviceName.Equals(
                    displayDeviceName,
                    StringComparison.OrdinalIgnoreCase)
                && state.DeviceAssignmentKey.Equals(
                    deviceKey,
                    StringComparison.OrdinalIgnoreCase))
            {
                return state.DisplayDeviceName;
            }
        }
        return null;
    }

    private void EnsureDeviceAssignmentAvailable(
        string displayDeviceName,
        string deviceSerial)
    {
        EnsureDeviceAssignmentKeyAvailable(
            displayDeviceName,
            GetDeviceAssignmentKey(deviceSerial));
    }

    private void EnsureDeviceAssignmentKeyAvailable(
        string displayDeviceName,
        string deviceKey)
    {
        bool assignedLocally = _streamProcesses.Values.Any(state =>
            state.IsRunning
            && state.DeviceAssignmentKey.Equals(
                deviceKey,
                StringComparison.OrdinalIgnoreCase));
        bool reportedStreaming = _adbDevices.Any(device =>
            device.IsStreaming
            && GetDeviceAssignmentKey(device).Equals(
                deviceKey,
                StringComparison.OrdinalIgnoreCase));
        if (reportedStreaming && !assignedLocally)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "這個 Android 裝置目前正在其他電腦上串流。",
                    "This Android device is currently streaming "
                        + "to another computer."));
        }

        string? assignedDisplay =
            FindOtherDisplayAssignedToDeviceKey(
                displayDeviceName,
                deviceKey);
        if (assignedDisplay != null)
        {
            throw new InvalidOperationException(
                $"選取的 Android 裝置已指定給 {assignedDisplay}。"
                + "每個虛擬螢幕必須使用不同的 Android 裝置。");
        }
    }

    private string GetDeviceAssignmentKey(string deviceSerial)
    {
        if (string.IsNullOrWhiteSpace(deviceSerial))
        {
            return string.Empty;
        }
        AdbDeviceInfo? device = _adbDevices.FirstOrDefault(candidate =>
            candidate.Serial.Equals(
                deviceSerial,
                StringComparison.OrdinalIgnoreCase));
        if (device != null)
        {
            return GetDeviceAssignmentKey(device);
        }

        TrustedAndroidDevice? remembered = _pairingStore.Find(deviceSerial);
        if (!string.IsNullOrWhiteSpace(remembered?.DeviceId))
        {
            return CreatePhysicalDeviceKey(remembered.DeviceId);
        }
        const string networkPrefix = "network:";
        if (deviceSerial.StartsWith(
                networkPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return CreatePhysicalDeviceKey(
                deviceSerial[networkPrefix.Length..]);
        }
        return $"connection:{deviceSerial}";
    }

    private string GetDeviceAssignmentKey(AdbDeviceInfo device)
    {
        string physicalDeviceId = device.PhysicalDeviceId;
        if (string.IsNullOrWhiteSpace(physicalDeviceId))
        {
            physicalDeviceId =
                _pairingStore.Find(device.Serial)?.DeviceId
                ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(physicalDeviceId)
            && !device.IsUsb
            && device.Serial.StartsWith(
                "network:",
                StringComparison.OrdinalIgnoreCase))
        {
            physicalDeviceId = device.Serial["network:".Length..];
        }
        return string.IsNullOrWhiteSpace(physicalDeviceId)
            ? $"connection:{device.Serial}"
            : CreatePhysicalDeviceKey(physicalDeviceId);
    }

    private static string CreatePhysicalDeviceKey(string deviceId)
    {
        return $"device:{deviceId}";
    }

    private int AllocateAdbPort()
    {
        const int firstStreamPort = 27183;
        var usedPorts = new HashSet<int>(
            _streamProcesses.Values
                .Where(state => state.IsRunning)
                .Select(state => state.AdbPort));
        for (int offset = 0;
             offset <= VirtualDisplayController.MaximumMonitors;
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
        bool allAccessorySlotsUsed =
            reachedLimit && _touchpadPreference.Added;
        AddDisplayButton.IsEnabled =
            !_busy && !allAccessorySlotsUsed;
        AddDisplayButton.ToolTip = allAccessorySlotsUsed
            ? LocalizationManager.Text(
                "已新增所有可用項目",
                "All available items have been added")
            : LocalizationManager.Text(
                "新增螢幕或觸控板",
                "Add a display or touchpad");
        TouchpadCardButton.IsEnabled = !_busy;

        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            bool touchpadActive = HasActiveStream(TouchpadSessionKey);
            ApplySettingsButton.IsEnabled = !_busy;
            StreamButton.IsEnabled = !_busy
                && (TouchpadDeviceComboBox.SelectedItem
                        is TouchpadDeviceChoice choice
                    && choice.IsSelectable
                    || touchpadActive);
            RemoveDisplayMenuItem.IsEnabled = !_busy;
            StreamButton.Content = touchpadActive
                ? LocalizationManager.Text("停止觸控板", "Stop touchpad")
                : LocalizationManager.Text("開始使用觸控板", "Start touchpad");
            StreamButton.Style = (Style)FindResource(
                touchpadActive ? "StreamingButton" : "AccentButton");
            return;
        }

        bool settingsOpen =
            _settingsDisplayDeviceName != null
            && SettingsPanel.Visibility == Visibility.Visible;
        bool selectedDisplayOwned =
            settingsOpen
            && _displays.FirstOrDefault(display =>
                display.DeviceName.Equals(
                    _settingsDisplayDeviceName,
                    StringComparison.OrdinalIgnoreCase))
                is DisplayInfo selectedDisplay
            && IsOwnedDisplay(selectedDisplay, out _);
        bool selectedStreamActive =
            selectedDisplayOwned
            && HasActiveStream(_settingsDisplayDeviceName!);
        ApplySettingsButton.IsEnabled =
            selectedDisplayOwned && !_busy;
        StreamButton.IsEnabled =
            selectedDisplayOwned
            && !_busy
            && (DeviceComboBox.SelectedItem is AdbDeviceInfo
                || selectedStreamActive);
        RemoveDisplayMenuItem.IsEnabled =
            selectedDisplayOwned
            && !_busy
            && _ownedMonitorIndices.ContainsKey(
                _settingsDisplayDeviceName!);
        StreamButton.Content =
            selectedStreamActive
                ? LocalizationManager.Text(
                    "停止串流",
                    "Stop streaming")
                : LocalizationManager.Text(
                    "開始串流",
                    "Start streaming");
        StreamButton.Style = (Style)FindResource(
            selectedStreamActive
                ? "StreamingButton"
                : "AccentButton");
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
        _networkStatusRefreshTimer.Stop();
        StreamProcessState[] activeStreams =
            _streamProcesses.Values.ToArray();
        foreach (StreamProcessState state in activeStreams)
        {
            SignalHostProcessStop(state.Process);
        }
        DateTime shutdownDeadline =
            DateTime.UtcNow.AddMilliseconds(1500);
        foreach (StreamProcessState state in activeStreams)
        {
            try
            {
                TimeSpan remaining = shutdownDeadline - DateTime.UtcNow;
                if (!state.Process.HasExited
                    && (remaining <= TimeSpan.Zero
                        || !state.Process.WaitForExit(
                            (int)remaining.TotalMilliseconds)))
                {
                    state.Process.Kill(entireProcessTree: true);
                    state.Process.WaitForExit(500);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
            finally
            {
                state.Process.Dispose();
            }
        }
        _streamProcesses.Clear();
        _hostProcessJob.Dispose();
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
        if (controller.DriverVersion.Major
            < VirtualDisplayController.MinimumSupportedDriverMajorVersion)
        {
            Version version = controller.DriverVersion;
            controller.Dispose();
            throw new InvalidOperationException(
                $"目前安裝的 ScreenBridge 驅動為 {version}，"
                + $"需要 "
                + $"{VirtualDisplayController.MinimumSupportedDriverMajorVersion}.0 "
                + "以上、支援安全裝置切換還原的驅動。"
                + "請重新執行最新版 ScreenBridge 安裝程式。");
        }
        return controller;
    }

    private static string NormalizeCodec(string? codec)
    {
        return codec?.Equals(
                "hevc",
                StringComparison.OrdinalIgnoreCase) == true
            ? "hevc"
            : "h264";
    }

    private sealed record CodecChoice(
        string Id,
        string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private sealed record DisplayPreference(
        int Width,
        int Height,
        int Fps,
        int BitrateMbps,
        string DeviceSerial,
        bool IsNative = false,
        bool TouchEnabled = true,
        string Codec = "h264");

    private sealed record OwnedDisplaySnapshot(
        int MonitorIndex,
        string MonitorDevicePath,
        SavedDisplaySettings Settings);

    private sealed record MonitorReplacementProfile(
        int NativeWidth,
        int NativeHeight,
        int PhysicalWidthMm,
        int PhysicalHeightMm);

    private sealed record NetworkDeviceSnapshot(
        NetworkDeviceInfo Device,
        DateTime LastSeen);

    private sealed class StreamProcessState
    {
        internal StreamProcessState(
            string displayDeviceName,
            string deviceDisplayName,
            string deviceSerial,
            string deviceAssignmentKey,
            int adbPort,
            DeviceTransport transport,
            Process process)
        {
            DisplayDeviceName = displayDeviceName;
            DeviceDisplayName = deviceDisplayName;
            DeviceSerial = deviceSerial;
            DeviceAssignmentKey = deviceAssignmentKey;
            AdbPort = adbPort;
            Transport = transport;
            Process = process;
        }

        internal string DisplayDeviceName { get; private set; }
        internal string DeviceDisplayName { get; }
        internal string DeviceSerial { get; }
        internal string DeviceAssignmentKey { get; }
        internal int AdbPort { get; }
        internal DeviceTransport Transport { get; }
        internal Process Process { get; }
        internal string? FailureStatus { get; set; }
        internal string? FailureDetail { get; set; }
        internal bool IsReady { get; set; }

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

    private sealed record StreamMetrics(
        double ActualFps,
        int TargetFps,
        double BitrateMbps,
        double? NetworkLatencyMs,
        double? JitterP95Ms,
        double? AssemblyP95Ms,
        long RecoveredFragments,
        long DroppedFrames,
        bool HasNetworkMetrics);

    private enum DeviceTransport
    {
        Usb,
        Network,
    }

    private sealed record AdbDeviceInfo(
        string Serial,
        string Model,
        int NativeWidth = 0,
        int NativeHeight = 0,
        int PhysicalWidthMm = 0,
        int PhysicalHeightMm = 0,
        int MaximumRefreshRate = 0,
        DeviceTransport Transport = DeviceTransport.Usb,
        string NetworkAddress = "",
        int NetworkPort = 0,
        string PhysicalDeviceId = "",
        int AppVersionCode = 0,
        string AppVersionName = "",
        int NetworkUpdateVersion = 0,
        bool IsStreaming = false,
        bool IsSelectable = true)
    {
        internal string DisplayName => Transport == DeviceTransport.Usb
            ? $"{Model} · USB"
            : $"{Model} · Wi-Fi";
        internal bool IsUsb => Transport == DeviceTransport.Usb;
        internal string TransportDetail => IsUsb
            ? string.Empty
            : NetworkAddress;
        internal bool HasNativeResolution =>
            NativeWidth > 0 && NativeHeight > 0;
        internal bool HasPhysicalSize =>
            PhysicalWidthMm > 0 && PhysicalHeightMm > 0;
        internal bool HasMaximumRefreshRate =>
            MaximumRefreshRate > 0;
        internal bool RequiresUpdate =>
            !IsUsb
            && AppVersionCode
                < AndroidPairingService.PackagedVersionCode;
        internal bool SupportsNetworkUpdate =>
            !IsUsb && NetworkUpdateVersion >= 1;

        public override string ToString()
        {
            return Transport == DeviceTransport.Usb
                ? $"{Model} · USB"
                : $"{Model} · Wi-Fi · {NetworkAddress}";
        }
    }
}

internal static class ToolLocator
{
    internal static string ApplicationRoot => AppContext.BaseDirectory;

    internal static string FindHost()
    {
        return RequiredFile(
            Path.Combine("host", "ScreenBridge.Host.exe"));
    }

    internal static string FindCapture()
    {
        return RequiredFile(
            Path.Combine("host", "ScreenBridge.Capture.exe"));
    }

    internal static string FindDisplayAgent()
    {
        return RequiredFile(
            Path.Combine(
                "display-agent",
                "ScreenBridge.DisplayAgent.exe"));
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
