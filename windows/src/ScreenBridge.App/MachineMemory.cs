using System;
using System.Runtime.InteropServices;

namespace ScreenBridge.App;

/// <summary>
/// How much memory this machine has, in gigabytes.
/// </summary>
/// <remarks>
/// A memory key's scale only means something against the memory that is
/// actually fitted: a 64 GB ceiling on a 16 GB machine leaves the bar a
/// quarter full forever, and on a 128 GB machine it pegs.
/// </remarks>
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
            // ponytail: the documented fallback is the old 64 GB guess.
            return 64;
        }
        double gigabytes = status.TotalPhysical / (1024d * 1024d * 1024d);
        // Windows reports slightly less than the fitted amount, because
        // firmware keeps some. Round up to the nearest sensible step so a
        // 32 GB machine says 32 rather than 31.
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
