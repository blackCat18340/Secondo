using System.Reflection;

namespace Secondo.Protocol;

public static class SecondoVersion
{
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        string? informationalVersion = typeof(SecondoVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        return informationalVersion?
            .Split('+', 2, StringSplitOptions.TrimEntries)[0]
            ?? typeof(SecondoVersion).Assembly.GetName().Version?
                .ToString(3)
            ?? "0.0.0";
    }
}
