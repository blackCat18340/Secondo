using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace ScreenBridge.App;

/// <summary>
/// Icon packs from the Stream Deck Marketplace. A pack is a zip of images
/// with a manifest, and nothing in it is licensed to Elgato's software, so
/// the ones a person has downloaded work here as they are.
/// </summary>
internal static class StreamDeckIconPackImporter
{
    private static readonly string[] Pictures =
        [".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp"];

    internal sealed record Icon(string Name, string Path);

    /// <summary>Where imported packs live, one folder each.</summary>
    internal static string Root => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "icon-packs");

    /// <summary>
    /// Unpacks a .streamDeckIconPack and returns what it holds. The images
    /// are kept on disk so a key can point at one without the layout file
    /// swelling by a few hundred pictures.
    /// </summary>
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
            // A pack often carries both "icon.png" and "icon@2x.png"; the
            // larger one is the one worth keeping.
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

    /// <summary>Every pack already imported, for the picker.</summary>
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

    /// <summary>
    /// The names a pack gives its icons, when it bothers to. Most packs list
    /// them in a manifest; some only have filenames.
    /// </summary>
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
            // A pack without a readable manifest still has its files.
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
