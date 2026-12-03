using System.Windows.Resources;
using System.Windows.Threading;
using DrawingIcon = System.Drawing.Icon;
using Ellipse = System.Windows.Shapes.Ellipse;
using FormsContextMenuStrip = System.Windows.Forms.ContextMenuStrip;
using FormsNotifyIcon = System.Windows.Forms.NotifyIcon;
using FormsToolStripMenuItem = System.Windows.Forms.ToolStripMenuItem;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfPoint = System.Windows.Point;

namespace Secondo.App;

public partial class MainWindow : Window
{
    // The tally: grey idle, amber connecting, green live, red failed.
    private static readonly SolidColorBrush ConnectedBrush =
        new(Color.FromRgb(0x4C, 0xC3, 0x8A));
    private static readonly SolidColorBrush StatusIdleBrush =
        new(Color.FromRgb(0x85, 0x85, 0x8B));
    private static readonly SolidColorBrush StatusErrorBrush =
        new(Color.FromRgb(0xE5, 0x48, 0x4D));
    private static readonly SolidColorBrush WaitingBrush =
        new(Color.FromRgb(0xF2, 0xA9, 0x3B));
    // Screens and mode cards share one surface; only selection takes the accent.
    private static readonly SolidColorBrush PhysicalDisplayBrush =
        new(Color.FromRgb(0x19, 0x19, 0x1B));
    private static readonly SolidColorBrush SecondoDisplayBrush =
        PhysicalDisplayBrush;
    private static readonly SolidColorBrush SelectedDisplayBrush =
        PhysicalDisplayBrush;
    private static readonly SolidColorBrush PhysicalBorderBrush =
        new(Color.FromRgb(0x2C, 0x2C, 0x2E));
    private static readonly SolidColorBrush SecondoBorderBrush =
        PhysicalBorderBrush;
    // Selection, so the accent; it borrowed the tally's amber while the two
    // were the same colour.
    private static readonly SolidColorBrush AccentBorderBrush =
        new(Color.FromRgb(0x2F, 0x92, 0x71));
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
    private const string TouchpadSessionKey = "secondo:touchpad";
    private const string MediaPanelSessionPrefix = "secondo:media-panel:";
    private const string VirtualDeckSessionKey = "secondo:virtual-deck";
    private static readonly TimeSpan UsbUpdateRetryInterval =
        TimeSpan.FromMinutes(5);

    private const int MaximumAutoStartFailures = 3;

    private readonly DisplayLayoutService _layout = new();
    private readonly PairingStore _pairingStore = new();
    private readonly DisplaySettingsStore _displaySettingsStore = new();
    private readonly TouchpadSettingsStore _touchpadSettingsStore = new();
    private readonly MediaPanelSettingsStore _mediaPanelSettingsStore = new();
    private readonly VirtualDeckSettingsStore _virtualDeckSettingsStore = new();
    private readonly ApplicationSettingsStore _applicationSettingsStore =
        new();
    private readonly HostProcessJob _hostProcessJob = new();
    private ApplicationPreferences _applicationPreferences;
    private TouchpadPreference _touchpadPreference;
    private VirtualDeckPreference _virtualDeckPreference;
    private readonly List<MediaPanelPreference> _mediaPanelPreferences;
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
    private readonly Dictionary<string, DateTime> _nextUsbUpdateCheckUtc =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _mediaPanelCardButtons =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _mediaPanelsStoppedByUser =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _mediaPanelAutoStartFailures =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime>
        _nextMediaPanelAutoStartUtc =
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
    private string? _settingsMediaPanelId;
    private string? _mediaPanelDraftId;
    private bool _resolutionPortrait;
    private DeviceTransport _deviceTransport = DeviceTransport.Usb;

    // The touchpad and the deck choose a phone the same way the display
    // does, and each keeps its own side of that choice: a screen on Wi-Fi
    // while the touchpad stays on USB is an ordinary arrangement.
    private DeviceTransport _touchpadTransport = DeviceTransport.Usb;
    private DeviceTransport _virtualDeckTransport = DeviceTransport.Usb;
    private DeviceStatusKind _deviceStatus = DeviceStatusKind.Detecting;
    private bool _closing;
    private bool _trayHintShown;
    private bool _startingMediaPanel;
    private MediaLayout _mediaPanelLayout = new();

