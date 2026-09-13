using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace ScreenBridge.App;

internal static class DarkWindowChrome
{
    private const int UseImmersiveDarkMode = 20;
    private const int WindowCornerPreference = 33;
    private const int SystemBackdropType = 38;
    private const int RoundCorners = 2;
    private const int AcrylicBackdrop = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    internal static void Apply(Window window, bool roundCorners = true)
    {
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int darkMode = 1;
        _ = DwmSetWindowAttribute(
            handle,
            UseImmersiveDarkMode,
            ref darkMode,
            sizeof(int));
        if (roundCorners)
        {
            int corners = RoundCorners;
            _ = DwmSetWindowAttribute(
                handle,
                WindowCornerPreference,
                ref corners,
                sizeof(int));
        }

        int backdrop = AcrylicBackdrop;
        if (DwmSetWindowAttribute(
                handle,
                SystemBackdropType,
                ref backdrop,
                sizeof(int)) == 0)
        {
            window.Background = Brushes.Transparent;
        }
    }
}
