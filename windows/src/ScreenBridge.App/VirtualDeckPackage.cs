using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed record VirtualDeckImport(string Kind, VirtualDeckLayout Layout, string RootButtonId = "");

/// <summary>Validates complete transfers before extraction; exports are
/// committed only after their replacement archive has been fully written.</summary>
internal static class VirtualDeckPackage
{
    internal const string ProfileKind = "profile", ComponentKind = "component", LegacyKind = "deck";
    private const long MaximumAssetSize = 16L * 1024 * 1024;
    private const long MaximumPackageSize = 128L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    private sealed record Transfer(int Version, string Kind, string RootButtonId);

    internal static void Export(string path, VirtualDeckLayout source) => Write(path, source, LegacyKind, "");
    internal static void ExportProfile(string path, VirtualDeckLayout source, VirtualDeckProfile profile) =>
        Write(path, VirtualDeckTransfer.Profile(source, profile), ProfileKind, "");
    internal static void ExportComponent(string path, VirtualDeckLayout source, VirtualDeckButton button) =>
        Write(path, VirtualDeckTransfer.Component(source, button), ComponentKind, button.Id);

    private static void Write(string path, VirtualDeckLayout source, string kind, string rootButton)
    {
        VirtualDeckLayout layout = Clone(source);
        Validate(layout);
        var assets = new List<(VirtualDeckAsset Asset, byte[] Bytes)>();
        long total = 0;
        foreach (VirtualDeckAsset asset in layout.Assets)
        {
            if (!File.Exists(asset.Path)) throw new FileNotFoundException("A Virtual Deck asset is missing.", asset.Path);
            if (new FileInfo(asset.Path).Length != asset.Length) throw new InvalidDataException("A Virtual Deck asset has the wrong size.");
            byte[] bytes = File.ReadAllBytes(asset.Path); Verify(asset, bytes);
            total += bytes.LongLength;
            if (total > MaximumPackageSize) throw new InvalidDataException("The Virtual Deck package is too large.");
            assets.Add((asset, bytes));
        }
        WriteAtomic(path, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach ((VirtualDeckAsset asset, byte[] bytes) in assets)
            {
                asset.Path = $"assets/{asset.Id}{ExtensionFor(asset.Mime)}";
                using Stream output = archive.CreateEntry(asset.Path, CompressionLevel.Optimal).Open(); output.Write(bytes);
            }
            using (Stream manifest = archive.CreateEntry("layout.json").Open()) JsonSerializer.Serialize(manifest, layout, Json);
            using Stream metadata = archive.CreateEntry("package.json").Open();
            JsonSerializer.Serialize(metadata, new Transfer(1, kind, rootButton), Json);
        });
    }

    internal static VirtualDeckLayout Import(string path, VirtualDeckStorage? storage = null) => Read(path, storage).Layout;

    internal static VirtualDeckImport Read(string path, VirtualDeckStorage? storage = null, bool extract = true, bool verifyAssets = true)
    {
        if (Path.GetExtension(path).Equals(".streamDeckProfile", StringComparison.OrdinalIgnoreCase))
            return new(ProfileKind, StreamDeckProfileImporter.Import(path, storage, extract));
        storage ??= new();
        using var archive = ZipFile.OpenRead(path);
        if (archive.Entries.Count > 512 || archive.Entries.Sum(entry => entry.Length) > MaximumPackageSize + 4 * 1024 * 1024)
            throw new InvalidDataException("The Virtual Deck package is too large.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (archive.Entries.Any(entry => !names.Add(entry.FullName))) throw new InvalidDataException("The package contains duplicate files.");
        ZipArchiveEntry manifest = archive.GetEntry("layout.json") ?? throw new InvalidDataException("The Virtual Deck package has no layout.");
        if (manifest.Length is < 1 or > 4 * 1024 * 1024) throw new InvalidDataException("The Virtual Deck layout is invalid.");
        VirtualDeckLayout layout;
        using (Stream input = manifest.Open()) layout = JsonSerializer.Deserialize<VirtualDeckLayout>(input, Json)
            ?? throw new InvalidDataException("The Virtual Deck layout is invalid.");
        Validate(layout);
        Transfer metadata = new(1, LegacyKind, "");
        if (archive.GetEntry("package.json") is { } entry)
        {
            if (entry.Length is < 1 or > 4096) throw new InvalidDataException("Invalid package metadata.");
            using Stream input = entry.Open();
            metadata = JsonSerializer.Deserialize<Transfer>(input, Json) ?? throw new InvalidDataException("Invalid package metadata.");
            if (metadata.Version != 1 || metadata.Kind is not (ProfileKind or ComponentKind or LegacyKind))
                throw new InvalidDataException("Unsupported package format.");
        }
        if (metadata.Kind == ComponentKind && !layout.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
            .Any(button => button.Id == metadata.RootButtonId)) throw new InvalidDataException("The component has no root control.");
        if (!verifyAssets && !extract) return new(metadata.Kind, layout, metadata.RootButtonId);
        var verified = new List<(VirtualDeckAsset Asset, byte[] Bytes)>();
        long total = 0;
        foreach (VirtualDeckAsset asset in layout.Assets)
        {
            ZipArchiveEntry assetEntry = archive.GetEntry(asset.Path) ?? throw new InvalidDataException("A Virtual Deck asset is missing.");
            if (!asset.Path.StartsWith("assets/", StringComparison.Ordinal) || assetEntry.Length != asset.Length)
                throw new InvalidDataException("A Virtual Deck asset has an invalid path or size.");
            total += asset.Length;
            if (total > MaximumPackageSize) throw new InvalidDataException("The Virtual Deck package is too large.");
            using Stream input = assetEntry.Open(); using var bytes = new MemoryStream(); input.CopyTo(bytes);
            byte[] content = bytes.ToArray(); Verify(asset, content); verified.Add((asset, content));
        }
        // No files, directories or editor state are changed above this point.
        if (extract)
            foreach ((VirtualDeckAsset asset, byte[] bytes) in verified)
            {
                string destination = Path.Combine(asset.IsAudio ? storage.Sounds : storage.Images, asset.Sha256.ToLowerInvariant() + ExtensionFor(asset.Mime));
                if (File.Exists(destination)) Verify(asset, File.ReadAllBytes(destination));
                else WriteAtomic(destination, output => output.Write(bytes));
                asset.Path = destination;
            }
        return new(metadata.Kind, layout, metadata.RootButtonId);
    }

    internal static void WriteAtomic(string path, Action<FileStream> write)
    {
        string target = Path.GetFullPath(path), directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, ".sb-transfer-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { write(output); output.Flush(flushToDisk: true); }
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static VirtualDeckLayout Clone(VirtualDeckLayout source) => JsonSerializer.Deserialize<VirtualDeckLayout>(JsonSerializer.SerializeToUtf8Bytes(source))
        ?? throw new InvalidDataException("The Virtual Deck layout could not be copied.");

    internal static void Validate(VirtualDeckLayout layout)
    {
        if (layout.Version != VirtualDeckLayout.CurrentVersion || layout.Columns is < 1 or > VirtualDeckLayout.MaximumColumns
            || layout.Rows is < 1 or > VirtualDeckLayout.MaximumRows || layout.Orientation is not ("portrait" or "landscape")
            || !double.IsFinite(layout.KeyScale) || layout.KeyScale is < .64 or > 1 || !double.IsFinite(layout.PanelOpacity) || layout.PanelOpacity is < .3 or > 1
            || layout.Assets == null || layout.Assets.Count > 256 || layout.Profiles == null || layout.Profiles.Count > 32 || layout.Pages == null
            || layout.Name == null || layout.DefaultProfileId == null || layout.FrameColor == null || layout.DisplayLanguage == null)
            throw new InvalidDataException("The Virtual Deck layout is invalid or unsupported.");
        if (layout.Profiles.Count == 0)
            layout.Profiles.Add(new VirtualDeckProfile { Name = layout.Name, Pages = layout.Pages.Count > 0 ? layout.Pages : [new VirtualDeckPage { Name = "Main" }] });
        if (layout.Profiles.Any(profile => profile == null || profile.Pages == null) || layout.Profiles.Sum(profile => profile.Pages.Count) > 128)
            throw new InvalidDataException("The Virtual Deck contains too many pages.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (VirtualDeckProfile profile in layout.Profiles)
        {
            if (profile == null || !ValidId(profile.Id) || !ids.Add(profile.Id) || profile.Pages == null || profile.Pages.Count is < 1 or > 32
                || profile.Name == null || profile.Name.Length > 80 || profile.Application == null || profile.Application.Length > 2048)
                throw new InvalidDataException("A profile is invalid.");
            foreach (VirtualDeckPage page in profile.Pages)
            {
                if (page == null || !ValidId(page.Id) || !ids.Add(page.Id) || page.Buttons == null || page.Buttons.Count > layout.Columns * layout.Rows
                    || page.Name == null || page.Name.Length > 80)
                    throw new InvalidDataException("A page is invalid.");
                foreach (VirtualDeckButton button in page.Buttons)
                    if (button == null || !ValidId(button.Id) || !ids.Add(button.Id) || button.Actions == null || button.Actions.Count > 32
                        || button.Column < 0 || button.Row < 0 || button.Column >= layout.Columns || button.Row >= layout.Rows
                        || button.ColumnSpan is < 1 or > 12 || button.RowSpan is < 1 or > 12
                        || button.Icon == null || button.ActiveIcon == null || button.Value == null || button.Title == null || button.Color == null
                        || button.ActiveColor == null || button.Action == null || button.Control == null || button.ExecutionMode == null
                        || button.Column + button.ColumnSpan > layout.Columns || button.Row + button.RowSpan > layout.Rows
                        || button.Title.Length > 80 || button.Icon.Length > 160 || button.ActiveIcon.Length > 160 || button.Value.Length > 16_384
                        || button.ExecutionMode is not (VirtualDeckButton.SequenceMode or VirtualDeckButton.RandomMode or VirtualDeckButton.SwitchMode)
                        || button.Actions.Any(action => action == null || action.Settings == null || action.Type == null || action.Value == null
                            || action.Press == null || action.Type.Length is < 1 or > 40 || action.Value.Length > 16_384
                            || action.DelayMs is < 0 or > 60_000 || action.Settings.Count > 32
                            || action.Settings.Any(pair => pair.Key.Length > 80 || pair.Value == null || pair.Value.Length > 4096)
                            || action.Condition is { } condition && (condition.Type == null || condition.Value == null || condition.Type.Length > 40 || condition.Value.Length > 2048)))
                        throw new InvalidDataException("A component is invalid.");
            }
        }
        foreach (VirtualDeckAsset asset in layout.Assets)
            if (asset == null || !ValidId(asset.Id) || !ids.Add(asset.Id) || asset.Length is < 1 or > MaximumAssetSize
                || asset.Sha256 == null || asset.Sha256.Length != 64 || !asset.Sha256.All(char.IsAsciiHexDigit)
                || asset.Path == null || asset.Path.Length > 2048 || asset.Icon == null || asset.DisplayName == null
                || !(asset.IsImage || asset.IsAudio)) throw new InvalidDataException("A Virtual Deck asset is invalid.");
        if (layout.Assets.Sum(asset => asset.Length) > MaximumPackageSize) throw new InvalidDataException("The Virtual Deck asset library is too large.");
        layout.DefaultProfileId = layout.Profiles.FirstOrDefault(profile => profile.Id.Equals(layout.DefaultProfileId, StringComparison.OrdinalIgnoreCase))?.Id
            ?? layout.Profiles[0].Id;
        layout.Pages = layout.Profiles.First(profile => profile.Id == layout.DefaultProfileId).Pages;
        var assets = layout.Assets.Select(asset => asset.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> references = layout.Profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
            .SelectMany(button => new[] { button.Icon, button.ActiveIcon, button.Value }.Concat(button.Actions.SelectMany(action => action.Settings.Values.Append(action.Value))))
            .Concat(layout.Assets.Select(asset => asset.Icon));
        if (references.Any(reference => VirtualDeckAsset.ReferencedId(reference) is { } id && !assets.Contains(id)))
            throw new InvalidDataException("A component's referenced asset is missing.");
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 100 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
    private static void Verify(VirtualDeckAsset asset, byte[] bytes)
    {
        if (bytes.LongLength != asset.Length || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A Virtual Deck asset failed verification.");
    }
    private static string ExtensionFor(string mime) => mime.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/svg+xml" => ".svg",
        "audio/wav" or "audio/x-wav" => ".wav", "audio/mpeg" => ".mp3", "audio/ogg" => ".ogg", "audio/flac" => ".flac",
        "audio/mp4" or "audio/aac" => ".m4a", "audio/x-ms-wma" => ".wma", _ => ".png",
    };
}
