using System.Runtime.InteropServices;
using System.Text;

namespace ScreenBridge.Windows.Display;

/// <summary>
/// Controls monitors exposed by the installed ScreenBridge IddCx adapter.
/// The adapter is a PnP device; adding and removing a monitor is a lightweight
/// driver IOCTL and does not rebuild the display-device stack.
/// </summary>
public sealed class VirtualDisplayController : IDisposable
{
    public const int MaximumMonitors = 4;
    public const int MinimumSupportedDriverMajorVersion = 10;
    public const int DynamicNativeModeDriverMajorVersion = 11;
    private const int ErrorFileNotFoundHResult =
        unchecked((int)0x80070002);
    private const int ErrorNotReadyHResult = unchecked((int)0x80070015);
    private const int ErrorNoSuchDeviceHResult =
        unchecked((int)0x800701B1);
    private const int ErrorDeviceNotConnectedHResult =
        unchecked((int)0x8007048F);
    private const int ErrorNotFoundHResult =
        unchecked((int)0x80070490);
    private IntPtr _handle;
    private readonly HashSet<int> _monitorIndices = new();

    private VirtualDisplayController(IntPtr handle)
    {
        _handle = handle;
    }

    public Version DriverVersion { get; private set; } = new(0, 0);

    public static string? GetDisplayGpuName(string monitorDevicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(monitorDevicePath);
        var gpuName = new StringBuilder(128);
        int result = ScreenBridgeGetDisplayGpuName(
            monitorDevicePath,
            gpuName,
            checked((uint)gpuName.Capacity));
        return result >= 0 && gpuName.Length > 0
            ? gpuName.ToString()
            : null;
    }

