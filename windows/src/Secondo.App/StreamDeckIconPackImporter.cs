using System.IO.Compression;

namespace Secondo.App;

internal static class StreamDeckIconPackImporter
{
    private static readonly string[] Pictures =
        [".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp"];

    internal sealed record Icon(string Name, string Path);

    internal static string Root => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Secondo",
        "icon-packs");

    internal static IReadOnlyList<Icon> Import(string path)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        string destination = System.IO.Path.Combine(Root, Safe(name));
        Directory.CreateDirectory(destination);
        using ZipArchive archive = ZipFile.OpenRead(path);
        var found = new List<Icon>();
        Dictionary<string, string> named = Names(archive);

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string extension = System.IO.Path.GetExtension(entry.FullName);
            if (entry.Length == 0
                || !Pictures.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }
            string file = System.IO.Path.GetFileName(entry.FullName);
            string target = System.IO.Path.Combine(destination, Safe(file));
            if (File.Exists(target) && new FileInfo(target).Length >= entry.Length)
            {
                continue;
            }
            entry.ExtractToFile(target, overwrite: true);
            string key = System.IO.Path.GetFileNameWithoutExtension(file)
                .Replace("@2x", string.Empty, StringComparison.OrdinalIgnoreCase);
            found.Add(new Icon(
                named.TryGetValue(key, out string? label) ? label : Pretty(key),
                target));
        }
        if (found.Count == 0)
        {
            throw new InvalidDataException(
                "That file holds no icons. A Stream Deck icon pack is a zip "
                + "of images.");
        }
        return found
            .GroupBy(icon => icon.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(icon => icon.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    internal static IReadOnlyList<Icon> Installed()
    {
        var found = new List<Icon>();
        if (!Directory.Exists(Root))
        {
            return found;
        }
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            string pack = System.IO.Path.GetFileName(directory);
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (!Pictures.Contains(
                        System.IO.Path.GetExtension(file),
                        StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
                found.Add(new Icon(
                    Pretty(System.IO.Path.GetFileNameWithoutExtension(file))
                        + "  ·  " + pack,
                    file));
            }
        }
        found.Sort((left, right) => string.Compare(
            left.Name,
            right.Name,
            StringComparison.CurrentCultureIgnoreCase));
        return found;
    }

    private static Dictionary<string, string> Names(ZipArchive archive)
    {
        var names = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        ZipArchiveEntry? manifest = archive.Entries.FirstOrDefault(entry =>
            entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
        if (manifest == null)
        {
            return names;
        }
        try
        {
            using Stream stream = manifest.Open();
            using JsonDocument document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("Icons", out JsonElement icons)
                || icons.ValueKind != JsonValueKind.Array)
            {
                return names;
            }
            foreach (JsonElement icon in icons.EnumerateArray())
            {
                if (icon.TryGetProperty("Path", out JsonElement file)
                    && file.GetString() is string relative
                    && icon.TryGetProperty("Name", out JsonElement label)
                    && label.GetString() is string title)
                {
                    names[System.IO.Path.GetFileNameWithoutExtension(relative)] =
                        title;
                }
            }
        }
        catch (Exception error) when (
            error is JsonException or InvalidDataException or IOException)
        {
        }
        return names;
    }

    private static string Pretty(string file)
    {
        return file.Replace('_', ' ').Replace('-', ' ').Trim();
    }

    private static string Safe(string name)
    {
        foreach (char invalid in System.IO.Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }
        return name.Length == 0 ? "pack" : name;
    }
}
