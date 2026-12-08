using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Text.Json;
using Secondo.Protocol;
using Secondo.Windows.Diagnostics;

namespace Secondo.Host.Input;

internal static partial class SpotifyClient
{
    private static string String(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
    private sealed class TrackListCache(string source, string contextId)
    {
        internal readonly string Source = source;
        internal readonly string ContextId = contextId;
        internal bool QueueOnly = source == "queue";

        internal string CurrentUri = "";
        internal List<VirtualDeckTrackRow> Rows = [];
        internal int Offset;
        internal bool HasMore;
        internal DateTime Updated;

        internal DateTime Touched = DateTime.UtcNow;
    }

    private static readonly SemaphoreSlim TrackListGate = new(1, 1);
    private static readonly Dictionary<string, TrackListCache> TrackLists = new();
    private sealed record TrackListView(string Requested, string Displayed);
    private static readonly Dictionary<string, TrackListView> TrackListViews = new();
    internal static TimeSpan PlaylistReadMaxAge { get; set; } = TimeSpan.FromMinutes(10);

    internal static async Task<VirtualDeckState> ReadTrackListAsync(VirtualDeckButton key,
        CancellationToken cancellationToken, bool loadMore = false)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<VirtualDeckState>("tracks", new { key, loadMore }, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe(loadMore ? "read:tracks-page" : "read:tracks");
        if (!IsConnected) return TrackListMessage(key, "disconnected");
        await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string viewId = ApiBase + key.Id;
            CheckApiAvailability();
            var local = await LocalMedia.ReadAsync(cancellationToken).ConfigureAwait(false);
            ObserveLocalTrack(local);
            string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
            JsonElement? player = await GetAsync("me/player", token, cancellationToken,
                local == null ? BackgroundReadMaxAge
                    : PlayerBehindLocal(local) ? StalePlayerRetry : MetadataReadMaxAge)
                .ConfigureAwait(false);
            string missingPlayer = local is { Playing: true, Title.Length: > 0 }
                ? PlayerStarting ? "loading" : "unavailable" : "idle";
            if (player == null)
            {
                if (_playerObservedElsewhere)
                {
                    TrackListViews.Remove(viewId);
                    return TrackListMessage(key, "idle");
                }
                return CachedTrackListFailure(key, missingPlayer);
            }
            if (NothingLoaded(player.Value))
            {
                return CachedTrackListFailure(key, missingPlayer);
            }
            string source = TrackListSource(player.Value);
            string contextId = TrackListContextId(player.Value);
            string cacheId = AccountCacheScope() + "\n" + source + "\n" + contextId;
            string currentUri = player.Value.TryGetProperty("item", out JsonElement current) ? String(current, "uri") : "";
            if (!TrackLists.TryGetValue(cacheId, out TrackListCache? cache) || cache.Source != source || cache.ContextId != contextId)
            {
                cache = new(source, contextId);
                if (!TrackLists.ContainsKey(cacheId) && TrackLists.Count >= 32)
                {
                    var inUse = new HashSet<string>(TrackListViews.Values.Select(view => view.Requested)
                        .Concat(TrackListViews.Values.Select(view => view.Displayed)), StringComparer.Ordinal);
                    string? spare = TrackLists.Where(entry => !inUse.Contains(entry.Key))
                        .OrderBy(entry => entry.Value.Touched).Select(entry => entry.Key).FirstOrDefault()
                        ?? TrackLists.Keys.First();
                    TrackLists.Remove(spare);
                }
                TrackLists[cacheId] = cache;
                if (source != "queue" && SpotifyDiskCache.Read<StoredTrackList>(AccountCacheScope(), "tracks", source,
                    PlaylistReadMaxAge) is { Rows.Count: <= 10000, Offset: >= 0 } stored
                    && stored.Updated <= DateTime.UtcNow
                    && stored.Rows.All(row => row is { Uri.Length: > 0, Id.Length: > 0, Position: >= 0 }
                        && row.Position < stored.Offset))
                {
                    cache.Rows = stored.Rows.Select(row => row.Restore()).ToList(); cache.Offset = stored.Offset;
                    cache.HasMore = stored.HasMore; cache.Updated = stored.Updated;
                }
                DiagnosticLog.Debug("SpotifyTrackListContextChanged", $"Tracks now follows {source} ({contextId}).");
            }
            if (!TrackListViews.ContainsKey(viewId) && TrackListViews.Count >= 128)
                TrackListViews.Remove(TrackListViews.Keys.First());
            TrackListViews.TryGetValue(viewId, out TrackListView? previousView);
            TrackListViews[viewId] = new(cacheId, previousView?.Displayed ?? "");
            TimeSpan age = DateTime.UtcNow - cache.Updated;
            if (!cache.QueueOnly && (cache.Updated == DateTime.MinValue || loadMore && cache.HasMore || age >= PlaylistReadMaxAge))
            {
                bool refresh = !loadMore && cache.Updated != DateTime.MinValue && age >= PlaylistReadMaxAge;
                int offset = refresh ? 0 : cache.Offset;
                JsonElement? page;
                try
                {
                    page = await GetAsync(ContextPagePath(source, offset, 50),
                        token, cancellationToken, PlaylistReadMaxAge).ConfigureAwait(false);
                }
                catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    if (await ReadProtocolPlaylistAsync(source, contextId, cancellationToken)
                        .ConfigureAwait(false) is { Count: > 0 } complete)
                    {
                        cache.Rows = complete;
                        cache.Offset = complete.Count;
                        cache.HasMore = false;
                        cache.Updated = DateTime.UtcNow;
                        SaveTrackRows(source, cache.Rows);
                        MarkTrackList(cache.Rows, player, source,
                            local == null ? null : LocalSnapshot(local).Playing, local);
                        TrackListViews[viewId] = new(cacheId, cacheId);
                        cache.CurrentUri = currentUri;
                        cache.Touched = DateTime.UtcNow;
                        return CachedTrackListState(key, cache);
                    }
                    if (cache.Rows.Count > 0)
                    {
                        MarkTrackList(cache.Rows, player, source,
                            local == null ? null : LocalSnapshot(local).Playing, local);
                        return CachedTrackListFailure(key, "unavailable",
                            $"Spotify could not refresh this playlist (HTTP {(int)error.StatusCode.Value}).");
                    }
                    DiagnosticLog.Info("SpotifyTrackListUnpaired",
                        $"Playlist items returned HTTP {(int)error.StatusCode.Value} and the client "
                        + $"protocol did not answer, so Tracks shows no list for {contextId}.");
                    return CachedTrackListFailure(key, "unpaired");
                }
                if (!cache.QueueOnly)
                {
                    if (page is not JsonElement data) return CachedTrackListFailure(key, "unavailable");
                    if (!data.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("Spotify returned an invalid playlist page.");
                    List<VirtualDeckTrackRow> received = ParsePlaylistPage(data, offset, source);
                    if (ContextArtwork(player) is { Length: > 0 } cover)
                        foreach (VirtualDeckTrackRow row in received)
                            if (row.ImageUrl.Length == 0) row.ImageUrl = cover;
                    int count = items.GetArrayLength();
                    bool hasMore = count > 0 && data.TryGetProperty("next", out JsonElement next)
                        && next.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(next.GetString());
                    bool changed = refresh && (!received.Select(row => row.Id).SequenceEqual(cache.Rows
                        .Where(row => row.Position < count).Select(row => row.Id))
                        || !hasMore && cache.Offset > count);
                    if (changed) { cache.Rows.Clear(); cache.Offset = 0; }
                    if (!refresh || changed)
                    {
                        cache.Rows.AddRange(received);
                        cache.Offset += count;
                        cache.HasMore = hasMore;
                    }
                    cache.Updated = DateTime.UtcNow;
                    SpotifyDiskCache.Write(AccountCacheScope(), "tracks", source,
                        new StoredTrackList(cache.Rows.Select(StoredTrackRow.From).ToList(), cache.Offset, cache.HasMore, cache.Updated));
                }
            }
            bool holdsCurrent = cache.Rows.Any(row => row.Uri == currentUri
                || (local is { Title.Length: > 0 } && row.Title == local.Title && row.Artist == local.Artist));
            if (cache.QueueOnly && (cache.Updated == DateTime.MinValue || !holdsCurrent
                || age >= TimeSpan.FromMinutes(5)))
            {
                JsonElement? queue = await GetAsync("me/player/queue", token, cancellationToken,
                    BackgroundReadMaxAge, cacheContext: contextId + ":" + currentUri).ConfigureAwait(false);
                if (queue is not JsonElement data) return CachedTrackListFailure(key, "unavailable");
                List<VirtualDeckTrackRow> rows = ParseQueue(data, contextId);
                if (rows.FirstOrDefault(row => row.Position == -1)?.Uri != currentUri)
                    return CachedTrackListFailure(key, "loading");
                cache.Rows = SpliceQueue(cache.Rows, rows, currentUri);
                cache.HasMore = false;
                cache.Updated = DateTime.UtcNow;
            }
            cache.CurrentUri = currentUri;
            cache.Touched = DateTime.UtcNow;
            MarkTrackList(cache.Rows, player, cache.QueueOnly ? "queue" : source,
                local == null ? null : LocalSnapshot(local).Playing, local);
            TrackListViews[viewId] = new(cacheId, cacheId);
            return CachedTrackListState(key, cache);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return CachedTrackListFailure(key,
                error is SpotifyRateLimitException { Limit.Kind: "quotaExceeded" } ? "quotaExceeded"
                    : error is SpotifyRateLimitException ? "rateLimited" : "unavailable",
                error is SpotifyRateLimitException { Limit.Kind: "quotaExceeded" }
                    ? "Spotify's developer API quota is exhausted (QUOTA_EXCEEDED). Local playback controls remain available."
                    : error is SpotifyRateLimitException ? "Spotify is rate limiting Secondo. Retrying automatically." : error.Message);
        }
        finally { TrackListGate.Release(); }
    }

