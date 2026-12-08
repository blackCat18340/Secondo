using System.Reflection;

namespace Secondo.Host.SmartHome;

internal static class SwitchBotSecrets
{
    internal static string ClientId { get; } = Read("SwitchBot.ClientId");
    internal static string ClientSecret { get; } = Read("SwitchBot.ClientSecret");
    internal static string CredentialKey { get; } = Read("SwitchBot.CredentialKey");
    internal static string CredentialIv { get; } = Read("SwitchBot.CredentialIv");

    private static string Read(string name) => typeof(SwitchBotSecrets).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(entry => entry.Key == name)?.Value ?? string.Empty;
}
