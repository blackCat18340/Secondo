using System.Runtime.InteropServices;

namespace ScreenBridge.Host.Network;

internal sealed class WirelessStreamingMode : IDisposable
{
    private const uint ErrorSuccess = 0;
    private const uint WlanClientVersion = 2;
    private const int MediaStreamingModeOpcode = 3;

    private IntPtr _clientHandle;

    private WirelessStreamingMode(IntPtr clientHandle)
    {
        _clientHandle = clientHandle;
    }

    internal static WirelessStreamingMode? TryEnable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        uint result = WlanOpenHandle(
            WlanClientVersion,
            IntPtr.Zero,
            out _,
            out IntPtr clientHandle);
        if (result != ErrorSuccess || clientHandle == IntPtr.Zero)
        {
            return null;
        }

        var mode = new WirelessStreamingMode(clientHandle);
        IntPtr interfaceList = IntPtr.Zero;
        try
        {
            result = WlanEnumInterfaces(
                clientHandle,
                IntPtr.Zero,
                out interfaceList);
            if (result != ErrorSuccess || interfaceList == IntPtr.Zero)
            {
                mode.Dispose();
                return null;
            }

            int count = Marshal.ReadInt32(interfaceList);
            int itemSize = Marshal.SizeOf<WlanInterfaceInfo>();
            IntPtr item = IntPtr.Add(interfaceList, sizeof(uint) * 2);
            int enabledInterfaces = 0;
            for (int index = 0; index < count; index++)
            {
                WlanInterfaceInfo info =
                    Marshal.PtrToStructure<WlanInterfaceInfo>(item);
                item = IntPtr.Add(item, itemSize);
                if (info.State != WlanInterfaceState.Connected)
                {
                    continue;
                }

                int enabled = 1;
                result = WlanSetInterface(
                    clientHandle,
                    ref info.InterfaceGuid,
                    MediaStreamingModeOpcode,
                    sizeof(int),
                    ref enabled,
                    IntPtr.Zero);
                if (result == ErrorSuccess)
                {
                    enabledInterfaces++;
                }
            }

            if (enabledInterfaces == 0)
            {
                mode.Dispose();
                return null;
            }
            return mode;
        }
        catch (Exception)
        {
            mode.Dispose();
            return null;
        }
        finally
        {
            if (interfaceList != IntPtr.Zero)
            {
                WlanFreeMemory(interfaceList);
            }
        }
    }

    public void Dispose()
    {
        IntPtr clientHandle = _clientHandle;
        _clientHandle = IntPtr.Zero;
        if (clientHandle != IntPtr.Zero)
        {
            WlanCloseHandle(clientHandle, IntPtr.Zero);
        }
    }

    private enum WlanInterfaceState
    {
        NotReady,
        Connected,
        AdHocNetworkFormed,
        Disconnecting,
        Disconnected,
        Associating,
        Discovering,
        Authenticating,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WlanInterfaceInfo
    {
        internal Guid InterfaceGuid;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        internal string? Description;

        internal WlanInterfaceState State;
    }

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanOpenHandle(
        uint clientVersion,
        IntPtr reserved,
        out uint negotiatedVersion,
        out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanEnumInterfaces(
        IntPtr clientHandle,
        IntPtr reserved,
        out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanSetInterface(
        IntPtr clientHandle,
        ref Guid interfaceGuid,
        int opcode,
        uint dataSize,
        ref int data,
        IntPtr reserved);

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WlanFreeMemory(IntPtr memory);

    [DllImport("wlanapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanCloseHandle(
        IntPtr clientHandle,
        IntPtr reserved);
}
