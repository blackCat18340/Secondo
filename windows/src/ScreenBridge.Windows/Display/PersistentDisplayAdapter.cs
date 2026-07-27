using System.Runtime.InteropServices;

namespace ScreenBridge.Windows.Display;

public sealed class PersistentDisplayAdapter : IDisposable
{
    private IntPtr _handle;

    private PersistentDisplayAdapter(IntPtr handle)
    {
        _handle = handle;
    }

    public static async Task<PersistentDisplayAdapter> CreateAsync()
    {
        (int result, IntPtr handle) = await Task.Run(() =>
        {
            int createResult = ScreenBridgeCreateAdapter(out IntPtr nativeHandle);
            return (createResult, nativeHandle);
        }).ConfigureAwait(false);

        if (result < 0)
        {
            throw new COMException(
                $"Windows PnP 建立 ScreenBridge 顯示轉接器失敗（0x{result:X8}）。",
                result);
        }
        return new PersistentDisplayAdapter(handle);
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            ScreenBridgeCloseAdapter(_handle);
            _handle = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }

    public void RemoveOnClose()
    {
        if (_handle == IntPtr.Zero)
        {
            throw new ObjectDisposedException(
                nameof(PersistentDisplayAdapter));
        }
        int result = ScreenBridgePrepareAdapterRemoval(_handle);
        if (result < 0)
        {
            throw new COMException(
                "Windows PnP could not prepare the ScreenBridge display "
                    + $"adapter for removal (0x{result:X8}).",
                result);
        }
    }

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeCreateAdapter(
        out IntPtr displayHandle);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern void ScreenBridgeCloseAdapter(
        IntPtr displayHandle);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgePrepareAdapterRemoval(
        IntPtr displayHandle);
}
