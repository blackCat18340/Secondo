using System.Management;

namespace ScreenBridge.Windows;

/// <summary>
/// The screen's brightness. Laptop panels expose this through WMI; a desktop
/// monitor on a cable usually does not, and says so rather than failing
/// quietly.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class DisplayBrightness
{
    private const string Scope = "root\\WMI";

    /// <summary>
    /// Moves the brightness by <paramref name="delta"/> points, or puts it at
    /// <paramref name="level"/>. Returns where it ended, 0 to 100.
    /// </summary>
    public static int Apply(int? level, int delta)
    {
        int current = Current();
        int target = level is int wanted
            ? Math.Clamp(wanted, 0, 100)
            : Math.Clamp(current + delta, 0, 100);
        Set(target);
        return target;
    }

    public static int Current()
    {
        if (Ddc.Read() is int cable)
        {
            return cable;
        }
        try
        {
            using var searcher = new ManagementObjectSearcher(
                Scope,
                "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (ManagementBaseObject monitor in searcher.Get())
            {
                using (monitor)
                {
                    return Convert.ToInt32(
                        monitor["CurrentBrightness"],
                        System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
        catch (ManagementException error)
        {
            throw Unsupported(error);
        }
        throw Unsupported(null);
    }

    private static void Set(int level)
    {
        if (Ddc.Write(level))
        {
            return;
        }
        try
        {
            using var searcher = new ManagementObjectSearcher(
                Scope,
                "SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (ManagementBaseObject method in searcher.Get())
            {
                using (method)
                {
                    ((ManagementObject)method).InvokeMethod(
                        "WmiSetBrightness",
                        [(uint)1, (byte)level]);
                    return;
                }
            }
        }
        catch (ManagementException error)
        {
            throw Unsupported(error);
        }
        throw Unsupported(null);
    }

    /// <summary>
    /// The monitor control protocol that runs over the display cable. This
    /// is how a desktop monitor is dimmed; WMI only reaches laptop panels.
    /// </summary>
    private static class Ddc
    {
        internal static int? Read()
        {
            foreach (Physical monitor in Monitors())
            {
                using (monitor)
                {
                    if (GetMonitorBrightness(
                            monitor.Handle,
                            out uint minimum,
                            out uint current,
                            out uint maximum)
                        && maximum > minimum)
                    {
                        return (int)Math.Round(
                            (current - minimum) * 100.0 / (maximum - minimum));
                    }
                }
            }
            return null;
        }

        internal static bool Write(int level)
        {
            bool any = false;
            foreach (Physical monitor in Monitors())
            {
                using (monitor)
                {
                    if (!GetMonitorBrightness(
                            monitor.Handle,
                            out uint minimum,
                            out uint current,
                            out uint maximum)
                        || maximum <= minimum)
                    {
                        continue;
                    }
                    _ = current;
                    uint target = (uint)Math.Round(
                        minimum + ((maximum - minimum) * level / 100.0));
                    any |= SetMonitorBrightness(monitor.Handle, target);
                }
            }
            return any;
        }

        private static IEnumerable<Physical> Monitors()
        {
            var handles = new List<nint>();
            bool Collect(nint monitor, nint _, nint __, nint ___)
            {
                handles.Add(monitor);
                return true;
            }
            if (!EnumDisplayMonitors(0, 0, Collect, 0))
            {
                yield break;
            }
            foreach (nint screen in handles)
            {
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(
                        screen,
                        out uint count)
                    || count == 0)
                {
                    continue;
                }
                var found = new PhysicalMonitor[count];
                if (!GetPhysicalMonitorsFromHMONITOR(screen, count, found))
                {
                    continue;
                }
                foreach (PhysicalMonitor physical in found)
                {
                    yield return new Physical(physical);
                }
            }
        }

        private sealed class Physical(PhysicalMonitor monitor) : IDisposable
        {
            internal nint Handle { get; } = monitor.Handle;

            public void Dispose()
            {
                _ = DestroyPhysicalMonitor(Handle);
            }
        }

        [System.Runtime.InteropServices.StructLayout(
            System.Runtime.InteropServices.LayoutKind.Sequential,
            CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        internal struct PhysicalMonitor
        {
            internal nint Handle;

            [System.Runtime.InteropServices.MarshalAs(
                System.Runtime.InteropServices.UnmanagedType.ByValTStr,
                SizeConst = 128)]
            internal string Description;
        }

        private delegate bool MonitorCallback(
            nint monitor,
            nint context,
            nint rectangle,
            nint data);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(
            nint device,
            nint clip,
            MonitorCallback callback,
            nint data);

        [System.Runtime.InteropServices.DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(
            nint monitor,
            out uint count);

        [System.Runtime.InteropServices.DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(
            nint monitor,
            uint count,
            [System.Runtime.InteropServices.Out] PhysicalMonitor[] monitors);

        [System.Runtime.InteropServices.DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(
            nint monitor,
            out uint minimum,
            out uint current,
            out uint maximum);

        [System.Runtime.InteropServices.DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(
            nint monitor,
            uint brightness);

        [System.Runtime.InteropServices.DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitor(nint monitor);
    }

    private static InvalidOperationException Unsupported(Exception? inner)
    {
        return new InvalidOperationException(
            "This display will not report its brightness. Laptop panels "
            + "answer through Windows; a monitor answers over the cable only "
            + "if DDC/CI is switched on in its own menu.",
            inner);
    }
}
