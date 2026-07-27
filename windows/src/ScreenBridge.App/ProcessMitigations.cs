using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ScreenBridge.App;

internal static class ProcessMitigations
{
    private const int ProcessExtensionPointDisablePolicy = 6;
    private const uint DisableExtensionPoints = 1;

    [ModuleInitializer]
    internal static void Initialize()
    {
        var policy = new ExtensionPointDisablePolicy
        {
            Flags = DisableExtensionPoints,
        };
        _ = SetProcessMitigationPolicy(
            ProcessExtensionPointDisablePolicy,
            ref policy,
            (nuint)Marshal.SizeOf<ExtensionPointDisablePolicy>());
    }

    [DllImport(
        "kernel32.dll",
        ExactSpelling = true,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessMitigationPolicy(
        int mitigationPolicy,
        ref ExtensionPointDisablePolicy buffer,
        nuint length);

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtensionPointDisablePolicy
    {
        internal uint Flags;
    }
}
