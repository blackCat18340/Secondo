using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ScreenBridge.Windows.Display;

public enum DisplayPlacement
{
    Left,
    Right,
    Above,
    Below,
}

public sealed record DisplayInfo(
    string DeviceName,
    string MonitorDevicePath,
    string FriendlyName,
    int X,
    int Y,
    int Width,
    int Height,
    int RefreshRate,
    int Orientation,
    int FixedOutput,
    bool IsPrimary,
    bool IsScreenBridge);

public sealed record DisplayModeInfo(
    int Width,
    int Height,
    int RefreshRate);

public sealed class DisplayLayoutService
{
    private const uint DisplayDeviceActive = 0x00000001;
    private const uint DisplayDeviceAttached = 0x00000002;
    private const uint DisplayDevicePrimary = 0x00000004;
    private const uint EddGetDeviceInterfaceName = 0x00000001;
    private const int EnumCurrentSettings = -1;
    private const int DmPosition = 0x00000020;
    private const int DmDisplayOrientation = 0x00000080;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;
    private const int DmDisplayFrequency = 0x00400000;
    private const int DmDisplayFixedOutput = 0x20000000;
    private const uint CdsUpdateRegistry = 0x00000001;
    private const uint CdsTest = 0x00000002;
    private string? _knownScreenBridgeMonitorDevicePath;

