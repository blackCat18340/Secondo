using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenBridge.App;

internal static class VirtualDeckPackage
{
    private const long MaximumAssetSize = 16L * 1024 * 1024;
    private const long MaximumPackageSize = 128L * 1024 * 1024;

    internal static void Export(string path, VirtualDeckLayout source)
    {
        VirtualDeckLayout layout = Clone(source);
        using FileStream stream = File.Create(path);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Create,
            leaveOpen: false);
        foreach (VirtualDeckAsset asset in layout.Assets)
        {
            if (!File.Exists(asset.Path)
                || new FileInfo(asset.Path).Length != asset.Length)
            {
                throw new FileNotFoundException(
                    "A Virtual Deck asset is missing.",
                    asset.Path);
            }
            string extension = ExtensionFor(asset.Mime);
            string entryName = $"assets/{asset.Id}{extension}";
            ZipArchiveEntry entry = archive.CreateEntry(
                entryName,
                CompressionLevel.Optimal);
            using (Stream output = entry.Open())
            using (FileStream input = File.OpenRead(asset.Path))
            {
                input.CopyTo(output);
            }
            asset.Path = entryName;
        }
        ZipArchiveEntry manifest = archive.CreateEntry(
            "layout.json",
            CompressionLevel.Optimal);
        using Stream manifestStream = manifest.Open();
        JsonSerializer.Serialize(manifestStream, layout, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
    }

    internal static VirtualDeckLayout Import(string path)
    {
        if (Path.GetExtension(path).Equals(
                ".streamDeckProfile",
                StringComparison.OrdinalIgnoreCase))
        {
            return StreamDeckProfileImporter.Import(path);
        }
        using FileStream stream = File.OpenRead(path);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Read,
            leaveOpen: false);
        ZipArchiveEntry manifest = archive.GetEntry("layout.json")
            ?? throw new InvalidDataException(
                "The Virtual Deck package has no layout.");
        if (manifest.Length is < 1 or > 4 * 1024 * 1024)
        {
            throw new InvalidDataException(
                "The Virtual Deck layout is invalid.");
        }
        VirtualDeckLayout layout;
        using (Stream manifestStream = manifest.Open())
        {
            layout = JsonSerializer.Deserialize<VirtualDeckLayout>(
                    manifestStream,
                    new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                    })
                ?? throw new InvalidDataException(
                    "The Virtual Deck layout is invalid.");
        }
        if (layout.Version != VirtualDeckLayout.CurrentVersion
            || layout.Assets == null
            || layout.Assets.Count > 256)
        {
            throw new InvalidDataException(
                "The Virtual Deck package version is not supported.");
        }

        long total = 0;
        string imageRoot = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "deck-images");
        string audioRoot = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "ScreenBridge",
            "deck-sounds");
        Directory.CreateDirectory(imageRoot);
        Directory.CreateDirectory(audioRoot);
        foreach (VirtualDeckAsset asset in layout.Assets)
        {
            if (asset.Length is < 1 or > MaximumAssetSize
                || asset.Sha256.Length != 64)
            {
                throw new InvalidDataException(
                    "A Virtual Deck asset is invalid.");
            }
            total += asset.Length;
            if (total > MaximumPackageSize)
            {
                throw new InvalidDataException(
                    "The Virtual Deck package is too large.");
            }
            ZipArchiveEntry entry = archive.GetEntry(asset.Path)
                ?? throw new InvalidDataException(
                    "A Virtual Deck asset is missing.");
            if (entry.Length != asset.Length)
            {
                throw new InvalidDataException(
                    "A Virtual Deck asset has the wrong size.");
            }
            byte[] content;
            using (Stream input = entry.Open())
            using (var memory = new MemoryStream())
            {
                input.CopyTo(memory);
                content = memory.ToArray();
            }
            string hash = Convert.ToHexString(SHA256.HashData(content))
                .ToLowerInvariant();
            if (!hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A Virtual Deck asset failed verification.");
            }
            string root = asset.Mime.StartsWith(
                "audio/",
                StringComparison.OrdinalIgnoreCase)
                    ? audioRoot
                    : imageRoot;
            string destination = Path.Combine(
                root,
                hash + ExtensionFor(asset.Mime));
            if (!File.Exists(destination))
            {
                File.WriteAllBytes(destination, content);
            }
            asset.Path = destination;
        }
        return layout;
    }

    private static string ExtensionFor(string mime)
    {
        return mime.ToLowerInvariant() switch
        {
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/svg+xml" => ".svg",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/mpeg" => ".mp3",
            "audio/ogg" => ".ogg",
            "audio/flac" => ".flac",
            "audio/mp4" or "audio/aac" => ".m4a",
            "audio/x-ms-wma" => ".wma",
            _ => ".png",
        };
    }

    private static VirtualDeckLayout Clone(VirtualDeckLayout source)
    {
        return JsonSerializer.Deserialize<VirtualDeckLayout>(
                JsonSerializer.SerializeToUtf8Bytes(source))
            ?? throw new InvalidDataException(
                "The Virtual Deck layout could not be copied.");
    }
}
