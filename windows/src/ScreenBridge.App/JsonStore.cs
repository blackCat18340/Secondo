using System.Text.Json;

namespace ScreenBridge.App;

/// <summary>
/// Atomic JSON read/write shared by every ScreenBridge settings file. A
/// corrupt or unreadable file is logged and then treated as absent, so a bad
/// file falls back to defaults instead of blocking startup.
/// </summary>
internal static class JsonStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    internal static string PathFor(string fileName)
    {
        return Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            fileName);
    }

    /// <summary>
    /// Returns null when the file is missing, unreadable, or malformed.
    /// </summary>
    internal static T? Read<T>(string path)
        where T : class
    {
        string? json = ReadText(path);
        if (json == null)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (JsonException error)
        {
            ReportUnreadable(path, error);
            return null;
        }
    }

    /// <summary>
    /// Raw text, for stores that inspect the format version before picking a
    /// shape. Null on the same failures as <see cref="Read{T}"/>.
    /// </summary>
    internal static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException)
        {
            ReportUnreadable(path, error);
            return null;
        }
    }

    /// <summary>
    /// Writes through a temporary file so a crash mid-write cannot truncate
    /// the previous settings.
    /// </summary>
    internal static void Write<T>(string path, T value)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException(
                "The ScreenBridge settings directory is unavailable.");
        Directory.CreateDirectory(directory);
        string temporaryPath = path + ".tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(value, WriteOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }

    private static void ReportUnreadable(string path, Exception error)
    {
        DiagnosticLog.Warning(
            "SettingsUnreadable",
            $"{Path.GetFileName(path)} could not be read "
                + $"({error.GetType().Name}: {error.Message}). "
                + "Falling back to defaults.");
    }
}
