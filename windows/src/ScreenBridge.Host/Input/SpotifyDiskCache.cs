using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenBridge.Host.Input;

/// <summary>Bounded account-isolated content cache. Never stores tokens or playback state.</summary>
internal static class SpotifyDiskCache
{
    internal static string? DirectoryPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenBridge", "spotify-cache", "v1");
    private const long MaxFileBytes = 8 * 1024 * 1024, MaxBytes = 64 * 1024 * 1024;
    private const int MaxFiles = 256;
    private static readonly object Gate = new();
    private sealed record Content<T>(int Schema, string Scope, DateTimeOffset SavedAt, T Value);

    private static string? FilePath(string scope, string kind, string key) => DirectoryPath == null || scope.Length == 0
        ? null : Path.Combine(DirectoryPath, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope + "\n" + kind + "\n" + key))) + ".json");

    internal static T? Read<T>(string scope, string kind, string key, TimeSpan maxAge)
    {
        string? path = FilePath(scope, kind, key);
        if (path == null) return default;
        lock (Gate)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > MaxFileBytes) return default;
                Content<T>? content = JsonSerializer.Deserialize<Content<T>>(File.ReadAllBytes(path));
                return content is { Schema: 1 } && content.Scope == scope && content.SavedAt <= DateTimeOffset.UtcNow
                    && DateTimeOffset.UtcNow - content.SavedAt < maxAge ? content.Value : default;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return default; }
        }
    }

    internal static void Write<T>(string scope, string kind, string key, T value)
    {
        string? path = FilePath(scope, kind, key);
        if (path == null) return;
        lock (Gate)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Content<T>(1, scope, DateTimeOffset.UtcNow, value));
                if (bytes.Length > MaxFileBytes) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, overwrite: true);
                // Only this cache's generated names are eligible for removal.
                FileInfo[] files = new DirectoryInfo(Path.GetDirectoryName(path)!).GetFiles("*.json")
                    .Where(file => file.Name.Length == 69 && file.Name[..64].All(Uri.IsHexDigit))
                    .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
                long size = 0;
                for (int i = 0; i < files.Length; i++)
                {
                    size += files[i].Length;
                    if (i >= MaxFiles || size > MaxBytes) files[i].Delete();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

internal static partial class SpotifyClient
{
    private static string CredentialCacheNamespace(SpotifySettings settings) => settings.CacheNamespace.Length > 0
        ? settings.CacheNamespace : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings.RefreshToken)));

    private static string AccountCacheScope()
    {
        SpotifySettings settings = SpotifyStore.Load();
        return settings.RefreshToken.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            ApiBase + "\n" + settings.ClientId + "\n" + CredentialCacheNamespace(settings))));
    }
}
