using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    /// <summary>
    /// A public playlist's songs, read from the page Spotify publishes for
    /// embedding it.
    /// </summary>
    /// <remarks>
    /// Since February 2026 the Web API returns the items of a playlist only
    /// to its owner or a collaborator; everyone else gets 403, and the
    /// playback queue — twenty songs from whatever is playing, no paging —
    /// is all that is left. That is not a list anyone can pick the thirty
    /// second song out of.
    ///
    /// The same songs are public: Spotify's own oEmbed answer points at
    /// open.spotify.com/embed/playlist/{id}, and that page carries the whole
    /// track list. It is the data any site embedding the playlist already
    /// shows. No token is sent here, and nothing private is read — only what
    /// Spotify publishes for a public playlist.
    ///
    /// ponytail: no API contract behind it, so every failure falls back to
    /// the queue rather than breaking the list.
    /// </remarks>
    private static readonly HttpClient EmbedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private const int EmbedRowLimit = 500;

    /// <summary>Off in the offline checks, which must not reach the network.</summary>
    internal static bool UseEmbedPlaylist = true;

    internal static async Task<List<VirtualDeckTrackRow>?> ReadEmbedPlaylistAsync(
        string source, string context, CancellationToken cancellationToken)
    {
        if (!UseEmbedPlaylist) return null;
        if (!source.StartsWith("spotify:playlist:", StringComparison.Ordinal)) return null;
        string id = source.Split(':')[^1];
        if (id.Length == 0 || !id.All(char.IsLetterOrDigit)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://open.spotify.com/embed/playlist/" + id);
            // A browser agent, because the page is a browser page. No
            // authorization header: this is public data and the account's
            // token has no business leaving the API host.
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using HttpResponseMessage response = await EmbedHttp
                .SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            string page = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (ParseEmbedPage(page, context) is not { Count: > 0 } rows) return null;
            DiagnosticLog.Info("SpotifyPlaylistFromEmbed",
                $"Spotify will not list {source} over the API; its public page gave {rows.Count} songs.");
            return rows;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException
            or JsonException or RegexMatchTimeoutException)
        {
            DiagnosticLog.Debug("SpotifyPlaylistEmbedUnavailable",
                $"{source}: {error.GetType().Name}: {error.Message}");
            return null;
        }
    }

    /// <summary>The songs carried by an embed page, in the playlist's order.</summary>
    internal static List<VirtualDeckTrackRow>? ParseEmbedPage(string page, string context)
    {
        Match data = EmbedPayload().Match(page);
        if (!data.Success) return null;
        using JsonDocument document = JsonDocument.Parse(data.Groups[1].Value);
        if (FindEntity(document.RootElement) is not JsonElement entity
            || !entity.TryGetProperty("trackList", out JsonElement list)) return null;
        List<VirtualDeckTrackRow> rows = [];
        foreach (JsonElement track in list.EnumerateArray())
        {
            if (rows.Count >= EmbedRowLimit) break;
            if (track.ValueKind != JsonValueKind.Object) continue;
            string uri = String(track, "uri");
            if (!uri.StartsWith("spotify:track:", StringComparison.Ordinal)
                && !uri.StartsWith("spotify:episode:", StringComparison.Ordinal)) continue;
            rows.Add(new VirtualDeckTrackRow
            {
                Id = RowId(context, rows.Count, uri),
                Uri = uri,
                Position = rows.Count,
                Title = String(track, "title"),
                // The page joins performers with a non-breaking space where
                // the API uses a plain one, and a row that reads
                // "A,<U+00A0>B" is not the same string as the API's "A, B" --
                // which is what the song playing is matched against.
                Artist = String(track, "subtitle").Replace(' ', ' '),
                Enabled = !track.TryGetProperty("isPlayable", out JsonElement playable)
                    || playable.ValueKind != JsonValueKind.False,
            });
        }
        return rows;
    }

    /// <summary>
    /// The playlist sits several layers into the page's state: the object
    /// carrying its songs, its name and its cover.
    /// </summary>
    private static JsonElement? FindEntity(JsonElement node)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                if (node.TryGetProperty("trackList", out JsonElement found)
                    && found.ValueKind == JsonValueKind.Array) return node;
                foreach (JsonProperty property in node.EnumerateObject())
                    if (FindEntity(property.Value) is { } nested) return nested;
                return null;
            case JsonValueKind.Array:
                foreach (JsonElement item in node.EnumerateArray())
                    if (FindEntity(item) is { } nested) return nested;
                return null;
            default:
                return null;
        }
    }

    private static readonly ConcurrentDictionary<string, Task> CoverFills = new();
    private static bool _coverFillStopped;

    /// <summary>
    /// Each song's own album cover, fetched behind the list that is already
    /// on screen.
    /// </summary>
    /// <remarks>
    /// The page names the songs and carries no cover for any of them, and
    /// Spotify has closed every way of reading more than one song at once
    /// over the API: tracks?ids= and albums?ids= both answer 403 to this app
    /// since February 2026.
    ///
    /// So the covers do not come from the API at all. Spotify's public
    /// oEmbed answer for a song carries thumbnail_url -- the album cover,
    /// 300x300 -- in a few hundred bytes, with no token and, crucially, no
    /// API quota. Reading them one song at a time there spends nothing the
    /// deck needs: measured on a real account, seventy covers in 4.0 s, six
    /// at a time. Reading the same seventy from /v1/tracks/{id} exhausted
    /// the account's daily quota instead, which left the whole deck rate
    /// limited for eleven hours and still produced no covers.
    ///
    /// They are saved with the rows, so a playlist pays this once.
    ///
    /// ponytail: six at a time because that is polite to a public web page,
    /// not because it was tuned. If Spotify ever restores a batch read this
    /// collapses to one API request per fifty songs.
    /// </remarks>
    internal static void StartEmbedCoverFill(string source, List<VirtualDeckTrackRow> rows)
    {
        if (CoverFills.TryGetValue(source, out Task? running) && !running.IsCompleted) return;
        CoverFills[source] = Task.Run(async () =>
        {
            int filled = 0;
            long started = Stopwatch.GetTimestamp();
            try
            {
                using var slots = new SemaphoreSlim(6, 6);
                await Task.WhenAll(rows
                    .Where(row => row.ImageUrl.Length == 0
                        && row.Uri.StartsWith("spotify:track:", StringComparison.Ordinal))
                    .Select(async row =>
                    {
                        await slots.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            if (Volatile.Read(ref _coverFillStopped)) return;
                            if (await ReadEmbedCoverAsync(row.Uri).ConfigureAwait(false) is { Length: > 0 } cover)
                            {
                                row.ImageUrl = cover;
                                Interlocked.Increment(ref filled);
                            }
                        }
                        finally { slots.Release(); }
                    })).ConfigureAwait(false);
                DiagnosticLog.Info("SpotifyPlaylistCoversFilled",
                    $"{source}: {filled} of {rows.Count} album covers in "
                    + $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms, no API quota spent.");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                DiagnosticLog.Debug("SpotifyPlaylistCoversUnavailable",
                    $"{source}: {error.GetType().Name}: {error.Message}");
            }
            finally
            {
                Volatile.Write(ref _coverFillStopped, false);
                if (filled > 0) SaveTrackRows(source, rows);
            }
        });
    }

    /// <summary>One song's album cover, from Spotify's public oEmbed answer.</summary>
    private static async Task<string> ReadEmbedCoverAsync(string uri)
    {
        if (!UseEmbedPlaylist) return "";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://open.spotify.com/oembed?url=" + uri);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            using HttpResponseMessage response = await EmbedHttp.SendAsync(request).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // One refusal is the whole page saying no; asking seventy
                // more times is how an address gets blocked.
                Volatile.Write(ref _coverFillStopped, true);
                return "";
            }
            if (!response.IsSuccessStatusCode) return "";
            return ParseOembedCover(
                await response.Content.ReadAsStringAsync().ConfigureAwait(false));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "";
        }
    }

    /// <summary>The album cover an oEmbed answer carries, if it carries one.</summary>
    internal static string ParseOembedCover(string json)
    {
        try
        {
            using JsonDocument answer = JsonDocument.Parse(json);
            string cover = String(answer.RootElement, "thumbnail_url");
            return cover.StartsWith("https://", StringComparison.Ordinal) ? cover : "";
        }
        catch (JsonException) { return ""; }
    }

    /// <summary>Waits for a cover fill, for the probe that reports on one.</summary>
    internal static Task EmbedCoverFill(string source) =>
        CoverFills.TryGetValue(source, out Task? fill) ? fill : Task.CompletedTask;

    [GeneratedRegex("<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>",
        RegexOptions.Singleline, matchTimeoutMilliseconds: 2000)]
    private static partial Regex EmbedPayload();
}
