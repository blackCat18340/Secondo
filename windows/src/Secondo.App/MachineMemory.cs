namespace Secondo.App;

internal static class MachineMemory
{
    private static double? _gigabytes;

    internal static double Gigabytes
    {
        get
        {
            _gigabytes ??= Read();
            return _gigabytes.Value;
        }
    }

    private static double Read()
    {
        var status = new MemoryStatus
        {
            Length = (uint)Marshal.SizeOf<MemoryStatus>(),
        };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
        {
            return 64;
        }
        double gigabytes = status.TotalPhysical / (1024d * 1024d * 1024d);
        return Math.Max(1, Math.Round(gigabytes / 2, MidpointRounding.AwayFromZero) * 2);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length;
        internal uint MemoryLoad;
        internal ulong TotalPhysical;
        internal ulong AvailablePhysical;
        internal ulong TotalPageFile;
        internal ulong AvailablePageFile;
        internal ulong TotalVirtual;
        internal ulong AvailableVirtual;
        internal ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);
}
