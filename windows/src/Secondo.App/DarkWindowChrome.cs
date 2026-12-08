using System.Windows.Interop;

namespace Secondo.App;

internal static class DarkWindowChrome
{
    private const int UseImmersiveDarkMode = 20;
    private const int WindowCornerPreference = 33;
    private const int SystemBackdropType = 38;
    private const int BorderColor = 34;
    private const int RoundCorners = 2;
    private const int AcrylicBackdrop = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int State, Flags, Color, Animation; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionData { public int Attribute; public IntPtr Data; public int Size; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);

    internal static void NoBackdrop(IntPtr handle)
    {
        int none = 1;
        _ = DwmSetWindowAttribute(handle, SystemBackdropType, ref none, sizeof(int));
        int square = 1;
        _ = DwmSetWindowAttribute(handle, WindowCornerPreference, ref square, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(handle, BorderColor, ref noBorder, sizeof(int));
        int size = Marshal.SizeOf<AccentPolicy>();
        IntPtr accent = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new AccentPolicy(), accent, false);
            var data = new CompositionData { Attribute = 19, Data = accent, Size = size };
            _ = SetWindowCompositionAttribute(handle, ref data);
        }
        finally { Marshal.FreeHGlobal(accent); }
    }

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
