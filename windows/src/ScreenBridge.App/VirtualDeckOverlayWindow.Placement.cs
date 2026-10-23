using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ScreenBridge.App;

public partial class VirtualDeckOverlayWindow
{
    private DesktopDeckPlacementHistory? _placementHistory;
    private HwndSource? _placementSource;
    private DispatcherTimer? _placementTimer;
    private IReadOnlyList<DesktopDeckMonitor> _placementMonitors = [];
    private Func<IReadOnlyList<DesktopDeckMonitor>> _readPlacementMonitors = ReadDesktopMonitors;
    private Rect _restoredBounds;
    private string? _restoredMonitorId;
    private bool _restoringPlacement;
    private bool _movingPlacement;
    private bool _topologyChangePending;
    private bool _dpiChangePending;

    internal void EnablePlacementTracking(DesktopDeckPlacementHistory history,
        Func<IReadOnlyList<DesktopDeckMonitor>>? readMonitors = null)
    {
        if (_placementHistory != null)
        {
            return;
        }
        _placementHistory = history;
        _readPlacementMonitors = readMonitors ?? ReadDesktopMonitors;
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        _placementSource = HwndSource.FromHwnd(handle);
        _placementSource?.AddHook(PlacementWindowHook);
        _placementTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(300),
        };
        _placementTimer.Tick += PlacementTimer_Tick;
        LocationChanged += PlacementGeometryChanged;
        SizeChanged += PlacementGeometryChanged;
    }

    private void RestoreDesktopPlacement()
    {
        if (_placementHistory == null)
        {
            return;
        }
        _placementTimer?.Stop();
        _topologyChangePending = false;
        _dpiChangePending = false;
        _placementMonitors = _readPlacementMonitors();
        DesktopDeckMonitor? target = _placementHistory.SelectMonitor(_placementMonitors);
        if (target == null)
        {
            return;
        }
        _restoringPlacement = true;
        try
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Rect current = ReadWindowBounds(handle);
            if (!target.WorkArea.Contains(current))
            {
                // Move the HWND first, then ask Windows for its effective DPI.
                // WPF Left/Top and native screen coordinates are not interchangeable.
                MoveWindow(handle, new Rect(target.WorkArea.Left, target.WorkArea.Top,
                    Math.Min(current.Width, target.WorkArea.Width),
                    Math.Min(current.Height, target.WorkArea.Height)));
            }
            double scale = WindowScale(handle);
            Size initial = InitialWindowSize(new Size(target.WorkArea.Width / scale, target.WorkArea.Height / scale));
            Rect bounds = _placementHistory.RestoreBounds(target, scale,
                initial, new Size(MinWidth, MinHeight), _layout.Columns, _layout.Rows, _layout.KeyScale);
            MoveWindow(handle, bounds);
            _restoredBounds = ReadWindowBounds(handle);
            _restoredMonitorId = target.Id;
            if (!_placementHistory.HasGridSize(target.Id, _layout.Columns, _layout.Rows, _layout.KeyScale))
            {
                _placementHistory.Remember(target, _restoredBounds, scale, preferMonitor: false,
                    _layout.Columns, _layout.Rows, _layout.KeyScale);
            }
        }
        finally
        {
            _restoringPlacement = false;
        }
    }

    private void RememberDesktopPlacement()
    {
        if (_placementHistory == null || _restoringPlacement || !IsVisible)
        {
            return;
        }
        IReadOnlyList<DesktopDeckMonitor> connected = _readPlacementMonitors();
        if (_topologyChangePending || !SameDesktop(_placementMonitors, connected))
        {
            RestoreDesktopPlacement();
            return;
        }
        nint handle = new WindowInteropHelper(this).Handle;
        Rect bounds = ReadWindowBounds(handle);
        if (bounds == _restoredBounds)
        {
            _dpiChangePending = false;
            return;
        }
        DesktopDeckMonitor? target = connected.MaxBy(
            monitor => IntersectionArea(monitor.WorkArea, bounds));
        if (target == null || IntersectionArea(target.WorkArea, bounds) <= 0)
        {
            return;
        }
        if (_dpiChangePending && target.Id.Equals(_restoredMonitorId, StringComparison.OrdinalIgnoreCase))
        {
            RestoreDesktopPlacement();
            return;
        }
        _dpiChangePending = false;
        _placementHistory.Remember(target, bounds, WindowScale(handle), preferMonitor: true,
            _layout.Columns, _layout.Rows, _layout.KeyScale);
        _restoredBounds = bounds;
        _restoredMonitorId = target.Id;
    }

    private void PlacementGeometryChanged(object? sender, EventArgs eventArgs)
    {
        if (!_restoringPlacement && !_movingPlacement && IsVisible)
        {
            SchedulePlacementCheck();
        }
    }

    private void SchedulePlacementCheck()
    {
        _placementTimer?.Stop();
        _placementTimer?.Start();
    }

    private void PlacementTimer_Tick(object? sender, EventArgs eventArgs)
    {
        _placementTimer?.Stop();
        if (_topologyChangePending && IsVisible)
        {
            RestoreDesktopPlacement();
        }
        else
        {
            RememberDesktopPlacement();
        }
    }

    private nint PlacementWindowHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0231) // WM_ENTERSIZEMOVE
        {
            _movingPlacement = true;
            _placementTimer?.Stop();
        }
        else if (message == 0x0232) // WM_EXITSIZEMOVE
        {
            _movingPlacement = false;
            RememberDesktopPlacement();
            if (_topologyChangePending)
            {
                SchedulePlacementCheck();
            }
        }
        else if (message == 0x007E // WM_DISPLAYCHANGE
            || (message == 0x001A && wParam == 0x002F)) // SPI_SETWORKAREA
        {
            _topologyChangePending = true;
            if (!_movingPlacement)
            {
                SchedulePlacementCheck();
            }
        }
        else if (message == 0x02E0 && !_movingPlacement && !_restoringPlacement) // WM_DPICHANGED
        {
            _dpiChangePending = true;
            SchedulePlacementCheck();
        }
        return 0;
    }

    internal void HideDesktopDeck()
    {
        RememberDesktopPlacement();
        _placementTimer?.Stop();
        Hide();
    }

    private void StopPlacementTracking()
    {
        RememberDesktopPlacement();
        _placementTimer?.Stop();
        _placementSource?.RemoveHook(PlacementWindowHook);
        LocationChanged -= PlacementGeometryChanged;
        SizeChanged -= PlacementGeometryChanged;
    }

    internal static IReadOnlyList<DesktopDeckMonitor> ReadDesktopMonitors()
    {
        IReadOnlyList<DisplayInfo> displays = new DisplayLayoutService().GetActiveDisplays();
        return System.Windows.Forms.Screen.AllScreens.Select(screen =>
        {
            DisplayInfo? display = displays.FirstOrDefault(
                item => item.DeviceName.Equals(screen.DeviceName, StringComparison.OrdinalIgnoreCase));
            string id = !string.IsNullOrWhiteSpace(display?.MonitorDevicePath)
                ? display.MonitorDevicePath : screen.DeviceName;
            System.Drawing.Rectangle work = screen.WorkingArea;
            return new DesktopDeckMonitor(id,
                new Rect(work.X, work.Y, work.Width, work.Height), screen.Primary);
        }).Where(monitor => monitor.WorkArea.Width > 0 && monitor.WorkArea.Height > 0).ToArray();
    }

    private static bool SameDesktop(IReadOnlyList<DesktopDeckMonitor> left,
        IReadOnlyList<DesktopDeckMonitor> right) => left.Count == right.Count
        && left.All(item => right.Contains(item));

    private static double IntersectionArea(Rect work, Rect bounds)
    {
        work.Intersect(bounds);
        return work.IsEmpty ? 0 : work.Width * work.Height;
    }

    private static double WindowScale(nint handle) => Math.Max(96, GetDpiForWindow(handle)) / 96.0;

    private static Rect ReadWindowBounds(nint handle)
    {
        if (!GetWindowRect(handle, out PlacementRect bounds))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    private static void MoveWindow(nint handle, Rect bounds)
    {
        if (!SetWindowPos(handle, 0, (int)Math.Round(bounds.X), (int)Math.Round(bounds.Y),
            (int)Math.Round(bounds.Width), (int)Math.Round(bounds.Height), 0x0014)) // NOACTIVATE | NOZORDER
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PlacementRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint handle, out PlacementRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint handle, nint insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint handle);
}
