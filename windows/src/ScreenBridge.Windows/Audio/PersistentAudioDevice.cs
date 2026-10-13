using System.Runtime.InteropServices;

namespace ScreenBridge.Windows.Audio;

public sealed class PersistentAudioDevice : IDisposable
{
    private IntPtr _handle;

    private PersistentAudioDevice(IntPtr handle)
    {
        _handle = handle;
    }

    public static async Task<PersistentAudioDevice> CreateAsync()
    {
        (int result, IntPtr handle) = await Task.Run(() =>
        {
            int createResult = ScreenBridgeCreateAudioDevice(
                out IntPtr nativeHandle);
            return (createResult, nativeHandle);
        }).ConfigureAwait(false);

        if (result < 0)
        {
            throw new COMException(
                "Windows could not create the ScreenBridge virtual audio "
                    + $"device (0x{result:X8}).",
                result);
        }
        return new PersistentAudioDevice(handle);
    }

    public void RemoveOnClose()
    {
        if (_handle == IntPtr.Zero)
        {
            throw new ObjectDisposedException(nameof(PersistentAudioDevice));
        }
        int result = ScreenBridgePrepareAudioDeviceRemoval(_handle);
        if (result < 0)
        {
            throw new COMException(
                "Windows could not prepare the ScreenBridge virtual audio "
                    + $"device for removal (0x{result:X8}).",
                result);
        }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            ScreenBridgeCloseAudioDevice(_handle);
            _handle = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgeCreateAudioDevice(
        out IntPtr audioHandle);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern void ScreenBridgeCloseAudioDevice(
        IntPtr audioHandle);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(
        DllImportSearchPath.AssemblyDirectory
        | DllImportSearchPath.System32)]
    private static extern int ScreenBridgePrepareAudioDeviceRemoval(
        IntPtr audioHandle);
}
