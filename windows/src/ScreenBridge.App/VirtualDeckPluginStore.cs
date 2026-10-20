using System.IO.Compression;
using System.Text.Json;
using PluginManifest = ScreenBridge.Protocol.VirtualDeckPluginManifest;

namespace ScreenBridge.App;

internal sealed record VirtualDeckPluginInfo(
    string Id,
    string Name,
    string Version,
    string Directory,
    string Format,
    IReadOnlyList<VirtualDeckPluginActionInfo> Actions)
{
    /// <summary>"1.4.0 · Stream Deck package", under the plugin's name.</summary>
    public string Origin => Format.Length == 0
        ? Version
        : $"{Version} · {Format}";

    /// <summary>How many actions this plugin put in the library.</summary>
    public string ActionSummary => LocalizationManager.Text(
        $"{Actions.Count} 個動作",
        Actions.Count == 1 ? "1 action" : $"{Actions.Count} actions");
}

internal sealed record VirtualDeckPluginActionInfo(
    string Id,
    string Name,
    string Icon,
    string PropertyInspector);

internal static class VirtualDeckPluginStore
{
    private const long MaximumPackageBytes = 64L * 1024 * 1024;
    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "DeckPlugins");

    internal static IReadOnlyList<VirtualDeckPluginInfo> LoadAll(string? root = null)
    {
        root = Path.GetFullPath(root ?? Root);
        if (!Directory.Exists(root))
        {
            return [];
        }
        var plugins = new List<VirtualDeckPluginInfo>();
        foreach (string directory in Directory.EnumerateDirectories(root).Where(directory => !Path.GetFileName(directory).StartsWith('.')))
        {
            try
            {
                PluginManifest manifest = ReadManifest(
                    Path.Combine(directory, "manifest.json"));
                plugins.Add(ToInfo(manifest, directory));
            }
            catch (Exception error) when (error is IOException
                or UnauthorizedAccessException
                or JsonException or InvalidDataException)
            {
                DiagnosticLog.Warning(
                    "VirtualDeckPluginIgnored",
                    $"Ignored invalid Deck plugin '{directory}': "
                        + error.Message);
            }
        }
        return plugins.OrderBy(plugin => plugin.Name).ToArray();
    }

    internal static VirtualDeckPluginInfo Install(string packagePath, string? root = null)
    {
        root = Path.GetFullPath(root ?? Root);
        using FileStream input = File.OpenRead(packagePath);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        ZipArchiveEntry manifestEntry = archive.Entries.FirstOrDefault(entry =>
                entry.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
            ?? archive.Entries.FirstOrDefault(entry =>
                entry.FullName.EndsWith(
                    ".sdPlugin/manifest.json",
                    StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(
                "The plugin package has no manifest.");
        string packagePrefix = manifestEntry.FullName[..^"manifest.json".Length];
        if (archive.Entries.Count > 2048 || manifestEntry.Length > 1024 * 1024
            || archive.Entries.Select(entry => entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != archive.Entries.Count)
            throw new InvalidDataException("The plugin package is invalid.");
        PluginManifest manifest;
        using (Stream stream = manifestEntry.Open())
        {
            using var reader = new StreamReader(stream);
            manifest = PluginManifest.Parse(reader.ReadToEnd(), packagePrefix);
        }
        long total = archive.Entries.Sum(entry => entry.Length);
        if (total > MaximumPackageBytes)
        {
            throw new InvalidDataException("The plugin package is too large.");
        }

        Directory.CreateDirectory(root);
        string temporary = Path.Combine(
            root,
            ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string prefix = Path.GetFullPath(temporary)
                + Path.DirectorySeparatorChar;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (!entry.FullName.StartsWith(
                        packagePrefix,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string relative = entry.FullName[packagePrefix.Length..];
                if (relative.Length == 0 || relative.EndsWith('/'))
                {
                    continue;
                }
                string destination = Path.GetFullPath(
                    Path.Combine(temporary, relative));
                if (!destination.StartsWith(
                        prefix,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "The plugin package contains an unsafe path.");
                }
                Directory.CreateDirectory(
                    Path.GetDirectoryName(destination)!);
                using Stream source = entry.Open();
                using FileStream output = File.Create(destination);
                source.CopyTo(output);
            }
            string executable = Path.GetFullPath(
                Path.Combine(temporary, manifest.EntryPoint));
            if (!executable.StartsWith(
                    prefix,
                    StringComparison.OrdinalIgnoreCase)
                || !File.Exists(executable))
            {
                throw new InvalidDataException(
                    "The plugin executable is missing.");
            }
            string target = ChildDirectory(root, manifest.PluginId);
            string backup = ChildDirectory(root, ".backup-" + Guid.NewGuid().ToString("N"));
            bool replaced = Directory.Exists(target);
            if (replaced) Directory.Move(target, backup);
            try { Directory.Move(temporary, target); }
            catch
            {
                if (replaced) Directory.Move(backup, target);
                throw;
            }
            if (replaced) Directory.Delete(backup, recursive: true);
            return ToInfo(manifest, target);
        }
        finally
        {
            if (Directory.Exists(temporary))
            {
                Directory.Delete(temporary, recursive: true);
            }
        }
    }

    internal static void Remove(VirtualDeckPluginInfo plugin, string? root = null)
    {
        root = Path.GetFullPath(root ?? Root);
        string target = Path.GetFullPath(plugin.Directory);
        if (!target.Equals(ChildDirectory(root, plugin.Id), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Invalid plugin path.");
        }
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
    }

    private static string ChildDirectory(string root, string name)
    {
        string target = Path.GetFullPath(Path.Combine(root, name));
        if (!Path.GetDirectoryName(target)!.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid plugin path.");
        return target;
    }

    private static PluginManifest ReadManifest(string path)
    {
        return PluginManifest.Parse(File.ReadAllText(path), Path.GetDirectoryName(path)!);
    }

    private static VirtualDeckPluginInfo ToInfo(
        PluginManifest manifest,
        string directory)
    {
        return new VirtualDeckPluginInfo(
            manifest.PluginId,
            manifest.Name,
            manifest.Version,
            directory,
            manifest.IsStreamDeck ? "Stream Deck" : "ScreenBridge",
            manifest.Actions.Select(action =>
                new VirtualDeckPluginActionInfo(
                    action.ActionId,
                    action.Name,
                    action.Icon,
                    action.PropertyInspectorPath))
                .ToArray());
    }

}