    public static async Task<VirtualDisplayController> OpenAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        int lastResult;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lastResult = ScreenBridgeOpenDisplayControl(out IntPtr handle);
            if (lastResult >= 0)
            {
                var controller = new VirtualDisplayController(handle);
                try
                {
                    controller.DriverVersion = controller.QueryVersion();
                    return controller;
                }
                catch
                {
                    controller.Dispose();
                    throw;
                }
            }
            if (!IsInterfaceUnavailable(lastResult))
            {
                throw new COMException(
                    $"無法開啟 ScreenBridge 顯示驅動介面"
                    + $"（0x{lastResult:X8}）。",
                    lastResult);
            }
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        throw new COMException(
            $"找不到可用的 ScreenBridge 顯示驅動介面（0x{lastResult:X8}）。",
            lastResult);
    }

    public static bool IsInterfaceUnavailable(int hresult)
    {
        return hresult is ErrorFileNotFoundHResult
            or ErrorNotReadyHResult
            or ErrorNoSuchDeviceHResult
            or ErrorDeviceNotConnectedHResult
            or ErrorNotFoundHResult;
    }

    public async Task<int> AddMonitorAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken,
        int nativeWidth = 0,
        int nativeHeight = 0,
        int physicalWidthMm = 0,
        int physicalHeightMm = 0)
    {
        ThrowIfDisposed();
        if ((nativeWidth == 0) != (nativeHeight == 0)
            || nativeWidth < 0
            || nativeHeight < 0
            || nativeWidth > 8192
            || nativeHeight > 8192
            || (nativeWidth != 0
                && (nativeWidth < 320
                    || nativeHeight < 320
                    || (nativeWidth & 1) != 0
                    || (nativeHeight & 1) != 0)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(nativeWidth));
        }
        if ((physicalWidthMm == 0) != (physicalHeightMm == 0)
            || physicalWidthMm < 0
            || physicalHeightMm < 0
            || physicalWidthMm > 2000
            || physicalHeightMm > 2000
            || (physicalWidthMm != 0
                && (physicalWidthMm < 10
                    || physicalHeightMm < 10)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(physicalWidthMm));
        }
        DateTime deadline = DateTime.UtcNow + timeout;
        int result;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = ScreenBridgeAddMonitor(
                _handle,
                checked((uint)nativeWidth),
                checked((uint)nativeHeight),
                checked((uint)physicalWidthMm),
                checked((uint)physicalHeightMm),
                out uint monitorIndex);
            if (result >= 0)
            {
                int index = checked((int)monitorIndex);
                if (!_monitorIndices.Add(index))
                {
                    throw new InvalidOperationException(
                        "目前安裝的 ScreenBridge 驅動只回傳既有螢幕。"
                        + "請重新安裝新版多螢幕驅動。");
                }
                return index;
            }
            if (result != ErrorNotReadyHResult)
            {
                break;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        while (DateTime.UtcNow < deadline);

        throw new COMException(
            $"ScreenBridge 驅動拒絕新增螢幕（0x{result:X8}）。",
            result);
    }

    public int GetNextAvailableMonitorIndex()
    {
        ThrowIfDisposed();
        for (int index = 0; index < MaximumMonitors; index++)
        {
            if (!_monitorIndices.Contains(index))
            {
                return index;
            }
        }
        throw new InvalidOperationException(
            "All ScreenBridge monitor slots are already in use.");
    }

    public void RemoveMonitor(int monitorIndex)
    {
        if (_handle == IntPtr.Zero || !_monitorIndices.Contains(monitorIndex))
        {
            return;
        }

        int result = ScreenBridgeRemoveMonitor(
            _handle,
            checked((uint)monitorIndex));
        if (result < 0)
        {
            throw new COMException(
                $"ScreenBridge 驅動拒絕移除螢幕（0x{result:X8}）。",
                result);
        }
        _monitorIndices.Remove(monitorIndex);
    }

    public void ReplaceMonitor(
        int monitorIndex,
        int nativeWidth,
        int nativeHeight,
        int physicalWidthMm,
        int physicalHeightMm)
    {
        ThrowIfDisposed();
        int width = nativeWidth;
        int height = nativeHeight;
        if (!_monitorIndices.Contains(monitorIndex))
        {
            throw new InvalidOperationException(
                "這個 ScreenBridge 顯示器不屬於目前的控制工作階段。");
        }
        if ((width == 0) != (height == 0)
            || width < 0
            || height < 0
            || width > 8192
            || height > 8192
            || (width != 0
                && (width < 320
                    || height < 320
                    || (width & 1) != 0
                    || (height & 1) != 0)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(width),
                "原生解析度必須同時為 0，或是 "
                    + "320～8192 之間的偶數尺寸。");
        }

        if ((physicalWidthMm == 0) != (physicalHeightMm == 0)
            || physicalWidthMm < 0
            || physicalHeightMm < 0
            || physicalWidthMm > 2000
            || physicalHeightMm > 2000
            || (physicalWidthMm != 0
                && (physicalWidthMm < 10
                    || physicalHeightMm < 10)))
        {
            throw new ArgumentOutOfRangeException(
                nameof(physicalWidthMm));
        }

        int result = ScreenBridgeReplaceMonitor(
            _handle,
            checked((uint)monitorIndex),
            checked((uint)width),
            checked((uint)height),
            checked((uint)physicalWidthMm),
            checked((uint)physicalHeightMm));
        if (result < 0)
        {
            throw new COMException(
                $"ScreenBridge 驅動無法加入 {width}×{height} "
                    + $"原生解析度（0x{result:X8}）。",
                result);
        }
    }

    private Version QueryVersion()
    {
        int result = ScreenBridgeQueryDisplayDriverVersion(
            _handle,
            out uint encodedVersion);
        if (result < 0)
        {
            throw new COMException(
                $"無法查詢 ScreenBridge 顯示驅動版本（0x{result:X8}）。",
                result);
        }

        int major = checked((int)(encodedVersion >> 16));
        int minor = checked((int)(encodedVersion & 0xffff));
        return new Version(major, minor);
    }

    private void ThrowIfDisposed()
    {
        if (_handle == IntPtr.Zero)
        {
            throw new ObjectDisposedException(nameof(VirtualDisplayController));
        }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }
        // Windows persists multi-monitor Connectivity state as each output is
        // unplugged. Remove the newest/highest connector first so the
        // surviving connector identities are not remapped during shutdown.
        foreach (int monitorIndex in _monitorIndices
                     .OrderByDescending(index => index)
                     .ToArray())
        {
            _ = ScreenBridgeRemoveMonitor(
                _handle,
                checked((uint)monitorIndex));
        }
        _monitorIndices.Clear();
        ScreenBridgeCloseDisplayControl(_handle);
        _handle = IntPtr.Zero;
        GC.SuppressFinalize(this);
    }

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeGetDisplayGpuName(
        [MarshalAs(UnmanagedType.LPWStr)] string monitorDevicePath,
        [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder gpuName,
        uint gpuNameLength);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeOpenDisplayControl(
        out IntPtr controlHandle);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeAddMonitor(
        IntPtr controlHandle,
        uint nativeWidth,
        uint nativeHeight,
        uint physicalWidthMm,
        uint physicalHeightMm,
        out uint monitorIndex);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeRemoveMonitor(
        IntPtr controlHandle,
        uint monitorIndex);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeReplaceMonitor(
        IntPtr controlHandle,
        uint monitorIndex,
        uint nativeWidth,
        uint nativeHeight,
        uint physicalWidthMm,
        uint physicalHeightMm);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeQueryDisplayDriverVersion(
        IntPtr controlHandle,
        out uint version);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern void ScreenBridgeCloseDisplayControl(
        IntPtr controlHandle);
}