    /// <summary>
    /// Devices that answered an update offer with "I already have this".
    /// Believed over whatever discovery advertises for them.
    /// </summary>
    private readonly HashSet<string> _devicesKnownCurrent =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly MediaLibraryStore _mediaLibraryStore = new();

    private Border? _draggedCard;
    private DisplayInfo? _draggedDisplay;
    private WpfPoint _dragStartPointer;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _canvasScale = 1;
    private double _canvasOriginX;
    private double _canvasOriginY;
    private readonly bool _previewOnly;

    public MainWindow()
        : this(false)
    {
    }

    internal MainWindow(bool previewOnly)
    {
        _previewOnly = previewOnly;
        if (!previewOnly)
        {
            StopOrphanedHostProcesses();
        }
        _applicationPreferences = _applicationSettingsStore.Load();
        _touchpadPreference = _touchpadSettingsStore.Load();
        _virtualDeckPreference = _virtualDeckSettingsStore.Load();
        _mediaPanelPreferences = _mediaPanelSettingsStore.LoadAll().ToList();
        InitializeComponent();
        AppVersionText.Text = GetApplicationVersionLabel();
        UpdateTouchpadCard();
        UpdateMediaPanelCards();
        UpdateVirtualDeckCard();
        if (!previewOnly)
        {
            InitializeTrayIcon();
        }
        _deviceRefreshTimer.Tick += DeviceRefreshTimer_Tick;
        _networkStatusRefreshTimer.Tick +=
            NetworkStatusRefreshTimer_Tick;
    }

    private IReadOnlyList<DisplayInfo> CurrentDisplays() =>
        _previewOnly ? _displays : _layout.GetActiveDisplays();

    private static string GetApplicationVersionLabel()
    {
        return $"v{SecondoVersion.Current}";
    }

