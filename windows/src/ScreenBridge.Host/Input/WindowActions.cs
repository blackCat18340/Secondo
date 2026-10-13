using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.ComponentModel;

namespace ScreenBridge.Host.Input;

/// <summary>
/// Acting on another program's window: closing it, bringing it forward so a
/// shortcut lands in it, and moving it. A deck key is pressed while some
/// other window has focus, so anything aimed at a named program has to find
/// and target that window itself.
/// </summary>
internal static class WindowActions
{
    private const uint SwRestore = 9;
    private const uint WmClose = 0x0010;

    /// <summary>
    /// The visible top-level windows, as the editor's pickers list them.
    /// </summary>
    internal static IReadOnlyList<(string Process, string Title)> Windows()
    {
        var found = new List<(string, string)>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }
            string title = TitleOf(handle);
            if (title.Length == 0)
            {
                return true;
            }
            found.Add((ProcessOf(handle), title));
            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Sends a chord to the window a target names, then hands focus back.
    /// Programs whose shortcuts only work while focused — a meeting running
    /// in a browser tab, for one — cannot be driven any other way.
    /// </summary>
    internal static void SendChordTo(string target, string chord)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new InvalidOperationException(
                "Name the window this shortcut should go to.");
        }
        nint window = Find(target)
            ?? throw new InvalidOperationException(
                $"No window matches '{target}'.");
        nint previous = GetForegroundWindow();
        Focus(window);
        try
        {
            VirtualDeckActionExecutor.SendChordPublic(chord);
        }
        finally
        {
            if (previous != 0 && previous != window)
            {
                Focus(previous);
            }
        }
    }

    /// <summary>
    /// Asks the window to close, which lets the program save and prompt, and
    /// never force-kills: a deck key must not lose someone's work.
    /// </summary>
    internal static void Close(string target)
    {
        nint window = Find(target)
            ?? throw new InvalidOperationException(
                $"No window matches '{target}'.");
        _ = PostMessage(window, WmClose, 0, 0);
    }

    /// <summary>Positions a window, including onto another display.</summary>
    internal static void Arrange(string target, string placement, int display)
    {
        nint window = Find(target)
            ?? throw new InvalidOperationException(
                $"No window matches '{target}'.");
        Focus(window);
        if (!GetWindowRect(window, out Rect current))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        Rect area = WorkArea(display, current);
        int width = area.Right - area.Left;
        int height = area.Bottom - area.Top;
        (int x, int y, int w, int h) = placement.Trim().ToLowerInvariant()
            switch
            {
                "left" => (area.Left, area.Top, width / 2, height),
                "right" =>
                    (area.Left + width / 2, area.Top, width / 2, height),
                "top" => (area.Left, area.Top, width, height / 2),
                "bottom" =>
                    (area.Left, area.Top + height / 2, width, height / 2),
                "maximize" => (area.Left, area.Top, width, height),
                "topleft" => (area.Left, area.Top, width / 2, height / 2),
                "topright" => (
                    area.Left + (width / 2), area.Top,
                    width / 2, height / 2),
                "bottomleft" => (
                    area.Left, area.Top + (height / 2),
                    width / 2, height / 2),
                "bottomright" => (
                    area.Left + (width / 2), area.Top + (height / 2),
                    width / 2, height / 2),
                _ => (
                    area.Left + ((width - (current.Right - current.Left)) / 2),
                    area.Top + ((height - (current.Bottom - current.Top)) / 2),
                    current.Right - current.Left,
                    current.Bottom - current.Top),
            };
        if (!MoveWindow(window, x, y, w, h, true))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>
    /// Puts a window exactly where it is asked for. The four numbers are
    /// pixels from the top left of the display, or fractions of it when they
    /// are written with a percent sign, so one key works on any screen.
    /// </summary>
    internal static void Place(string target, string geometry, int display)
    {
        nint window = Find(target)
            ?? throw new InvalidOperationException(
                $"No window matches '{target}'.");
        string[] parts = geometry.Split(
            [',', ' '],
            StringSplitOptions.RemoveEmptyEntries
                | StringSplitOptions.TrimEntries);
        if (parts.Length != 4)
        {
            throw new InvalidOperationException(
                "Write the position as x,y,width,height \u2014 in pixels, or "
                + "as percentages such as 0%,0%,50%,100%.");
        }
        Focus(window);
        if (!GetWindowRect(window, out Rect current))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        Rect area = WorkArea(display, current);
        int width = area.Right - area.Left;
        int height = area.Bottom - area.Top;
        int x = area.Left + Measure(parts[0], width);
        int y = area.Top + Measure(parts[1], height);
        int w = Math.Max(80, Measure(parts[2], width));
        int h = Math.Max(60, Measure(parts[3], height));
        if (!MoveWindow(window, x, y, w, h, true))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static int Measure(string value, int whole)
    {
        if (value.EndsWith('%')
            && double.TryParse(
                value[..^1],
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out double share))
        {
            return (int)Math.Round(whole * share / 100.0);
        }
        return int.TryParse(
            value,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out int pixels)
                ? pixels
                : throw new InvalidOperationException(
                    $"'{value}' is not a number of pixels or a percentage.");
    }

    /// <summary>
    /// The work area of a display, counted from 1 as the editor shows them;
    /// 0 or an unknown number means the display the window is already on.
    /// </summary>
    private static Rect WorkArea(int display, Rect window)
    {
        nint monitor = display > 0
            ? MonitorByIndex(display)
            : MonitorFromRect(ref window, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != 0 && GetMonitorInfo(monitor, ref info))
        {
            return info.WorkArea;
        }
        throw new InvalidOperationException("That display is not available.");
    }

    private static nint MonitorByIndex(int display)
    {
        var monitors = new List<nint>();
        _ = EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            monitors.Add(handle);
            return true;
        }, 0);
        return display <= monitors.Count ? monitors[display - 1] : 0;
    }

    /// <summary>
    /// Matches on the process name first and the title second, so "chrome"
    /// and "Meet" both find the same window.
    /// </summary>
    private static nint? Find(string target)
    {
        string wanted = target.Trim();
        nint match = 0;
        nint titleMatch = 0;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }
            string title = TitleOf(handle);
            if (title.Length == 0)
            {
                return true;
            }
            if (match == 0
                && ProcessOf(handle).Equals(
                    wanted,
                    StringComparison.OrdinalIgnoreCase))
            {
                match = handle;
            }
            if (titleMatch == 0
                && title.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                titleMatch = handle;
            }
            return match == 0 || titleMatch == 0;
        }, 0);
        nint found = match != 0 ? match : titleMatch;
        return found == 0 ? null : found;
    }

    private static void Focus(nint window)
    {
        _ = ShowWindow(window, SwRestore);
        _ = SetForegroundWindow(window);
        Thread.Sleep(60);
    }

    private static string TitleOf(nint window)
    {
        int length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return string.Empty;
        }
        var text = new StringBuilder(length + 1);
        _ = GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    private static string ProcessOf(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint id);
        try
        {
            return Process.GetProcessById((int)id).ProcessName;
        }
        catch (Exception error) when (
            error is ArgumentException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect WorkArea;
        public uint Flags;
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    private delegate bool EnumMonitorsProc(
        nint monitor,
        nint context,
        nint rect,
        nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint p);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(
        nint dc,
        nint clip,
        EnumMonitorsProc callback,
        nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        nint window,
        StringBuilder text,
        int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, uint command);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(
        nint window,
        uint message,
        nint wParam,
        nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(
        nint window,
        int x,
        int y,
        int width,
        int height,
        bool repaint);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref Rect rect, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(
        nint monitor,
        ref MonitorInfo info);
}
