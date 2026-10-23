using System.Security.Cryptography;
using System.Text.Json;

namespace ScreenBridge.App;

internal sealed class MediaLibraryStore
{
    private static readonly string LibraryRoot = Path.Combine(
        Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge",
        "media-library");

    internal static readonly string[] SupportedExtensions =
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".mp4", ".webm",
    };

    // The host rejects anything larger, so stop before copying it.
    private const long MaximumLength = 512L * 1024 * 1024;

    internal static bool IsSupported(string path)
    {
        return SupportedExtensions.Contains(
            Path.GetExtension(path),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The single supported file from a drop, or null when the payload is
    /// not one media file this app can show.
    /// </summary>
    internal static string? GetDroppedFile(DragEventArgs eventArgs)
    {
        if (!eventArgs.Data.GetDataPresent(DataFormats.FileDrop)
            || eventArgs.Data.GetData(DataFormats.FileDrop)
                is not string[] files
            || files.Length == 0)
        {
            return null;
        }
        string candidate = files[0];
        return IsSupported(candidate) && File.Exists(candidate)
            ? candidate
            : null;
    }

    internal static bool IsVideo(string path)
    {
        string extension = Path.GetExtension(path);
        return extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsInLibrary(string path)
    {
        try
        {
            string root = Path.GetFullPath(LibraryRoot)
                .TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(
                root,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (
            error is ArgumentException
                or IOException
                or NotSupportedException)
        {
            return false;
        }
    }

    internal string Import(string sourcePath)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                LocalizationManager.Text(
                    "找不到選擇的媒體檔案。",
                    "The selected media file was not found."),
                sourcePath);
        }
        if (!IsSupported(sourcePath))
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "僅支援 JPG、PNG、GIF、WebP、MP4 與 WebM。",
                    "Only JPG, PNG, GIF, WebP, MP4, and WebM are supported."));
        }

        var source = new FileInfo(sourcePath);
        if (source.Length <= 0 || source.Length > MaximumLength)
        {
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "媒體檔案必須介於 1 位元組與 512 MB。",
                    "Media files must be between 1 byte and 512 MB."));
        }
        if (IsInLibrary(sourcePath))
        {
            return sourcePath;
        }

        Directory.CreateDirectory(LibraryRoot);
        string storedName = ComputeName(sourcePath);
        string stored = Path.Combine(LibraryRoot, storedName);
        if (!File.Exists(stored))
        {
            File.Copy(sourcePath, stored);
        }
        Remember(storedName, source.Name);
        return stored;
    }

    internal IReadOnlyList<string> Enumerate()
    {
        if (!Directory.Exists(LibraryRoot))
        {
            return Array.Empty<string>();
        }
        try
        {
            return Directory
                .EnumerateFiles(LibraryRoot)
                .Where(IsSupported)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToArray();
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return Array.Empty<string>();
    }

    internal void Delete(string path)
    {
        if (!IsInLibrary(path))
        {
            return;
        }
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The name this file had when it was brought in.
    /// </summary>
    /// <remarks>
    /// Files are stored under the hash of their contents, which is what makes
    /// importing the same picture twice free. It also means the only name the
    /// library has for a file is sixty-four hex digits, and that is what the
    /// layer list was showing people. The original name is kept beside the
    /// library so there is something to read; losing the index costs nothing
    /// but the readable name.
    /// </remarks>
    internal static string DisplayName(string storedPath)
    {
        string stored = Path.GetFileName(storedPath);
        return Names().TryGetValue(stored, out string? original) && original.Length != 0
            ? original
            : stored;
    }

    private static readonly object NameGate = new();
    private static Dictionary<string, string>? _names;
    private static string NameIndexPath => Path.Combine(LibraryRoot, "names.json");

    private static Dictionary<string, string> Names()
    {
        lock (NameGate)
        {
            if (_names != null) return _names;
            try
            {
                _names = File.Exists(NameIndexPath)
                    ? JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(NameIndexPath)) ?? []
                    : [];
            }
            catch (Exception error) when (error is IOException or JsonException
                or UnauthorizedAccessException)
            {
                _names = [];
            }
            return _names;
        }
    }

    private static void Remember(string storedName, string originalName)
    {
        lock (NameGate)
        {
            Dictionary<string, string> names = Names();
            if (names.TryGetValue(storedName, out string? existing) && existing == originalName) return;
            names[storedName] = originalName;
            try
            {
                Directory.CreateDirectory(LibraryRoot);
                File.WriteAllText(NameIndexPath, JsonSerializer.Serialize(names));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A readable name is a convenience; failing to record one is
                // never a reason to refuse the import.
            }
        }
    }

    private static string ComputeName(string sourcePath)
    {
        using FileStream stream = File.OpenRead(sourcePath);
        byte[] hash = SHA256.HashData(stream);
        string name = Convert.ToHexString(hash).ToLowerInvariant();
        return name + Path.GetExtension(sourcePath).ToLowerInvariant();
    }
}