    private void InitializeTrayIcon()
    {
        StreamResourceInfo? resource = System.Windows.Application
            .GetResourceStream(new Uri(
                "Assets/Secondo.ico",
                UriKind.Relative));
        if (resource == null)
        {
            throw new InvalidOperationException(
                "找不到 Secondo Windows 圖示資源。");
        }

        using (Stream stream = resource.Stream)
        using (var sourceIcon = new DrawingIcon(stream))
        {
            _trayIconImage = (DrawingIcon)sourceIcon.Clone();
        }

        var openItem = new FormsToolStripMenuItem(
            LocalizationManager.Text(
                "開啟 Secondo",
                "Open Secondo"));
        openItem.Click += (_, _) =>
            Dispatcher.BeginInvoke(new Action(RestoreFromTray));
        var exitItem = new FormsToolStripMenuItem(
            LocalizationManager.Text(
                "結束 Secondo",
                "Exit Secondo"));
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
            Text = "Secondo",
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) =>
            Dispatcher.BeginInvoke(new Action(RestoreFromTray));
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this, roundCorners: false);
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
            "Secondo 仍在背景執行",
            "Secondo is still running");
        _trayIcon.BalloonTipText = LocalizationManager.Text(
            "雙擊右下角圖示可重新開啟；右鍵可完全結束。",
            "Double-click the tray icon to reopen Secondo, or right-click to exit.");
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
            await RestoreLastSessionsAsync();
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
        DiagnosticLog.Info(
            "SettingsSaved",
            "Application settings were saved.");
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
        UpdateMediaPanelCards();
        if (_settingsDisplayDeviceName != null)
        {
            PopulateSettingsPanel();
        }
        else if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            PopulateTouchpadSettingsPanel();
        }
        else if (_settingsMode == SettingsPanelMode.MediaPanel)
        {
            PopulateMediaPanelSettingsPanel();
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
            display.IsSecondo
            && display.MonitorDevicePath.Equals(
                monitorDevicePath,
                StringComparison.OrdinalIgnoreCase));
    }

    private bool IsOwnedDisplay(
        DisplayInfo display,
        out int monitorIndex)
    {
        if (!display.IsSecondo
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
                display.IsSecondo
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
            double emptyCanvasWidth =
                Math.Max(620, DisplayCanvas.ActualWidth);
            double emptyCanvasHeight =
                Math.Max(330, DisplayCanvas.ActualHeight);
            var icon = new TextBlock
            {
                Text = "\uE7F4",
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = TextScale.Title,
                Foreground = (Brush)FindResource("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var title = new TextBlock
            {
                Text = LocalizationManager.Text(
                    "還沒有可用的 Windows 顯示器",
                    "No Windows display is available"),
                Margin = new Thickness(0, 14, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)FindResource("TextBrush"),
                FontSize = TextScale.Subhead,
                FontWeight = FontWeights.SemiBold,
            };
            var add = new Button
            {
                Content = LocalizationManager.Text(
                    "新增螢幕",
                    "Add display"),
                Margin = new Thickness(0, 18, 0, 0),
                Padding = new Thickness(18, 9, 18, 9),
                HorizontalAlignment = HorizontalAlignment.Center,
                Style = (Style)FindResource("AccentButton"),
            };
            add.Click += AddDisplayButton_Click;
            var content = new StackPanel();
            content.Children.Add(icon);
            content.Children.Add(title);
            content.Children.Add(add);
            var empty = new Border
            {
                Width = Math.Min(430, emptyCanvasWidth - 48),
                Padding = new Thickness(28, 26, 28, 24),
                Background = (Brush)FindResource("CardBrush"),
                BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)FindResource("RadiusWindow"),
                Child = content,
            };
            empty.Measure(new Size(empty.Width, double.PositiveInfinity));
            Canvas.SetLeft(
                empty,
                (emptyCanvasWidth - empty.Width) / 2);
            Canvas.SetTop(
                empty,
                Math.Max(
                    36,
                    (emptyCanvasHeight - empty.DesiredSize.Height) / 2 - 20));
            DisplayCanvas.Children.Add(empty);
            TopologyStatusText.Text = string.Empty;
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

        // The upper bound stops one small display from being blown up to fill
        // the window, but 0.165 was far below that: a single 1920-wide monitor
        // fits at 0.55 and was drawn at a third of it, leaving the arrangement
        // — the whole point of this screen — as two small rectangles in a
        // mostly empty canvas.
        _canvasScale = Math.Clamp(_canvasScale, 0.035, 0.32);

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

        TopologyStatusText.Text = string.Empty;
    }

    private Border CreateMonitorCard(DisplayInfo display, int number)
    {
        // Card bounds and Canvas coordinates must use the same global scale.
        // Enlarging individual cards to a minimum size makes their visual
        // rectangles overlap even though the Windows topology does not.
        double width = Math.Max(1, display.Width * _canvasScale);
        double height = Math.Max(1, display.Height * _canvasScale);
        bool isOwnedSecondo =
            IsOwnedDisplay(display, out _);
        bool selected = isOwnedSecondo
            && display.DeviceName.Equals(
                _settingsDisplayDeviceName,
                StringComparison.OrdinalIgnoreCase);
        var card = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(10),
            Background = PhysicalDisplayBrush,
            BorderBrush = selected
                ? AccentBorderBrush
                : PhysicalBorderBrush,
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            Cursor = isOwnedSecondo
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
        if (isOwnedSecondo)
        {
            card.MouseLeftButtonDown += MonitorCard_MouseLeftButtonDown;
            card.MouseMove += MonitorCard_MouseMove;
            card.MouseLeftButtonUp += MonitorCard_MouseLeftButtonUp;
        }

        // Index keycap, name, mono readout, and at the foot the tally for a
        // Secondo display or "Primary" for the main monitor. Small
        // tiles drop the readout, then the name, rather than overflow.
        var content = new Grid
        {
            Margin = new Thickness(12, 10, 12, 10),
        };
        for (int row = 0; row < 4; row++)
        {
            content.RowDefinitions.Add(new RowDefinition
            {
                Height = row == 3
                    ? new GridLength(1, GridUnitType.Star)
                    : GridLength.Auto,
            });
        }
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = GridLength.Auto,
        });

        var index = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = selected
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("CardHoverBrush"),
            Child = new TextBlock
            {
                Text = number.ToString(),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)FindResource("MonoFontFamily"),
                FontSize = TextScale.Caption,
                Foreground = selected
                    ? (Brush)FindResource("OnAccentBrush")
                    : (Brush)FindResource("MutedTextBrush"),
            },
        };
        content.Children.Add(index);

        StreamProcessState? activeStream = display.IsSecondo
            ? GetActiveStream(display.DeviceName)
            : null;
        if (height >= 72)
        {
            var name = new TextBlock
            {
                Text = activeStream?.DeviceDisplayName ?? display.FriendlyName,
                Margin = new Thickness(0, 8, 0, 0),
                FontSize = TextScale.Body,
                Foreground = (Brush)FindResource("TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetRow(name, 1);
            content.Children.Add(name);
        }
        if (height >= 104)
        {
            var readout = new TextBlock
            {
                Text = $"{display.Width}×{display.Height} · {display.RefreshRate} Hz",
                FontFamily = (FontFamily)FindResource("MonoFontFamily"),
                FontSize = TextScale.Caption,
                Foreground = (Brush)FindResource("FaintTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetRow(readout, 2);
            content.Children.Add(readout);
        }

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
        };
        if (display.IsSecondo)
        {
            footer.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = activeStream == null
                    ? StatusIdleBrush
                    : activeStream.FailureStatus != null
                        ? StatusErrorBrush
                        : activeStream.IsReady
                            ? ConnectedBrush
                            : WaitingBrush,
            });
            footer.Children.Add(new TextBlock
            {
                Text = activeStream == null
                    ? LocalizationManager.Text("尚未串流", "Not streaming")
                    : activeStream.IsReady
                        ? LocalizationManager.Text("串流中", "Live")
                        : LocalizationManager.Text("連線中", "Connecting"),
                FontSize = TextScale.Caption,
                Foreground = (Brush)FindResource("MutedTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        else if (display.IsPrimary)
        {
            footer.Children.Add(new TextBlock
            {
                Text = LocalizationManager.Text("主要", "Primary"),
                FontSize = TextScale.Caption,
                Foreground = (Brush)FindResource("FaintTextBrush"),
            });
        }
        Grid.SetRow(footer, 4);
        content.Children.Add(footer);

        card.Child = content;
        Panel.SetZIndex(card, display.IsSecondo ? 10 : 1);
        return card;
    }

    private void MonitorCard_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        if (_busy
            || sender is not Border card
            || card.Tag is not DisplayInfo display
            || !display.IsSecondo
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
            display => display.IsSecondo);
        bool canAddDisplay =
            existingCount < VirtualDisplayController.MaximumMonitors;
        bool canAddTouchpad = !_touchpadPreference.Added;
        const bool canAddMediaPanel = true;
        bool canAddVirtualDeck = !_virtualDeckPreference.Added;
        if (!canAddDisplay
            && !canAddTouchpad
            && !canAddMediaPanel
            && !canAddVirtualDeck)
        {
            return;
        }

        var modeDialog = new AddModeDialog(
            canAddDisplay,
            canAddTouchpad,
            canAddMediaPanel,
            canAddVirtualDeck)
        {
            Owner = this,
        };
        if (ModalBlur.ShowDialog(modeDialog, RootLayout) != true)
        {
            return;
        }
        if (modeDialog.SelectedMode == AccessoryMode.MediaPanel)
        {
            AddMediaPanel();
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
        if (modeDialog.SelectedMode == AccessoryMode.VirtualDeck)
        {
            _virtualDeckPreference = _virtualDeckPreference with
            {
                Added = true,
            };
            _virtualDeckSettingsStore.Save(_virtualDeckPreference);
            UpdateVirtualDeckCard();
            UpdateActionStates();
            OpenVirtualDeckSettingsPanel();
            return;
        }

        if (existingCount >= VirtualDisplayController.MaximumMonitors)
        {
            MessageBox.Show(
                this,
                $"目前最多可同時建立 "
                    + $"{VirtualDisplayController.MaximumMonitors} 個 "
                    + "Secondo 顯示器。",
                "已達多螢幕上限",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _busy = true;
        int? addedMonitorIndex = null;
        IReadOnlyList<OwnedDisplaySnapshot> existingDisplaySnapshots =
            Array.Empty<OwnedDisplaySnapshot>();
        DisplayTopologySnapshot? existingTopology = null;
        UpdateActionStates();
        TopologyStatusText.Text = LocalizationManager.Text(
            "正在建立 Secondo 顯示器…",
            "Creating a Secondo display…");
        try
        {
            existingDisplaySnapshots =
                CaptureOwnedDisplaySnapshots();
            // Capture physical displays and all other virtual outputs before
            // monitor arrival, which can itself make Windows rearrange them.
            existingTopology = _layout.CaptureTopology();
            string[] monitorDevicePathsBeforeCreate = _layout.GetActiveDisplays()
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
                    "Secondo 驅動回傳了錯誤的顯示器插槽。");
            }
            DisplayInfo info =
                await _layout.WaitForSecondoDisplayAsync(
                    CancellationToken.None,
                    monitorDevicePathsBeforeCreate,
                    topologyBeforeCreate: existingTopology);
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
                    + "Secondo 顯示器。");
            if (effectiveSaved != null)
            {
                info = await RestoreSavedDisplaySettingsAsync(
                    info.DeviceName,
                    effectiveSaved);
            }
            _layout.RestoreExistingTopology(existingTopology);
            await Task.Delay(250);
            _layout.RestoreExistingTopology(existingTopology);
            info = _layout.FindDisplayByMonitorDevicePath(info.MonitorDevicePath)
                ?? throw new InvalidOperationException(
                    "Windows did not retain the new Secondo display.");
            RefreshDisplayTopology();
            CaptureDisplaySettings(info.DeviceName);
            OpenSettingsPanel(info.DeviceName);
        }
        catch (Exception error)
        {
            string? rollbackError = null;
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
                await Task.Delay(500);
            }
            if (existingDisplaySnapshots.Count > 0)
            {
                try
                {
                    await RestoreOwnedDisplaySnapshotsAsync(
                        existingDisplaySnapshots);
                }
                catch (Exception)
                {
                }
            }
            if (existingTopology != null)
            {
                try
                {
                    _layout.RestoreExistingTopology(existingTopology);
                    await Task.Delay(250);
                    _layout.RestoreExistingTopology(existingTopology);
                }
                catch (Exception restoreError)
                {
                    rollbackError = restoreError.Message;
                }
            }
            RefreshDisplayTopology();
            MessageBox.Show(
                this,
                "無法啟用新的 Secondo 顯示器。\n\n"
                    + error.Message
                    + (rollbackError == null ? string.Empty
                        : "\n\nDisplay configuration recovery: " + rollbackError),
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

    /// <summary>
    /// Colours a card's tally dot, the first Ellipse in its content; null is
    /// idle. It replaced a coloured glow around the whole card, which read as
    /// decoration rather than state.
    /// </summary>
    /// <summary>The card row has no scroll bar; the wheel moves it sideways.</summary>
    private void ModeCardStrip_PreviewMouseWheel(
        object sender,
        MouseWheelEventArgs eventArgs)
    {
        _ = sender;
        if (ModeCardStrip.ScrollableWidth <= 0)
        {
            return;
        }
        ModeCardStrip.ScrollToHorizontalOffset(
            ModeCardStrip.HorizontalOffset - eventArgs.Delta);
        eventArgs.Handled = true;
    }

    private static void ShowCardStatus(Button card, SolidColorBrush? status)
    {
        if (card.Content is Panel content
            && content.Children.OfType<Ellipse>().FirstOrDefault() is Ellipse tally)
        {
            tally.Fill = status ?? StatusIdleBrush;
        }
    }

    private enum DeviceStatusKind
    {
        Detecting,
        Connected,
        Waiting,
        Unauthorized,
        Reconnecting,
        Updating,
        UpdateRequired,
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
        // USB devices update themselves on connect, so only Wi-Fi devices
        // can sit on an old build without the app doing anything about it.
        int staleCount = _adbDevices.Count(device => device.RequiresUpdate);
        if (staleCount > 0
            && _deviceStatus == DeviceStatusKind.Connected)
        {
            _deviceStatus = DeviceStatusKind.UpdateRequired;
        }
        UsbStatusText.Text = _deviceStatus switch
        {
            DeviceStatusKind.UpdateRequired => LocalizationManager.Text(
                staleCount == 1
                    ? "1 個裝置需要更新 Secondo"
                    : $"{staleCount} 個裝置需要更新 Secondo",
                staleCount == 1
                    ? "1 device needs a Secondo update"
                    : $"{staleCount} devices need a Secondo update"),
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
            DeviceStatusKind.Updating => LocalizationManager.Text(
                "正在更新 Android Secondo…",
                "Updating Android Secondo…"),
            DeviceStatusKind.MissingTools => LocalizationManager.Text(
                "找不到必要工具",
                "Required tools are missing"),
            DeviceStatusKind.IncompleteInstallation =>
                LocalizationManager.Text(
                    "Secondo 安裝不完整",
                    "The Secondo installation is incomplete"),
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
        UsbStatusDot.Fill = _deviceStatus switch
        {
            DeviceStatusKind.Connected => ConnectedBrush,
            DeviceStatusKind.UpdateRequired => StatusErrorBrush,
            _ => WaitingBrush,
        };
        bool actionable = _deviceStatus == DeviceStatusKind.UpdateRequired
            && !_busy;
        DeviceStatusButton.IsHitTestVisible = actionable;
        DeviceStatusButton.Cursor = actionable ? Cursors.Hand : null;
        DeviceStatusButton.ToolTip = actionable
            ? LocalizationManager.Text(
                "按一下透過 Wi-Fi 傳送更新",
                "Click to send the update over Wi-Fi")
            : null;
        UsbStatusActionGlyph.Visibility = actionable
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private enum SettingsPanelMode
    {
        None,
        Display,
        Touchpad,
        MediaPanel,
        VirtualDeck,
    }

    private enum StreamStatusKind
    {
        Idle,
        Busy,
        Live,
        Error,
    }

    /// <summary>
    /// The stream's status is the last row of the open panel's connection
    /// group: the device, then how it is doing. One row serves every panel.
    /// </summary>
    private void ShowStreamStatusIn(Panel connection)
    {
        if (ReferenceEquals(StreamStatusRow.Parent, connection)) return;
        (StreamStatusRow.Parent as Panel)?.Children.Remove(StreamStatusRow);
        connection.Children.Add(StreamStatusRow);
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
        // An empty detail line would still hold a line of space above the footer.
        StreamDetailText.Visibility = showMetrics || detail.Length == 0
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
        if (_settingsMode == SettingsPanelMode.MediaPanel)
        {
            await RunMediaPanelActionAsync(async () =>
            {
                MediaPanelPreference? preference = SelectedMediaPanel;
                if (preference == null)
                {
                    return;
                }
                string sessionKey = MediaPanelSessionKey(preference.Id);
                await StopStreamingAsync(sessionKey);
                _mediaPanelPreferences.RemoveAll(candidate =>
                    candidate.Id.Equals(
                        preference.Id,
                        StringComparison.OrdinalIgnoreCase));
                _mediaPanelsStoppedByUser.Remove(preference.Id);
                _mediaPanelAutoStartFailures.Remove(preference.Id);
                _nextMediaPanelAutoStartUtc.Remove(preference.Id);
                SaveMediaPanels();
                CloseSettingsPanel();
                UpdateMediaPanelCards();
            });
            return;
        }
        if (_settingsMode == SettingsPanelMode.VirtualDeck)
        {
            await RunVirtualDeckActionAsync(async () =>
            {
                _virtualDeckPreference = ReadVirtualDeckSettingsPanel() with
                {
                    Added = false,
                };
                _virtualDeckSettingsStore.Save(_virtualDeckPreference);
                await StopStreamingAsync(VirtualDeckSessionKey);
                CloseSettingsPanel();
                UpdateVirtualDeckCard();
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
                "這個顯示器不是由目前的 Secondo 視窗建立，"
                    + "無法安全移除。請關閉建立它的另一個 "
                    + "Secondo 程序。",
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
                display.IsSecondo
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
                "The Secondo display disappeared while restoring it.");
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
                    "The Secondo display disappeared after restoring "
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
        if (!display.IsSecondo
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

    private void UpdateActionStates()
    {
        AddDisplayButton.IsEnabled = !_busy;
        AddDisplayButton.ToolTip = LocalizationManager.Text(
            "新增螢幕、觸控板或媒體面板",
            "Add a display, touchpad, media panel, or Virtual Deck");
        TouchpadCardButton.IsEnabled = !_busy;
        VirtualDeckCardButton.IsEnabled = !_busy;
        foreach (Button button in _mediaPanelCardButtons.Values)
        {
            button.IsEnabled = !_busy;
        }

        if (_settingsMode == SettingsPanelMode.MediaPanel)
        {
            string? sessionKey = SelectedMediaPanelSessionKey;
            bool mediaActive = sessionKey != null
                && HasActiveStream(sessionKey);
            ApplySettingsButton.IsEnabled = !_busy;
            StreamButton.IsEnabled = !_busy
                && (MediaPanelDeviceComboBox.SelectedItem
                        is AndroidDeviceChoice mediaDevice
                    && mediaDevice.IsSelectable
                    && !_mediaPanelLayout.IsEmpty
                    || mediaActive);
            RemoveDisplayMenuItem.IsEnabled = !_busy;
            StreamButton.Content = mediaActive
                ? (string)FindResource("MediaPanel.Stop")
                : (string)FindResource("MediaPanel.Start");
            StreamButton.Style = (Style)FindResource(
                mediaActive ? "StreamingButton" : "AccentButton");
            return;
        }

        if (_settingsMode == SettingsPanelMode.Touchpad)
        {
            bool touchpadActive = HasActiveStream(TouchpadSessionKey);
            ApplySettingsButton.IsEnabled = !_busy;
            StreamButton.IsEnabled = !_busy
                && (TouchpadDeviceComboBox.SelectedItem
                        is AdbDeviceInfo choice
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

        if (_settingsMode == SettingsPanelMode.VirtualDeck)
        {
            bool active = HasActiveStream(VirtualDeckSessionKey);
            ApplySettingsButton.IsEnabled = !_busy;
            StreamButton.IsEnabled = !_busy
                && (VirtualDeckDeviceComboBox.SelectedItem
                        is AdbDeviceInfo deckDevice
                    && deckDevice.IsSelectable
                    || active);
            RemoveDisplayMenuItem.IsEnabled = !_busy;
            StreamButton.Content = active
                ? (string)FindResource("VirtualDeck.Stop")
                : (string)FindResource("VirtualDeck.Start");
            StreamButton.Style = (Style)FindResource(
                active ? "StreamingButton" : "AccentButton");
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

    private void Window_Closing(
        object? sender,
        CancelEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _closing = true;
        ShutdownVirtualDeckOverlay();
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
                $"目前安裝的 Secondo 驅動為 {version}，"
                + $"需要 "
                + $"{VirtualDisplayController.MinimumSupportedDriverMajorVersion}.0 "
                + "以上、支援安全裝置切換還原的驅動。"
                + "請重新執行最新版 Secondo 安裝程式。");
        }
        return controller;
    }

    private static string NormalizeCodec(string? codec)
    {
        return DisplaySettingsStore.NormalizeCodec(codec);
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
            string sessionId,
            Process process)
        {
            DisplayDeviceName = displayDeviceName;
            DeviceDisplayName = deviceDisplayName;
            DeviceSerial = deviceSerial;
            DeviceAssignmentKey = deviceAssignmentKey;
            AdbPort = adbPort;
            Transport = transport;
            SessionId = sessionId;
            Process = process;
        }

        internal string DisplayDeviceName { get; private set; }
        internal string DeviceDisplayName { get; }
        internal string DeviceSerial { get; }
        internal string DeviceAssignmentKey { get; }
        internal int AdbPort { get; }
        internal DeviceTransport Transport { get; }
        internal string SessionId { get; }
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
        double? PresentLatencyMs,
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
        int VirtualDeckProtocolVersion = 0,
        bool IsStreaming = false,
        bool IsSelectable = true)
    {
        internal string Platform { get; init; } = "android";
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
            Platform == "android" && !IsUsb
            && AppVersionCode
                < AndroidPairingService.PackagedVersionCode;
        internal bool SupportsNetworkUpdate =>
            Platform == "android" && !IsUsb && NetworkUpdateVersion >= 1;
        /// <summary>
        /// The receiver takes a link to the build rather than the build in
        /// one packet, which is the only way a Flutter release fits.
        /// </summary>
        internal bool TakesUpdateLink =>
            SupportsNetworkUpdate && NetworkUpdateVersion >= 2;
        internal bool SupportsVirtualDeck =>
            VirtualDeckProtocolVersion >= VirtualDeckLayout.CurrentVersion;

        public override string ToString()
        {
            // Only the picker gets the update marker. DisplayName feeds
            // session names and log context, which should stay stable.
            string suffix = RequiresUpdate
                ? " · " + LocalizationManager.Text("需更新", "update needed")
                : string.Empty;
            return Transport == DeviceTransport.Usb
                ? $"{Model} · USB{suffix}"
                : $"{Model} · Wi-Fi · {NetworkAddress}{suffix}";
        }
    }
}
