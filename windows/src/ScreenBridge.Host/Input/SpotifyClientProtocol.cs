using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    /// <summary>
    /// A playlist read the way Spotify's own clients read one.
    /// </summary>
    /// <remarks>
    /// Since February 2026 the Web API lists a playlist's items only for its
    /// owner or a collaborator. The public page that is left stops at a
    /// hundred songs and carries no cover for any of them, and Spotify's own
    /// editorial playlists are not on the Web API at all.
    ///
    /// Spotify's clients do not use the Web API for this. They speak the
    /// client protocol, where a playlist comes back whole whoever owns it,
    /// and a batch endpoint returns a hundred songs' names, artists and
    /// covers in one request. That protocol is what librespot implements and
    /// what every open-source Spotify client is built on, so ScreenBridge
    /// shells out to a small librespot binary rather than inventing any of
    /// it. Measured on a real account: 92 of 92 songs in 1.8 s, 496 of 497
    /// in 1.4 s, and 195 of 195 for an editorial playlist the Web API
    /// answers 404 for -- covers included, every time.
    ///
    /// Authentication stays here: the pairing is a device-code login of its
    /// own, kept in its own credential so reconnecting the account does not
    /// discard it, and the binary is handed a fresh access token per run so
    /// it stores no credentials at all.
    ///
    /// ponytail: one process per playlist read, JSON on stdout. No daemon and
    /// no socket -- a playlist is read when a key is pressed, not in a loop.
    /// </remarks>
    /// <summary>Its own credential, and its own name so tests never read the user's.</summary>
    internal static string ProtocolCredential { get; set; } = "ScreenBridge/VirtualDeck/SpotifyProtocol";

    /// <summary>Off in the offline checks, which must not start a process.</summary>
    internal static bool UseClientProtocol = true;

    /// <summary>The client Spotify's own desktop app uses, as librespot does.</summary>
    private const string ProtocolClientId = "65b708073fc0480ea92a077233ca87bd";

    /// <summary>
    /// librespot's own scope list. The access point refuses a token without
    /// <c>streaming</c> with "Bad credentials", which is a day lost to
    /// guessing if it is not written down.
    /// </summary>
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

    /// <summary>
    /// The account's playlists, held between reads.
    /// </summary>
    /// <remarks>
    /// Reading the listing is one request for the rootlist and one per
    /// playlist in it -- 74 of them on the account this was built against.
    /// The editor and the overlay each ask for it when they open, so without
    /// this that was 74 requests every time a key was edited. It changes
    /// when someone makes a playlist, so minutes is the right staleness, and
    /// the disk copy means a restart does not pay for it again.
    /// </remarks>
    private static readonly SpotifyReadCache<List<SpotifyPlaylist>?> ProtocolLibraryReads =
        new(capacity: 4, cacheMaxAge: _ => TimeSpan.FromMinutes(10));

    internal static TimeSpan ProtocolLibraryMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    internal static bool ProtocolPaired =>
        SpotifyStore.LoadAt<ProtocolPairing>(ProtocolCredential)?.RefreshToken.Length > 0;

    internal static void ForgetProtocolPairing() => SpotifyStore.ClearAt(ProtocolCredential);

    internal static void SaveProtocolPairing(ProtocolPairing pairing) =>
        SpotifyStore.SaveAt(ProtocolCredential, pairing);

    /// <summary>
    /// Starts a pairing: Spotify issues a short code the person approves on
    /// its own site.
    /// </summary>
    /// <remarks>
    /// A device-code login, because the alternative is a loopback redirect
    /// and a port to keep free. Nothing is stored until the code is
    /// approved, so an abandoned pairing leaves nothing behind.
    /// </remarks>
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

    /// <summary>
    /// Waits for the code to be approved, then keeps the tokens. False when
    /// it was refused, expired, or the wait was cancelled.
    /// </summary>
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
                // Still waiting is the normal answer until someone types the
                // code; anything else is an end to it.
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

    /// <summary>The paired account's access token, refreshed when it is due.</summary>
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

    /// <summary>Where the librespot helper sits, installed or in a working tree.</summary>
    /// <remarks>
    /// Installed it sits beside the host. In a working tree it sits in the
    /// Rust crate's target directory, however deep the caller's own output
    /// directory happens to be -- which is why this walks up rather than
    /// counting how many "..".
    /// </remarks>
    internal static string? ProtocolHelperPath()
    {
        const string Name = "screenbridge-spotify.exe";
        // Installed, the helper sits with the host. The desktop app runs a
        // directory above it and does its own Spotify reads, so looking only
        // beside the caller found nothing there and the deck quietly fell
        // back to the published page -- which, for a playlist Spotify builds
        // for one listener, is a different order than that listener sees.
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
            string built = Path.Combine(at.FullName, "rust", "screenbridge-spotify",
                "target", "release", Name);
            if (File.Exists(built)) return built;
        }
        return null;
    }

    /// <summary>
    /// Every song of a playlist, read over the client protocol. Null when
    /// there is no pairing, no helper, or the read did not work -- never an
    /// empty list standing in for a playlist that has songs.
    /// </summary>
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

    /// <summary>
    /// The account's own playlists, read the way the Spotify client reads
    /// them: no Web API call, so no quota and nothing to rate limit.
    /// </summary>
    internal static Task<List<SpotifyPlaylist>?> ReadProtocolLibraryAsync(
        CancellationToken cancellationToken) =>
        ProtocolLibraryReads.ReadAsync(ProtocolCredential + "/library", ProtocolLibraryMaxAge,
            FetchProtocolLibraryAsync, cancellationToken);

    private static async Task<List<SpotifyPlaylist>?> FetchProtocolLibraryAsync(
        CancellationToken cancellationToken)
    {
        if (!UseClientProtocol) return null;
        // A listing on disk from minutes ago is this account's own playlists
        // and has not gone anywhere. Reading it back costs nothing, where
        // asking again costs a request per playlist -- and the deck starts
        // with its keys already named.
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
        // A listing that could not be read falls back to the last one read,
        // which is a copy of this account's own playlists rather than
        // somebody else's idea of them.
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
                // The cover is not in the listing. It is read per key, from
                // the published oEmbed answer, which also costs no quota.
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

    /// <summary>Runs the helper once and hands back what it printed.</summary>
    private static async Task<string?> RunProtocolHelperAsync(string helper, string token,
        string[] command, string subject, CancellationToken cancellationToken)
    {
        try
        {
            var start = new ProcessStartInfo(helper)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            };
            // Arguments, not a shell line: a token does not belong in a
            // command line a shell would log or expand.
            start.ArgumentList.Add(command[0]);
            start.ArgumentList.Add(token);
            foreach (string rest in command.Skip(1)) start.ArgumentList.Add(rest);
            using Process? helperProcess = Process.Start(start);
            if (helperProcess == null) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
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

    /// <summary>The helper's answer, as deck rows.</summary>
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
                // Numbered by what came back, not by the playlist's own
                // positions: a song Spotify has no metadata for is missing
                // from the answer, and a gap in the numbering would put
                // every row below it out of step with the list on screen.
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
