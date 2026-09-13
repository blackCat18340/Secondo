using System.Reflection;

namespace ScreenBridge.Protocol;

public static class ScreenBridgeVersion
{
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        string? informationalVersion = typeof(ScreenBridgeVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return informationalVersion?
            .Split('+', 2, StringSplitOptions.TrimEntries)[0]
            ?? typeof(ScreenBridgeVersion).Assembly.GetName().Version?
                .ToString(3)
            ?? "0.0.0";
    }
}