    public IReadOnlyList<DisplayInfo> GetActiveDisplays()
    {
        var displays = new List<DisplayInfo>();
        for (uint index = 0; ; index++)
        {
            DisplayDevice device = DisplayDevice.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                break;
            }
            if ((device.StateFlags & DisplayDeviceActive) == 0)
            {
                continue;
            }

            DevMode mode = DevMode.Create();
            if (!EnumDisplaySettings(
                device.DeviceName,
                EnumCurrentSettings,
                ref mode))
            {
                continue;
            }

            (
                string monitorName,
                bool monitorLooksScreenBridge,
                bool _,
                string monitorDevicePath) =
                ReadMonitorIdentity(device.DeviceName);
            bool isScreenBridge =
                string.Equals(
                    monitorDevicePath,
                    _knownScreenBridgeMonitorDevicePath,
                    StringComparison.OrdinalIgnoreCase)
                || ContainsScreenBridge(device.DeviceString)
                || ContainsScreenBridge(device.DeviceId)
                || ContainsScreenBridge(device.DeviceKey)
                || monitorLooksScreenBridge;
            displays.Add(
                new DisplayInfo(
                    device.DeviceName,
                    monitorDevicePath,
                    !string.IsNullOrWhiteSpace(monitorName)
                        ? monitorName
                        : string.IsNullOrWhiteSpace(device.DeviceString)
                            ? device.DeviceName
                            : device.DeviceString,
                    mode.PositionX,
                    mode.PositionY,
                    mode.PelsWidth,
                    mode.PelsHeight,
                    mode.DisplayFrequency,
                    mode.DisplayOrientation,
                    mode.DisplayFixedOutput,
                    (device.StateFlags & DisplayDevicePrimary) != 0,
                    isScreenBridge));
        }
        return displays;
    }

    public DisplayInfo? FindScreenBridgeDisplay()
    {
        return GetActiveDisplays().FirstOrDefault(display => display.IsScreenBridge);
    }

    public DisplayInfo? FindDisplay(string deviceName)
    {
        return GetActiveDisplays().FirstOrDefault(
            display => display.DeviceName.Equals(
                deviceName,
                StringComparison.OrdinalIgnoreCase));
    }

    public DisplayInfo? FindDisplayByMonitorDevicePath(
        string monitorDevicePath)
    {
        if (string.IsNullOrWhiteSpace(monitorDevicePath))
        {
            return null;
        }
        return GetActiveDisplays().FirstOrDefault(
            display => display.MonitorDevicePath.Equals(
                monitorDevicePath,
                StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<DisplayModeInfo> GetSupportedModes(
        string deviceName)
    {
        var modes = new HashSet<DisplayModeInfo>();
        for (int index = 0; ; index++)
        {
            DevMode mode = DevMode.Create();
            if (!EnumDisplaySettings(deviceName, index, ref mode))
            {
                break;
            }
            if (mode.PelsWidth > 0
                && mode.PelsHeight > 0
                && mode.DisplayFrequency > 0)
            {
                modes.Add(
                    new DisplayModeInfo(
                        mode.PelsWidth,
                        mode.PelsHeight,
                        mode.DisplayFrequency));
            }
        }
        return modes
            .OrderByDescending(mode => (long)mode.Width * mode.Height)
            .ThenByDescending(mode => mode.RefreshRate)
            .ToArray();
    }

    public async Task<DisplayInfo> WaitForScreenBridgeDisplayAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? monitorDevicePathsBeforeCreate = null,
        TimeSpan? timeout = null)
    {
        TimeSpan effectiveTimeout =
            timeout ?? TimeSpan.FromSeconds(30);
        DateTime deadline = DateTime.UtcNow.Add(effectiveTimeout);
        DateTime nextActivationAttempt = DateTime.MinValue;
        DisplayConfigActivationResult? lastActivationResult = null;
        string? pendingDeviceName = null;
        string? pendingMonitorDevicePath = null;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<DisplayInfo> displays = GetActiveDisplays();
            DisplayInfo? display;
            if (!string.IsNullOrWhiteSpace(
                    pendingMonitorDevicePath))
            {
                display = displays.FirstOrDefault(
                    candidate =>
                        candidate.IsScreenBridge
                        && candidate.MonitorDevicePath.Equals(
                            pendingMonitorDevicePath,
                            StringComparison.OrdinalIgnoreCase));
            }
            else if (!string.IsNullOrWhiteSpace(pendingDeviceName))
            {
                display = displays.FirstOrDefault(
                    candidate =>
                        candidate.IsScreenBridge
                        && candidate.DeviceName.Equals(
                            pendingDeviceName,
                            StringComparison.OrdinalIgnoreCase));
            }
            else if (monitorDevicePathsBeforeCreate != null)
            {
                display = displays.FirstOrDefault(
                    candidate =>
                        candidate.IsScreenBridge
                        && !string.IsNullOrWhiteSpace(
                            candidate.MonitorDevicePath)
                        && !monitorDevicePathsBeforeCreate.Contains(
                            candidate.MonitorDevicePath,
                            StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                display = displays.FirstOrDefault(
                    candidate =>
                        candidate.IsScreenBridge
                        && !string.IsNullOrWhiteSpace(
                            candidate.MonitorDevicePath));
            }
            if (display != null)
            {
                _knownScreenBridgeMonitorDevicePath =
                    display.MonitorDevicePath;
                return display;
            }

            // Monitor arrival and desktop activation are separate Windows
            // operations. A fresh PC, or a PC left in "PC screen only"
            // projection mode, can keep a successfully arrived IddCx monitor
            // detached from the desktop. Add only the newly connected
            // ScreenBridge output through the Windows CCD topology API; saved
            // per-monitor settings are restored after it becomes active.
            if (DateTime.UtcNow >= nextActivationAttempt)
            {
                DisplayConfigActivationResult? activationResult =
                    TryActivatePendingScreenBridgeDisplay(
                        monitorDevicePathsBeforeCreate);
                if (activationResult.HasValue)
                {
                    lastActivationResult = activationResult;
                    pendingDeviceName =
                        activationResult.Value.DeviceName;
                    pendingMonitorDevicePath =
                        activationResult.Value.MonitorDevicePath;
                }
                nextActivationAttempt =
                    DateTime.UtcNow.AddSeconds(1);
            }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        if (lastActivationResult is DisplayConfigActivationResult result
            && result.ErrorCode != 0)
        {
            throw new InvalidOperationException(
                "Windows 已辨識 ScreenBridge 顯示器，"
                    + "但拒絕將它加入延伸桌面"
                    + $"（{result.Operation}，Win32 {result.ErrorCode}："
                    + $"{new Win32Exception(result.ErrorCode).Message}）。");
        }
        throw new TimeoutException(
            "Windows 已建立 ScreenBridge 裝置，"
                + $"但 {effectiveTimeout.TotalSeconds:0} 秒內"
                + "沒有完成顯示輸出初始化。");
    }

    public async Task<DisplayInfo> WaitForScreenBridgeReplacementAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<string> otherOwnedMonitorDevicePaths,
        int expectedNativeWidth,
        int expectedNativeHeight,
        int expectedRefreshRate,
        TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow.Add(
            timeout ?? TimeSpan.FromSeconds(12));
        string? stableMonitorDevicePath = null;
        int stableObservationCount = 0;

        // IddCx arrival is synchronous at the driver boundary, while the
        // desktop topology and EnumDisplaySettings cache update shortly after.
        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DisplayInfo? replacement = null;
            foreach (DisplayInfo candidate in GetActiveDisplays())
            {
                if (!candidate.IsScreenBridge
                    || string.IsNullOrWhiteSpace(
                        candidate.MonitorDevicePath)
                    || otherOwnedMonitorDevicePaths.Contains(
                        candidate.MonitorDevicePath,
                        StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (expectedNativeWidth > 0
                    && expectedNativeHeight > 0
                    && !GetSupportedModes(candidate.DeviceName).Any(mode =>
                        mode.Width == expectedNativeWidth
                        && mode.Height == expectedNativeHeight
                        && (expectedRefreshRate <= 0
                            || mode.RefreshRate == expectedRefreshRate)))
                {
                    continue;
                }
                replacement = candidate;
                break;
            }

            if (replacement != null)
            {
                if (replacement.MonitorDevicePath.Equals(
                        stableMonitorDevicePath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    stableObservationCount++;
                }
                else
                {
                    stableMonitorDevicePath =
                        replacement.MonitorDevicePath;
                    stableObservationCount = 1;
                }
                if (stableObservationCount >= 2)
                {
                    _knownScreenBridgeMonitorDevicePath =
                        replacement.MonitorDevicePath;
                    return replacement;
                }
            }
            else
            {
                stableMonitorDevicePath = null;
                stableObservationCount = 0;
            }

            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException(
            "Windows 已重新連接 ScreenBridge 螢幕，"
                + "但沒有在期限內完成顯示模式更新。");
    }

    public async Task<DisplayInfo> ConfigureScreenBridgeAsync(
        int width,
        int height,
        int refreshRate,
        DisplayPlacement placement,
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>?
            monitorDevicePathsBeforeCreate = null)
    {
        DisplayInfo display = await WaitForScreenBridgeDisplayAsync(
            cancellationToken,
            monitorDevicePathsBeforeCreate).ConfigureAwait(false);
        EnsureModeSupported(display.DeviceName, width, height, refreshRate);
        ApplyModeAndPlacement(
            display.DeviceName,
            width,
            height,
            refreshRate,
            placement);
        await Task.Delay(350, cancellationToken).ConfigureAwait(false);
        return FindDisplayByMonitorDevicePath(display.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "套用顯示模式後找不到 ScreenBridge 螢幕。");
    }

    public DisplayInfo SetScreenBridgePlacement(DisplayPlacement placement)
    {
        DisplayInfo target = FindScreenBridgeDisplay()
            ?? throw new InvalidOperationException("請先新增 ScreenBridge 螢幕。");
        ApplyModeAndPlacement(
            target.DeviceName,
            target.Width,
            target.Height,
            target.RefreshRate,
            placement);
        return FindDisplayByMonitorDevicePath(target.MonitorDevicePath)
            ?? throw new InvalidOperationException("變更位置後找不到 ScreenBridge 螢幕。");
    }

    public DisplayInfo SetDisplayPosition(
        string deviceName,
        int x,
        int y)
    {
        DisplayInfo target = FindDisplay(deviceName)
            ?? throw new InvalidOperationException(
                $"找不到顯示器 {deviceName}。");
        ApplyModeAndPosition(
            target.DeviceName,
            target.Width,
            target.Height,
            target.RefreshRate,
            x,
            y,
            positionOnly: true);
        return FindDisplayByMonitorDevicePath(target.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "變更位置後 Windows 暫時找不到該顯示器。");
    }

    public DisplayInfo SetDisplayMode(
        string deviceName,
        int width,
        int height,
        int refreshRate)
    {
        DisplayInfo target = FindDisplay(deviceName)
            ?? throw new InvalidOperationException(
                $"找不到顯示器 {deviceName}。");
        EnsureModeSupported(deviceName, width, height, refreshRate);
        int centeredX = target.X + (target.Width - width) / 2;
        int centeredY = target.Y + (target.Height - height) / 2;
        ApplyModeAndPosition(
            target.DeviceName,
            width,
            height,
            refreshRate,
            centeredX,
            centeredY,
            positionOnly: false);
        return FindDisplayByMonitorDevicePath(target.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "變更顯示模式後 Windows 暫時找不到該顯示器。");
    }

    public DisplayInfo RestoreDisplayState(
        string deviceName,
        int width,
        int height,
        int refreshRate,
        int x,
        int y,
        int orientation,
        int fixedOutput)
    {
        DisplayInfo target = FindDisplay(deviceName)
            ?? throw new InvalidOperationException(
                $"Display {deviceName} is no longer available.");
        EnsureModeSupported(deviceName, width, height, refreshRate);
        ApplyModeAndPosition(
            deviceName,
            width,
            height,
            refreshRate,
            x,
            y,
            positionOnly: false,
            orientation,
            fixedOutput);
        return FindDisplayByMonitorDevicePath(target.MonitorDevicePath)
            ?? throw new InvalidOperationException(
                "Windows did not keep the restored display active.");
    }

    private void ApplyModeAndPlacement(
        string targetDeviceName,
        int width,
        int height,
        int refreshRate,
        DisplayPlacement placement)
    {
        IReadOnlyList<DisplayInfo> displays = GetActiveDisplays();
        DisplayInfo[] otherDisplays = displays
            .Where(display => !display.DeviceName.Equals(
                targetDeviceName,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        DisplayInfo primary = displays.FirstOrDefault(display => display.IsPrimary)
            ?? displays.FirstOrDefault(display => !display.IsScreenBridge)
            ?? throw new InvalidOperationException("找不到 Windows 主螢幕。");

        int x;
        int y;
        switch (placement)
        {
            case DisplayPlacement.Left:
                x = otherDisplays.Min(display => display.X) - width;
                y = primary.Y;
                break;
            case DisplayPlacement.Right:
                x = otherDisplays
                    .Max(display => display.X + display.Width);
                y = primary.Y;
                break;
            case DisplayPlacement.Above:
                x = primary.X;
                y = otherDisplays.Min(display => display.Y) - height;
                break;
            case DisplayPlacement.Below:
                x = primary.X;
                y = otherDisplays
                    .Max(display => display.Y + display.Height);
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(placement),
                    placement,
                    null);
        }

        ApplyModeAndPosition(
            targetDeviceName,
            width,
            height,
            refreshRate,
            x,
            y,
            positionOnly: false);
    }

    private static void ApplyModeAndPosition(
        string targetDeviceName,
        int width,
        int height,
        int refreshRate,
        int x,
        int y,
        bool positionOnly,
        int? orientation = null,
        int? fixedOutput = null)
    {
        DevMode mode = DevMode.Create();
        if (!EnumDisplaySettings(
            targetDeviceName,
            EnumCurrentSettings,
            ref mode))
        {
            throw new InvalidOperationException(
                $"無法讀取 {targetDeviceName} 的顯示模式。");
        }

        mode.PositionX = x;
        mode.PositionY = y;
        mode.Fields = DmPosition;
        if (!positionOnly)
        {
            mode.PelsWidth = width;
            mode.PelsHeight = height;
            mode.DisplayFrequency = refreshRate;
            mode.Fields |=
                DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
            if (orientation is >= 0 and <= 3)
            {
                mode.DisplayOrientation = orientation.Value;
                mode.Fields |= DmDisplayOrientation;
            }
            if (fixedOutput is >= 0 and <= 3)
            {
                mode.DisplayFixedOutput = fixedOutput.Value;
                mode.Fields |= DmDisplayFixedOutput;
            }
        }

        int testResult = ChangeDisplaySettingsEx(
            targetDeviceName,
            ref mode,
            IntPtr.Zero,
            CdsTest,
            IntPtr.Zero);
        if (testResult != 0)
        {
            throw new InvalidOperationException(
                $"Windows 不支援這個顯示配置（DISP_CHANGE {testResult}）。");
        }

        // Apply this display atomically. The old editor staged a mode change
        // and then issued a second global commit, which needlessly rebuilt the
        // IddCx swap chain even when only the position changed.
        int result = ChangeDisplaySettingsEx(
            targetDeviceName,
            ref mode,
            IntPtr.Zero,
            CdsUpdateRegistry,
            IntPtr.Zero);
        if (result != 0)
        {
            throw new InvalidOperationException(
                $"Windows 拒絕顯示模式或位置設定（DISP_CHANGE {result}）。");
        }
    }

    private static void EnsureModeSupported(
        string deviceName,
        int width,
        int height,
        int refreshRate)
    {
        for (int index = 0; ; index++)
        {
            DevMode mode = DevMode.Create();
            if (!EnumDisplaySettings(deviceName, index, ref mode))
            {
                break;
            }
            if (mode.PelsWidth == width
                && mode.PelsHeight == height
                && mode.DisplayFrequency == refreshRate)
            {
                return;
            }
        }
        throw new InvalidOperationException(
            $"ScreenBridge 驅動沒有提供 {width}×{height} @ {refreshRate} Hz。");
    }

    private static bool ContainsScreenBridge(string value)
    {
        return value.Contains("ScreenBridge", StringComparison.OrdinalIgnoreCase);
    }

    private DisplayConfigActivationResult?
        TryActivatePendingScreenBridgeDisplay(
        IReadOnlyCollection<string>? monitorDevicePathsBeforeCreate)
    {
        for (uint index = 0; ; index++)
        {
            DisplayDevice device = DisplayDevice.Create();
            if (!EnumDisplayDevices(null, index, ref device, 0))
            {
                return null;
            }
            if ((device.StateFlags & DisplayDeviceActive) != 0)
            {
                continue;
            }

            (
                string _,
                bool monitorLooksScreenBridge,
                bool monitorConnected,
                string monitorDevicePath) =
                ReadMonitorIdentity(device.DeviceName);
            bool isScreenBridge =
                ContainsScreenBridge(device.DeviceString)
                || ContainsScreenBridge(device.DeviceId)
                || ContainsScreenBridge(device.DeviceKey)
                || monitorLooksScreenBridge;
            if (!isScreenBridge
                || !monitorConnected
                || monitorDevicePathsBeforeCreate?.Contains(
                    monitorDevicePath,
                    StringComparer.OrdinalIgnoreCase) == true)
            {
                continue;
            }

            return DisplayConfigTopology.TryActivateExtendedPath(
                device.DeviceName,
                monitorDevicePath);
        }
    }

    private static (
        string FriendlyName,
        bool IsScreenBridge,
        bool IsConnected,
        string MonitorDevicePath)
        ReadMonitorIdentity(string adapterDeviceName)
    {
        string friendlyName = string.Empty;
        bool isScreenBridge = false;
        bool isConnected = false;
        string monitorDevicePath = string.Empty;
        for (uint index = 0; ; index++)
        {
            DisplayDevice monitor = DisplayDevice.Create();
            if (!EnumDisplayDevices(
                adapterDeviceName,
                index,
                ref monitor,
                EddGetDeviceInterfaceName))
            {
                break;
            }
            bool connected =
                (monitor.StateFlags
                    & (DisplayDeviceActive | DisplayDeviceAttached)) != 0;
            if (!connected)
            {
                continue;
            }
            isConnected = true;
            if (string.IsNullOrWhiteSpace(monitorDevicePath)
                && !string.IsNullOrWhiteSpace(monitor.DeviceId))
            {
                monitorDevicePath = monitor.DeviceId;
            }
            if (string.IsNullOrWhiteSpace(friendlyName)
                && !string.IsNullOrWhiteSpace(monitor.DeviceString))
            {
                friendlyName = monitor.DeviceString;
            }
            isScreenBridge |=
                ContainsScreenBridge(monitor.DeviceString)
                || ContainsScreenBridge(monitor.DeviceId)
                || ContainsScreenBridge(monitor.DeviceKey);
        }
        return (
            friendlyName,
            isScreenBridge,
            isConnected,
            monitorDevicePath);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string DeviceString;

        internal uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string DeviceId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string DeviceKey;

        internal static DisplayDevice Create()
        {
            return new DisplayDevice
            {
                Size = Marshal.SizeOf<DisplayDevice>(),
                DeviceName = string.Empty,
                DeviceString = string.Empty,
                DeviceId = string.Empty,
                DeviceKey = string.Empty,
            };
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string DeviceName;

        internal short SpecVersion;
        internal short DriverVersion;
        internal short Size;
        internal short DriverExtra;
        internal int Fields;
        internal int PositionX;
        internal int PositionY;
        internal int DisplayOrientation;
        internal int DisplayFixedOutput;
        internal short Color;
        internal short Duplex;
        internal short YResolution;
        internal short TtOption;
        internal short Collate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        internal string FormName;

        internal short LogPixels;
        internal int BitsPerPel;
        internal int PelsWidth;
        internal int PelsHeight;
        internal int DisplayFlags;
        internal int DisplayFrequency;
        internal int IcmMethod;
        internal int IcmIntent;
        internal int MediaType;
        internal int DitherType;
        internal int Reserved1;
        internal int Reserved2;
        internal int PanningWidth;
        internal int PanningHeight;

        internal static DevMode Create()
        {
            return new DevMode
            {
                DeviceName = string.Empty,
                FormName = string.Empty,
                Size = checked((short)Marshal.SizeOf<DevMode>()),
            };
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(
        string? device,
        uint deviceNumber,
        ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(
        string deviceName,
        int modeNumber,
        ref DevMode devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? deviceName,
        ref DevMode devMode,
        IntPtr window,
        uint flags,
        IntPtr parameters);

    [DllImport(
        "user32.dll",
        EntryPoint = "ChangeDisplaySettingsExW",
        CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? deviceName,
        IntPtr devMode,
        IntPtr window,
        uint flags,
        IntPtr parameters);

}