    private const string CoverRequest = "cover:";

    private static async Task<VirtualDeckState> TrackCoverAsync(VirtualDeckButton key, string rowId,
        CancellationToken cancellationToken)
    {
        string url;
        await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryViewCache(key, out TrackListCache cache))
                return TrackListMessage(key, "loading");
            url = cache.Rows.FirstOrDefault(row => row.Id == rowId)?.ImageUrl ?? "";
            if (url.Length == 0) return CachedTrackListState(key, cache);
        }
        finally { TrackListGate.Release(); }
        string data = "";
        try { data = await ReadArtworkAsync(url, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException) { }
        await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryViewCache(key, out TrackListCache cache))
                return TrackListMessage(key, "loading");
            if (data.Length > 0)
                foreach (VirtualDeckTrackRow row in cache.Rows.Where(row => row.ImageUrl == url))
                    row.ImageData = data;
            return CachedTrackListState(key, cache);
        }
        finally { TrackListGate.Release(); }
    }

    private static VirtualDeckState CachedTrackListState(VirtualDeckButton key, TrackListCache cache) =>
        new() { ButtonId = key.Id, Source = "spotify-web-api", TrackList = new()
            { ContextId = cache.ContextId, Rows = cache.Rows.Select(CloneTrackRow).ToList(), HasMore = cache.HasMore,
                Message = cache.Rows.Count == 0 ? "empty" : "" } };

    private static VirtualDeckState CachedTrackListFailure(VirtualDeckButton key, string message, string error = "")
    {
        bool hasRequested = TryViewCache(key, out TrackListCache? cache);
        VirtualDeckState state;
        if ((!hasRequested || cache.Rows.Count == 0)
            && TrackListViews.TryGetValue(ApiBase + key.Id, out TrackListView? view)
            && view.Displayed != view.Requested && TrackLists.TryGetValue(view.Displayed, out var displayed))
        {
            state = CachedTrackListState(key, displayed);
            foreach (var row in state.TrackList!.Rows)
                row.Enabled = row.Current = row.Playing = row.Next = false;
        }
        else
            state = hasRequested ? CachedTrackListState(key, cache) : TrackListMessage(key, message);
        state.StateKnown = false;
        state.Quality = "stale";
        if (state.TrackList!.Rows.Count == 0) state.TrackList.Message = message;
        state.TrackList.Error = error;
        return state;
    }

    internal static async Task<VirtualDeckState> SelectTrackAsync(VirtualDeckButton key,
        string rowId, CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<VirtualDeckState>("select", new { key, rowId }, cancellationToken).ConfigureAwait(false);
        if (key.Control != VirtualDeckButton.TrackListControl) throw new InvalidOperationException("Not a track list.");
        if (rowId == "more") return await ReadTrackListAsync(key, cancellationToken, true).ConfigureAwait(false);
        if (rowId.StartsWith(CoverRequest, StringComparison.Ordinal))
            return await TrackCoverAsync(key, rowId[CoverRequest.Length..], cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("command:select-track");
        await PlaybackGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref _playbackRevision);
            Interlocked.Increment(ref _playbackCommandRevision);
            CheckApiAvailability();
            return await PlaySelectedTrackAsync(key, rowId, cancellationToken).ConfigureAwait(false);
        }
        finally { PlaybackGate.Release(); NotifyPlaybackChanged(invalidateApi: false); }
    }

    private static async Task<VirtualDeckState> PlaySelectedTrackAsync(VirtualDeckButton key,
        string rowId, CancellationToken cancellationToken)
    {
        VirtualDeckTrackRow row;
        string source, contextId;
        bool usePosition;
        await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryViewCache(key, out TrackListCache? cache))
                throw new InvalidOperationException("Refresh the track list first.");
            VirtualDeckTrackRow? selected = cache.Rows.FirstOrDefault(item => item.Id == rowId);
            if (selected is not { Enabled: true }) throw new InvalidOperationException("This song is no longer available. Refresh the list.");
            row = CloneTrackRow(selected); source = cache.Source; contextId = cache.ContextId;
            if (source == "queue")
            {
                if (row.AlbumUri.Length == 0)
                    throw new InvalidOperationException("This song is playing from an ad-hoc queue and belongs to no album, so Spotify's public API cannot start it without replacing that queue.");
                source = row.AlbumUri;
            }
            usePosition = !cache.QueueOnly && cache.Rows.Count(item => item.Uri == row.Uri) > 1;
        }
        finally { TrackListGate.Release(); }
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        var local = await LocalMedia.ReadAsync(cancellationToken).ConfigureAwait(false);
        ObserveLocalTrack(local);
        JsonElement? currentPlayer = _webPlayer;
        if (local is not { Title.Length: > 0 } || currentPlayer is not JsonElement prior
            || !prior.TryGetProperty("item", out JsonElement item)
            || Track(item) != local.Title || Artist(item) != local.Artist)
            currentPlayer = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        if (currentPlayer is JsonElement currentState && !NothingLoaded(currentState)
            && TrackListContextId(currentState) != contextId)
            throw new InvalidOperationException("Playback changed. Refresh the track list and select the song again.");
        if (usePosition)
        {
            JsonElement? latest = await GetAsync(ContextPagePath(source, row.Position, 1),
                token, cancellationToken).ConfigureAwait(false);
            if (latest is not JsonElement data || ParsePlaylistPage(data, row.Position).FirstOrDefault()?.Uri != row.Uri)
                throw new InvalidOperationException("The playlist changed. Refresh the list and select the song again.");
        }
        DiagnosticLog.Debug("SpotifyTrackSelectionRequested",
            $"Selecting '{row.Title}' ({row.Uri}) in {source} at position {row.Position}.");
        await EnsureLocalPlayerAsync(token, cancellationToken, reuseKnownDevice: true, willPlay: true).ConfigureAwait(false);
        string body = usePosition
            ? JsonSerializer.Serialize(new { context_uri = source, offset = new { position = row.Position } })
            : JsonSerializer.Serialize(new { context_uri = source, offset = new { uri = row.Uri } });
        Interlocked.Exchange(ref _selectedPlayback, null);
        await SendAsync(HttpMethod.Put, "me/player/play", token, body, cancellationToken,
            retryOnNotFound: false).ConfigureAwait(false);
        await ConfirmPlaybackAsync(row.Uri, token, cancellationToken, source, true,
            local == null ? "" : string.Join('\n', local.Title, local.Artist),
            string.Join('\n', row.Title, row.Artist)).ConfigureAwait(false);
        await TrackListGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!TryViewCache(key, out TrackListCache? cache) || cache.ContextId != contextId)
                throw new InvalidOperationException("Playback changed. Refresh the track list.");
            MarkTrackList(cache.Rows, _webPlayer, cache.QueueOnly ? "queue" : source, true);
            return CachedTrackListState(key, cache);
        }
        finally { TrackListGate.Release(); }
    }

    private static void SaveTrackRows(string source, List<VirtualDeckTrackRow> rows) =>
        SpotifyDiskCache.Write(AccountCacheScope(), "tracks", source,
            new StoredTrackList(rows.Select(StoredTrackRow.From).ToList(),
                rows.Count, false, DateTime.UtcNow));

    private sealed record StoredTrackRow(string Id, string Title, string Artist, string ImageUrl,
        string Uri, int Position, bool Enabled)
    {
        internal static StoredTrackRow From(VirtualDeckTrackRow row) =>
            new(row.Id, row.Title, row.Artist, row.ImageUrl, row.Uri, row.Position, row.Enabled);
        internal VirtualDeckTrackRow Restore() => new() { Id = Id, Title = Title ?? "", Artist = Artist ?? "",
            ImageUrl = ImageUrl ?? "", Uri = Uri, Position = Position, Enabled = Enabled };
    }
    private sealed record StoredTrackList(List<StoredTrackRow> Rows, int Offset, bool HasMore, DateTime Updated);

    private static bool TryViewCache(VirtualDeckButton key, out TrackListCache cache)
    {
        if (TrackListViews.TryGetValue(ApiBase + key.Id, out TrackListView? view)
            && TrackLists.TryGetValue(view.Requested, out cache!)) return true;
        cache = null!;
        return false;
    }

    private static bool NothingLoaded(JsonElement player) =>
        (!player.TryGetProperty("item", out JsonElement item) || item.ValueKind != JsonValueKind.Object)
        && PlaybackContext(player).Length == 0;

    private static string TrackListSource(JsonElement player)
    {
        string? uri = PlayableUri(PlaybackContext(player));
        return uri != null && (uri.StartsWith("spotify:playlist:", StringComparison.Ordinal)
            || uri.StartsWith("spotify:album:", StringComparison.Ordinal)) ? uri : "queue";
    }

    private static readonly TimeSpan StalePlayerRetry = TimeSpan.FromMilliseconds(500);

    private static bool PlayerBehindLocal(SpotifyLocalReading local) =>
        local.Title.Length > 0 && _webPlayer is { } known
        && known.TryGetProperty("item", out JsonElement item)
        && item.ValueKind == JsonValueKind.Object
        && (Track(item) != local.Title || Artist(item) != local.Artist);

    private const int QueueMemoryLimit = 300;

    private static List<VirtualDeckTrackRow> SpliceQueue(
        List<VirtualDeckTrackRow> known, List<VirtualDeckTrackRow> window, string currentUri)
    {
        int at = known.FindIndex(row => row.Uri == currentUri);
        if (at < 0)
        {
            int overlap = known.FindIndex(row => window.Any(w => w.Uri == row.Uri));
            if (overlap >= 0)
            {
                List<VirtualDeckTrackRow> rejoined = [.. known.Take(overlap), .. window];
                if (rejoined.Count > QueueMemoryLimit)
                    rejoined.RemoveRange(0, rejoined.Count - QueueMemoryLimit);
                return Renumber(rejoined, currentUri);
            }
            return Renumber(window, currentUri);
        }
        List<VirtualDeckTrackRow> joined = [.. known.Take(at), .. window];
        if (joined.Count > QueueMemoryLimit)
            joined.RemoveRange(0, joined.Count - QueueMemoryLimit);
        return Renumber(joined, currentUri);
    }

    private static List<VirtualDeckTrackRow> Renumber(List<VirtualDeckTrackRow> rows, string currentUri)
    {
        int current = rows.FindIndex(row => row.Uri == currentUri);
        if (current < 0) return rows;
        VirtualDeckTrackRow playing = rows[current];
        for (int index = current - 1; index >= 0; index--)
            if (rows[index].Uri == playing.Uri
                || (rows[index].Title == playing.Title && rows[index].Artist == playing.Artist))
            {
                rows.RemoveAt(index);
                current--;
            }
        for (int index = 0; index < current; index++)
            rows[index].Position = index - current - 1;
        return rows;
    }
    private static string ContextPagePath(string source, int offset, int limit) =>
        source.StartsWith("spotify:album:", StringComparison.Ordinal)
            ? $"albums/{source.Split(':')[2]}/tracks?limit={limit}&offset={offset}"
            : $"playlists/{source.Split(':')[2]}/items?limit={limit}&offset={offset}";

    private static string ContextArtwork(JsonElement? player) =>
        player is JsonElement state && state.TryGetProperty("item", out JsonElement item)
        && item.ValueKind == JsonValueKind.Object && item.TryGetProperty("album", out JsonElement album)
        && album.TryGetProperty("images", out JsonElement images) && images.ValueKind == JsonValueKind.Array
            ? images.EnumerateArray().Select(value => String(value, "url")).LastOrDefault() ?? ""
            : "";

    private static string PlaybackContext(JsonElement player) => player.TryGetProperty("context", out JsonElement context)
        && context.ValueKind == JsonValueKind.Object ? String(context, "uri") : "";

    private static string TrackListContextId(JsonElement player) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(PlaybackContext(player))))[..24];

    internal static List<VirtualDeckTrackRow> ParseQueue(JsonElement data, string context = "")
    {
        List<VirtualDeckTrackRow> rows = [];
        if (data.TryGetProperty("currently_playing", out JsonElement current) && current.ValueKind == JsonValueKind.Object)
            rows.Add(ParseTrack(current, -1, context));
        if (data.TryGetProperty("queue", out JsonElement queue) && queue.ValueKind == JsonValueKind.Array)
        {
            int position = 0;
            foreach (JsonElement item in queue.EnumerateArray())
                if (item.ValueKind == JsonValueKind.Object) rows.Add(ParseTrack(item, position++, context));
        }
        foreach (VirtualDeckTrackRow row in rows) row.Enabled &= row.Uri.StartsWith("spotify:track:", StringComparison.Ordinal);
        return rows;
    }

    internal static List<VirtualDeckTrackRow> ParsePlaylistPage(JsonElement page, int offset, string context = "")
    {
        List<VirtualDeckTrackRow> rows = [];
        if (!page.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array) return rows;
        foreach (JsonElement wrapper in items.EnumerateArray())
        {
            int position = offset++;
            if (wrapper.ValueKind != JsonValueKind.Object) continue;
            if (!wrapper.TryGetProperty("item", out JsonElement track) && !wrapper.TryGetProperty("track", out track))
                track = wrapper;
            if (track.ValueKind == JsonValueKind.Object && String(track, "uri").Length > 0)
                rows.Add(ParseTrack(track, position, context));
        }
        return rows;
    }

    internal static string RowId(string context, int position, string uri) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{context}:{position}:{uri}")))[..24];

    private static VirtualDeckTrackRow ParseTrack(JsonElement item, int position, string context = "")
    {
        string uri = String(item, "uri");
        string artist = item.TryGetProperty("artists", out JsonElement artists) && artists.ValueKind == JsonValueKind.Array
            ? string.Join(", ", artists.EnumerateArray().Select(value => String(value, "name")))
            : item.TryGetProperty("show", out JsonElement show) ? String(show, "name") : "";
        JsonElement images = default;
        string albumUri = "";
        if (item.TryGetProperty("album", out JsonElement album))
        {
            album.TryGetProperty("images", out images);
            if (album.ValueKind == JsonValueKind.Object) albumUri = String(album, "uri");
        }
        else item.TryGetProperty("images", out images);
        string image = images.ValueKind == JsonValueKind.Array
            ? images.EnumerateArray().Select(value => String(value, "url")).LastOrDefault() ?? "" : "";
        bool enabled = (uri.StartsWith("spotify:track:") || uri.StartsWith("spotify:episode:"))
            && (!item.TryGetProperty("is_local", out JsonElement local) || local.ValueKind != JsonValueKind.True)
            && (!item.TryGetProperty("is_playable", out JsonElement playable) || playable.ValueKind != JsonValueKind.False);
        return new() { Id = RowId(context, position, uri),
            Uri = uri, Position = position, Title = String(item, "name"), Artist = artist,
            ImageUrl = image.StartsWith("https://", StringComparison.Ordinal) ? image : "", Enabled = enabled,
            AlbumUri = albumUri.StartsWith("spotify:album:", StringComparison.Ordinal) ? albumUri : "" };
    }

    internal static void MarkTrackList(List<VirtualDeckTrackRow> rows, JsonElement? player, string source,
        bool? localPlaying = null, SpotifyLocalReading? local = null)
    {
        string uri = player is JsonElement state && state.TryGetProperty("item", out JsonElement item)
            && item.ValueKind == JsonValueKind.Object ? String(item, "uri") : "";
        int bySession = local is { Title.Length: > 0 }
            ? rows.FindIndex(row => row.Title == local.Title
                && SameSong(row.Artist, local.Artist))
            : -1;
        bool playing = localPlaying ?? (player is JsonElement p && p.TryGetProperty("is_playing", out JsonElement play)
            && play.ValueKind == JsonValueKind.True);
        string context = player is JsonElement s && s.TryGetProperty("context", out JsonElement c)
            && c.ValueKind == JsonValueKind.Object ? String(c, "uri") : "";
        int current = bySession >= 0 ? bySession
            : source == "queue" || context == source ? rows.FindIndex(row => row.Uri == uri) : -1;
        for (int i = 0; i < rows.Count; i++)
        {
            rows[i].Current = i == current;
            rows[i].Playing = i == current && playing;
            rows[i].Next = source == "queue" && current >= 0 && i == current + 1;
            if (source == "queue" && current >= 0)
                rows[i].Position = i < current ? i - current - 1 : i - current - 1 + 1;
        }
    }

    private static VirtualDeckTrackRow CloneTrackRow(VirtualDeckTrackRow row) => new()
    { Id = row.Id, Title = row.Title, Artist = row.Artist, ImageUrl = row.ImageUrl, ImageData = row.ImageData, Current = row.Current,
        Playing = row.Playing, Next = row.Next, Enabled = row.Enabled, Uri = row.Uri, Position = row.Position, AlbumUri = row.AlbumUri };
    internal static VirtualDeckState TrackListMessage(VirtualDeckButton key, string message, string error = "") =>
        new() { ButtonId = key.Id, Source = "spotify-web-api", StateKnown = false, Quality = "unknown",
            TrackList = new() { Message = message, Error = error } };
}
