using System.Runtime.InteropServices;
using System.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static class VirtualDeckForegroundApplication
{
    internal static string Name()
    {
        nint window = GetForegroundWindow();
        if (window == 0)
        {
            return string.Empty;
        }
        _ = GetWindowThreadProcessId(window, out uint processId);
        try
        {
            using Process process = Process.GetProcessById(
                checked((int)processId));
            return process.ProcessName;
        }
        catch (Exception error) when (
            error is ArgumentException
                or InvalidOperationException
                or System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }

    internal static bool Matches(string configured, string foreground)
    {
        string expected = Path.GetFileNameWithoutExtension(
            configured.Trim());
        return expected.Length > 0
            && foreground.Equals(
                expected,
                StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint processId);
}
