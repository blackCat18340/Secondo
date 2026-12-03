using Secondo.Windows;

namespace Secondo.App;

/// <summary>
/// Carries what ScreenBridge (the name before 0.9.0's rename) saved over to the
/// Secondo names, once, before anything opens them.
/// </summary>
internal static class LegacyDataMigration
{
    private static readonly (string Legacy, string Current)[] Credentials =
    [
        ("ScreenBridge/VirtualDeck/Spotify", "Secondo/VirtualDeck/Spotify"),
        ("ScreenBridge/VirtualDeck/SpotifyProtocol", "Secondo/VirtualDeck/SpotifyProtocol"),
        ("ScreenBridge.SmartHome", "Secondo.SmartHome"),
    ];

    /// <returns>What was moved, for the log; empty when there was nothing to do.</returns>
    internal static string Run()
    {
        var done = new List<string>();
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string legacy = Path.Combine(local, "ScreenBridge");
        string current = Path.Combine(local, "Secondo");
        if (Directory.Exists(legacy))
        {
            try
            {
                if (!Directory.Exists(current))
                {
                    Directory.Move(legacy, current);
                    done.Add("settings folder moved");
                }
                else
                {
                    // Something made the new folder first (a tool, a test run);
                    // bring over what it does not have instead of skipping it all.
                    foreach (string entry in Directory.EnumerateFileSystemEntries(legacy))
                    {
                        string target = Path.Combine(current, Path.GetFileName(entry));
                        if (File.Exists(target) || Directory.Exists(target)) continue;
                        if (Directory.Exists(entry)) Directory.Move(entry, target);
                        else File.Move(entry, target);
                        done.Add($"{Path.GetFileName(entry)} moved");
                    }
                    if (!Directory.EnumerateFileSystemEntries(legacy).Any()) Directory.Delete(legacy);
                }
                RepointSavedPaths(legacy, current, done);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                done.Add($"settings left at {legacy}: {error.Message}");
            }
        }
        foreach ((string from, string to) in Credentials)
        {
            if (CredentialVault.Read(to) != null || CredentialVault.Read(from) is not { } data) continue;
            CredentialVault.Write(to, data);
            CredentialVault.Delete(from);
            done.Add($"{to} moved");
        }
        return string.Join("; ", done);
    }

    /// <summary>
    /// Layouts keep full paths to the pictures, sounds and icons copied into
    /// the data folder, so after the move they have to name the new one.
    /// </summary>
    private static void RepointSavedPaths(string legacy, string current, List<string> done)
    {
        // The files are JSON, which writes every backslash twice.
        string from = legacy.Replace(@"\", @"\\") + @"\\";
        string to = current.Replace(@"\", @"\\") + @"\\";
        foreach (string file in Directory.EnumerateFiles(current, "*.json"))
        {
            string text = File.ReadAllText(file);
            string repointed = text.Replace(from, to, StringComparison.OrdinalIgnoreCase);
            if (repointed == text) continue;
            File.WriteAllText(file, repointed);
            done.Add($"{Path.GetFileName(file)} repointed");
        }
    }
}
