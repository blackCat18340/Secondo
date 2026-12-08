using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Secondo.Protocol;
using Secondo.Windows.Diagnostics;

namespace Secondo.Host.Input;

internal static partial class SpotifyClient
{
    internal static string ProtocolCredential { get; set; } = "Secondo/VirtualDeck/SpotifyProtocol";

    internal static bool UseClientProtocol = true;

    private const string ProtocolClientId = "65b708073fc0480ea92a077233ca87bd";

    internal static readonly string[] ProtocolScopes =
    [
        "app-remote-control", "playlist-modify", "playlist-modify-private",
        "playlist-modify-public", "playlist-read", "playlist-read-collaborative",
        "playlist-read-private", "streaming", "ugc-image-upload",
        "user-follow-modify", "user-follow-read", "user-library-modify",
        "user-library-read", "user-modify", "user-modify-playback-state",
        "user-modify-private", "user-personalized", "user-read-birthdate",
        "user-read-currently-playing", "user-read-email", "user-read-play-history",
        "user-read-playback-position", "user-read-playback-state",
        "user-read-private", "user-read-recently-played", "user-top-read",
    ];

    internal sealed record ProtocolPairing
    {
        [JsonPropertyName("accessToken")] public string AccessToken { get; init; } = "";
        [JsonPropertyName("refreshToken")] public string RefreshToken { get; init; } = "";
        [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }
    }

    private static readonly SemaphoreSlim ProtocolTokenGate = new(1, 1);

    private static readonly SpotifyReadCache<List<SpotifyPlaylist>?> ProtocolLibraryReads =
        new(capacity: 4, cacheMaxAge: _ => TimeSpan.FromMinutes(10));

    internal static TimeSpan ProtocolLibraryMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    internal static bool ProtocolPaired =>
        SpotifyStore.LoadAt<ProtocolPairing>(ProtocolCredential)?.RefreshToken.Length > 0;

    internal static void ForgetProtocolPairing() => SpotifyStore.ClearAt(ProtocolCredential);

    internal static void SaveProtocolPairing(ProtocolPairing pairing) =>
        SpotifyStore.SaveAt(ProtocolCredential, pairing);

