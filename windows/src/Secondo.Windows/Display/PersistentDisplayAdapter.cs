using System.Runtime.InteropServices;

namespace Secondo.Windows.Display;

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
            int createResult = SecondoCreateAdapter(out IntPtr nativeHandle);
            return (createResult, nativeHandle);
        }).ConfigureAwait(false);

        if (result < 0)
        {
            throw new COMException(
                $"Windows PnP 建立 Secondo 顯示轉接器失敗（0x{result:X8}）。",
                result);
        }
        return new PersistentDisplayAdapter(handle);
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            SecondoCloseAdapter(_handle);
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
        int result = SecondoPrepareAdapterRemoval(_handle);
        if (result < 0)
        {
            throw new COMException(
                "Windows PnP could not prepare the Secondo display "
                    + $"adapter for removal (0x{result:X8}).",
                result);
        }
    }

    [DllImport("Secondo.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int SecondoCreateAdapter(
        out IntPtr displayHandle);

    [DllImport("Secondo.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern void SecondoCloseAdapter(
        IntPtr displayHandle);

    [DllImport("Secondo.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int SecondoPrepareAdapterRemoval(
        IntPtr displayHandle);
}
