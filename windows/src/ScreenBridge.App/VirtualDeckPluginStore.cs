using System.IO.Compression;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed record VirtualDeckPluginInfo(
    string Id,
    string Name,
    string Version,
    string Directory,
    string Format,
    IReadOnlyList<VirtualDeckPluginActionInfo> Actions);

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

    internal static IReadOnlyList<VirtualDeckPluginInfo> LoadAll()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }
        var plugins = new List<VirtualDeckPluginInfo>();
        foreach (string directory in Directory.EnumerateDirectories(Root))
        {
            try
            {
                PluginManifest manifest = ReadManifest(
                    Path.Combine(directory, "manifest.json"));
                plugins.Add(ToInfo(manifest, directory));
            }
            catch (Exception error) when (error is IOException
                or UnauthorizedAccessException
                or JsonException)
            {
                DiagnosticLog.Warning(
                    "VirtualDeckPluginIgnored",
                    $"Ignored invalid Deck plugin '{directory}': "
                        + error.Message);
            }
        }
        return plugins.OrderBy(plugin => plugin.Name).ToArray();
    }

    internal static VirtualDeckPluginInfo Install(string packagePath)
    {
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
        PluginManifest manifest;
        using (Stream stream = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<PluginManifest>(
                    stream,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    })
                ?? throw new InvalidDataException(
                    "The plugin manifest is invalid.");
        }
        ValidateManifest(manifest);
        long total = archive.Entries.Sum(entry => entry.Length);
        if (total > MaximumPackageBytes)
        {
            throw new InvalidDataException("The plugin package is too large.");
        }

        Directory.CreateDirectory(Root);
        string temporary = Path.Combine(
            Root,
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
                Path.Combine(temporary, Executable(manifest)));
            if (!executable.StartsWith(
                    prefix,
                    StringComparison.OrdinalIgnoreCase)
                || !File.Exists(executable))
            {
                throw new InvalidDataException(
                    "The plugin executable is missing.");
            }
            string target = Path.Combine(Root, PluginId(manifest));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
            Directory.Move(temporary, target);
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

    internal static void Remove(VirtualDeckPluginInfo plugin)
    {
        string target = Path.GetFullPath(plugin.Directory);
        string prefix = Path.GetFullPath(Root)
            + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Invalid plugin path.");
        }
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
    }

    private static PluginManifest ReadManifest(string path)
    {
        return JsonSerializer.Deserialize<PluginManifest>(
                File.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                })
            ?? throw new InvalidDataException("Invalid plugin manifest.");
    }

    private static void ValidateManifest(PluginManifest manifest)
    {
        string id = PluginId(manifest);
        string executable = Executable(manifest);
        if (!ValidId(id)
            || string.IsNullOrWhiteSpace(manifest.Name)
            || manifest.Name.Length > 100
            || string.IsNullOrWhiteSpace(manifest.Version)
            || manifest.Version.Length > 40
            || string.IsNullOrWhiteSpace(executable)
            || executable.Length > 260
            || manifest.Actions.Count > 128
            || manifest.Actions.Any(action =>
                !ValidId(ActionId(action))
                || string.IsNullOrWhiteSpace(action.Name)
                || action.Name.Length > 100))
        {
            throw new InvalidDataException("Invalid plugin manifest.");
        }
    }

    private static bool ValidId(string value)
    {
        return value.Length is > 0 and <= 100
            && value.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '-' or '_');
    }

    private static VirtualDeckPluginInfo ToInfo(
        PluginManifest manifest,
        string directory)
    {
        ValidateManifest(manifest);
        return new VirtualDeckPluginInfo(
            PluginId(manifest),
            manifest.Name,
            manifest.Version,
            directory,
            IsStreamDeck(manifest) ? "Stream Deck" : "ScreenBridge",
            manifest.Actions.Select(action =>
                new VirtualDeckPluginActionInfo(
                    ActionId(action),
                    action.Name,
                    action.Icon,
                    action.PropertyInspectorPath))
                .ToArray());
    }

    private static bool IsStreamDeck(PluginManifest manifest) =>
        !string.IsNullOrWhiteSpace(manifest.Uuid);

    private static string PluginId(PluginManifest manifest) =>
        IsStreamDeck(manifest) ? manifest.Uuid : manifest.Id;

    private static string ActionId(PluginAction action) =>
        !string.IsNullOrWhiteSpace(action.Uuid) ? action.Uuid : action.Id;

    private static string Executable(PluginManifest manifest) =>
        !string.IsNullOrWhiteSpace(manifest.CodePathWin)
            ? manifest.CodePathWin
            : !string.IsNullOrWhiteSpace(manifest.CodePath)
                ? manifest.CodePath
                : manifest.Executable;

    private sealed class PluginManifest
    {
        public string Id { get; set; } = string.Empty;
        public string Uuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Executable { get; set; } = string.Empty;
        public string CodePath { get; set; } = string.Empty;
        public string CodePathWin { get; set; } = string.Empty;
        public List<PluginAction> Actions { get; set; } = [];
    }

    private sealed class PluginAction
    {
        public string Id { get; set; } = string.Empty;
        public string Uuid { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        public string PropertyInspectorPath { get; set; } = string.Empty;
    }
}