    internal static async Task<(string UserCode, string Url, string DeviceCode)?>
        BeginProtocolPairingAsync(CancellationToken cancellationToken)
    {
        using var ask = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ProtocolClientId,
            ["scope"] = string.Join(' ', ProtocolScopes),
        });
        try
        {
            using HttpResponseMessage response = await Http.PostAsync(
                "https://accounts.spotify.com/oauth2/device/authorize", ask, cancellationToken)
                .ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using JsonDocument issued = JsonDocument.Parse(body);
            string code = String(issued.RootElement, "user_code");
            string device = String(issued.RootElement, "device_code");
            string url = String(issued.RootElement, "verification_uri_complete");
            if (code.Length == 0 || device.Length == 0) return null;
            return (code, url.Length > 0 ? url : "https://spotify.com/pair", device);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DiagnosticLog.Debug("SpotifyProtocolPairingUnavailable", error.Message);
            return null;
        }
    }

    internal static async Task<bool> CompleteProtocolPairingAsync(string deviceCode,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var claim = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = ProtocolClientId,
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            });
            try
            {
                using HttpResponseMessage response = await Http
                    .PostAsync(TokenEndpoint, claim, cancellationToken).ConfigureAwait(false);
                using JsonDocument reply = JsonDocument.Parse(
                    await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (response.IsSuccessStatusCode
                    && String(reply.RootElement, "access_token") is { Length: > 0 } granted)
                {
                    SaveProtocolPairing(new ProtocolPairing
                    {
                        AccessToken = granted,
                        RefreshToken = String(reply.RootElement, "refresh_token"),
                        ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(
                            reply.RootElement.TryGetProperty("expires_in", out JsonElement lifetime)
                            && lifetime.TryGetInt32(out int seconds) ? seconds : 3600),
                    });
                    DiagnosticLog.Info("SpotifyProtocolPaired",
                        "Paired with Spotify's client protocol; playlists the Web API refuses "
                        + "are read without it from here on.");
                    return true;
                }
                if (String(reply.RootElement, "error") is not ("authorization_pending" or "slow_down"))
                    return false;
            }
            catch (Exception error) when (error is HttpRequestException or JsonException)
            {
                return false;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }
        return false;
    }

    private static async Task<string?> ProtocolTokenAsync(CancellationToken cancellationToken)
    {
        await ProtocolTokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ProtocolPairing? paired = SpotifyStore.LoadAt<ProtocolPairing>(ProtocolCredential);
            if (paired is not { RefreshToken.Length: > 0 }) return null;
            if (paired.AccessToken.Length > 0 && paired.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2))
                return paired.AccessToken;
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = paired.RefreshToken,
                ["client_id"] = ProtocolClientId,
            });
            using HttpResponseMessage response = await Http
                .PostAsync(TokenEndpoint, form, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                DiagnosticLog.Warning("SpotifyProtocolRefreshFailed",
                    $"HTTP {(int)response.StatusCode}: {body[..Math.Min(body.Length, 200)]}");
                return null;
            }
            using JsonDocument answer = JsonDocument.Parse(body);
            string token = String(answer.RootElement, "access_token");
            if (token.Length == 0) return null;
            var refreshed = paired with
            {
                AccessToken = token,
                RefreshToken = String(answer.RootElement, "refresh_token") is { Length: > 0 } rolled
                    ? rolled : paired.RefreshToken,
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(
                    answer.RootElement.TryGetProperty("expires_in", out JsonElement lifetime)
                    && lifetime.TryGetInt32(out int seconds) ? seconds : 3600),
            };
            SaveProtocolPairing(refreshed);
            return token;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException
            or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DiagnosticLog.Debug("SpotifyProtocolRefreshUnavailable", error.Message);
            return null;
        }
        finally { ProtocolTokenGate.Release(); }
    }

    internal static string? ProtocolHelperPath()
    {
        const string Name = "secondo-spotify.exe";
        foreach (string near in new[]
        {
            Path.Combine(AppContext.BaseDirectory, Name),
            Path.Combine(AppContext.BaseDirectory, "host", Name),
            Path.Combine(AppContext.BaseDirectory, "..", "host", Name),
        })
        {
            string full = Path.GetFullPath(near);
            if (File.Exists(full)) return full;
        }
        for (DirectoryInfo? at = new(AppContext.BaseDirectory); at != null; at = at.Parent)
        {
            string built = Path.Combine(at.FullName, "rust", "secondo-spotify",
                "target", "release", Name);
            if (File.Exists(built)) return built;
        }
        return null;
    }

    internal static async Task<List<VirtualDeckTrackRow>?> ReadProtocolPlaylistAsync(
        string source, string context, CancellationToken cancellationToken)
    {
        if (!UseClientProtocol) return null;
        if (!source.StartsWith("spotify:playlist:", StringComparison.Ordinal)) return null;
        if (ProtocolHelperPath() is not string helper) return null;
        if (await ProtocolTokenAsync(cancellationToken).ConfigureAwait(false) is not string token) return null;
        long started = Stopwatch.GetTimestamp();
        string? answer = await RunProtocolHelperAsync(helper, token, ["playlist", source],
            source, cancellationToken).ConfigureAwait(false);
        if (answer == null) return null;
        try
        {
            List<VirtualDeckTrackRow> rows = ParseProtocolPlaylist(answer, context);
            if (rows.Count == 0) return null;
            DiagnosticLog.Info("SpotifyProtocolPlaylist",
                $"{source}: {rows.Count} songs over the client protocol in "
                + $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms, no Web API quota spent.");
            return rows;
        }
        catch (JsonException error)
        {
            DiagnosticLog.Debug("SpotifyProtocolPlaylistUnreadable", $"{source}: {error.Message}");
            return null;
        }
    }

    internal static Task<List<SpotifyPlaylist>?> ReadProtocolLibraryAsync(
        CancellationToken cancellationToken) =>
        ProtocolLibraryReads.ReadAsync(ProtocolCredential + "/library", ProtocolLibraryMaxAge,
            FetchProtocolLibraryAsync, cancellationToken);

    private static async Task<List<SpotifyPlaylist>?> FetchProtocolLibraryAsync(
        CancellationToken cancellationToken)
    {
        if (!UseClientProtocol) return null;
        if (SpotifyDiskCache.Read<List<SpotifyPlaylist>>(AccountCacheScope(), "library",
                "rootlist", ProtocolLibraryMaxAge) is { Count: > 0 } remembered)
        {
            return remembered;
        }
        if (ProtocolHelperPath() is not string helper) return null;
        if (await ProtocolTokenAsync(cancellationToken).ConfigureAwait(false) is not string token) return null;
        long started = Stopwatch.GetTimestamp();
        string? answer = await RunProtocolHelperAsync(helper, token, ["library"],
            "rootlist", cancellationToken).ConfigureAwait(false);
        if (answer == null)
            return SpotifyDiskCache.Read<List<SpotifyPlaylist>>(
                AccountCacheScope(), "library", "rootlist", TimeSpan.FromDays(30));
        try
        {
            using JsonDocument listing = JsonDocument.Parse(answer);
            if (!listing.RootElement.TryGetProperty("items", out JsonElement items)
                || items.ValueKind != JsonValueKind.Array) return null;
            List<SpotifyPlaylist> found = [];
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string uri = String(item, "uri");
                if (!uri.StartsWith("spotify:playlist:", StringComparison.Ordinal)) continue;
                found.Add(new SpotifyPlaylist(String(item, "name"), uri, "", "playlist",
                    item.TryGetProperty("count", out JsonElement count)
                    && count.TryGetInt32(out int songs) ? songs : 0, ""));
            }
            if (found.Count == 0) return null;
            SpotifyDiskCache.Write(AccountCacheScope(), "library", "rootlist", found);
            DiagnosticLog.Info("SpotifyProtocolLibrary",
                $"{found.Count} playlists over the client protocol in "
                + $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms, no Web API quota spent.");
            return found;
        }
        catch (JsonException error)
        {
            DiagnosticLog.Debug("SpotifyProtocolLibraryUnreadable", error.Message);
            return null;
        }
    }

    private static async Task<string?> RunProtocolHelperAsync(string helper, string token,
        string[] command, string subject, CancellationToken cancellationToken)
    {
        try
        {
            var start = new ProcessStartInfo(helper)
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            foreach (string part in command) start.ArgumentList.Add(part);
            using Process? helperProcess = Process.Start(start);
            if (helperProcess == null) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await helperProcess.StandardInput.WriteLineAsync(token.AsMemory(), deadline.Token).ConfigureAwait(false);
            helperProcess.StandardInput.Close();
            string output = await helperProcess.StandardOutput.ReadToEndAsync(deadline.Token).ConfigureAwait(false);
            string complaints = await helperProcess.StandardError.ReadToEndAsync(deadline.Token).ConfigureAwait(false);
            await helperProcess.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            if (helperProcess.ExitCode != 0 || output.Length == 0)
            {
                DiagnosticLog.Info("SpotifyProtocolUnavailable",
                    $"{subject}: exit {helperProcess.ExitCode}; {complaints[..Math.Min(complaints.Length, 300)]}");
                return null;
            }
            return output;
        }
        catch (Exception error) when (error is IOException
            or System.ComponentModel.Win32Exception
            or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            DiagnosticLog.Debug("SpotifyProtocolFailed", $"{subject}: {error.Message}");
            return null;
        }
    }

    internal static List<VirtualDeckTrackRow> ParseProtocolPlaylist(string json, string context)
    {
        List<VirtualDeckTrackRow> rows = [];
        using JsonDocument answer = JsonDocument.Parse(json);
        if (!answer.RootElement.TryGetProperty("items", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array) return rows;
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string uri = String(item, "uri");
            if (!uri.StartsWith("spotify:track:", StringComparison.Ordinal)
                && !uri.StartsWith("spotify:episode:", StringComparison.Ordinal)) continue;
            string cover = String(item, "cover");
            string album = String(item, "albumUri");
            rows.Add(new VirtualDeckTrackRow
            {
                Id = RowId(context, rows.Count, uri),
                Uri = uri,
                Position = rows.Count,
                Title = String(item, "title"),
                Artist = String(item, "artist"),
                ImageUrl = cover.StartsWith("https://", StringComparison.Ordinal) ? cover : "",
                AlbumUri = album.StartsWith("spotify:album:", StringComparison.Ordinal) ? album : "",
            });
        }
        return rows;
    }
}
