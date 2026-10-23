using System.Linq;
using System.Reflection;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// SwitchBot's own application credentials, as this build received them.
/// </summary>
/// <remarks>
/// Supplied by SwitchBotSecrets.targets from a file outside the repository
/// and carried as assembly metadata, so nothing here is written down in
/// version control. Empty on a build that was not given them, which is the
/// signal <see cref="SwitchBotAccount.CanSignIn"/> reads.
/// </remarks>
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
