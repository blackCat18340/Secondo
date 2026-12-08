using System.Collections.Concurrent;

namespace Secondo.App;

internal static class JsonStore
{
    private static readonly ConcurrentDictionary<string, byte> Unusable =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    internal static string PathFor(string fileName)
    {
        return Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "Secondo",
            fileName);
    }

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
            Reject(path, $"{error.GetType().Name}: {error.Message}");
            return null;
        }
    }

    internal static string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException)
        {
            Reject(path, $"{error.GetType().Name}: {error.Message}");
            return null;
        }
    }

    internal static void Reject(string path, string reason)
    {
        Unusable[Path.GetFullPath(path)] = 0;
        DiagnosticLog.Warning(
            "SettingsUnreadable",
            $"{Path.GetFileName(path)} could not be used ({reason}). "
                + "Falling back to defaults; the file is kept.");
    }

    internal static void Write<T>(string path, T value)
    {
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException(
                "The Secondo settings directory is unavailable.");
        Directory.CreateDirectory(directory);
        string full = Path.GetFullPath(path);
        if (Unusable.TryRemove(full, out _) && File.Exists(full))
        {
            string kept = $"{full}.unusable-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}";
            try
            {
                File.Move(full, kept);
            }
            catch (Exception error)
                when (error is IOException or UnauthorizedAccessException)
            {
                Unusable[full] = 0;
                throw;
            }
            DiagnosticLog.Warning(
                "SettingsKept",
                $"{Path.GetFileName(path)} was kept as "
                    + $"{Path.GetFileName(kept)} before new settings were written.");
        }
        string temporaryPath = path + ".tmp";
        using (var stream = new FileStream(
                   temporaryPath,
                   FileMode.Create,
                   FileAccess.Write,
                   FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, WriteOptions);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporaryPath, path, overwrite: true);
    }
}
