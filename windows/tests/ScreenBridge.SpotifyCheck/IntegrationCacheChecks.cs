using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task IntegrationCacheChecksAsync()
    {
        Console.WriteLine("-- integration: shared reads, resources and durable content --");
        var cache = new SpotifyReadCache<string>(2);
        int reads = 0;
        async Task<string> Fetch(CancellationToken ct)
        {
            Interlocked.Increment(ref reads);
            await Task.Delay(40, ct);
            return "fresh";
        }
        var values = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => cache.ReadAsync("player", TimeSpan.Zero, Fetch, default)));
        Check("12 concurrent forced reads coalesce into one request", reads == 1 && values.All(value => value == "fresh"));
        IntegrationMeasurements["ForcedReads"] = new { Consumers = values.Length, Fetches = reads };
        await cache.ReadAsync("player", TimeSpan.Zero, Fetch, default);
        Check("a subsequent forced read does not reuse an old response", reads == 2);
        await cache.ReadAsync("playlist", TimeSpan.FromMinutes(1), () => Task.FromResult("rows"), default);
        cache.Invalidate(key => key == "player");
        Check("playback invalidation leaves playlist content intact", !cache.TryRead("player", TimeSpan.FromMinutes(1), out _)
            && cache.TryRead("playlist", TimeSpan.FromMinutes(1), out var rows) && rows == "rows");

        using var canceled = new CancellationTokenSource();
        Task<string> first = cache.ReadAsync("shared", TimeSpan.Zero, Fetch, canceled.Token);
        Task<string> second = cache.ReadAsync("shared", TimeSpan.Zero, Fetch, default);
        canceled.Cancel();
        bool canceledReader = false;
        try { await first; } catch (OperationCanceledException) { canceledReader = true; }
        Check("canceling one reader does not cancel another consumer's shared request", canceledReader && await second == "fresh" && reads == 3);

        var old = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> stale = cache.ReadAsync("generation", TimeSpan.Zero, () => old.Task, default);
        cache.Invalidate(key => key == "generation");
        Task<string> newer = cache.ReadAsync("generation", TimeSpan.Zero, () => Task.FromResult("new"), default);
        Check("a new resource generation does not wait for an obsolete in-flight request", await newer == "new" && !stale.IsCompleted);
        old.SetResult("old"); await stale;
        Check("an obsolete response cannot overwrite a newer resource generation", cache.TryRead("generation", TimeSpan.FromMinutes(1), out var newest) && newest == "new");

        var slowVolume = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<string> volumeRead = cache.ReadAsync("priority-player", TimeSpan.Zero, () => slowVolume.Task, default);
        Task<string> foregroundRead = cache.ReadAsync("priority-player", TimeSpan.Zero,
            _ => Task.FromResult("selected-context"), default, supersedePending: true);
        Check("a foreground read can supersede a pending background read without canceling its consumer",
            await foregroundRead == "selected-context" && !volumeRead.IsCompleted);
        slowVolume.SetResult("old-volume-context");
        Check("the retired reader completes but cannot overwrite the foreground answer",
            await volumeRead == "old-volume-context" && cache.TryRead("priority-player", TimeSpan.FromMinutes(1), out var selected)
            && selected == "selected-context");
        int unnecessaryReads = 0;
        string freshCommand = await cache.ReadAsync("priority-player", TimeSpan.FromMinutes(1),
            _ => { unnecessaryReads++; return Task.FromResult("unnecessary"); }, default, supersedePending: true);
        Check("foreground priority still reuses fresh cache and does not add API reads",
            freshCommand == "selected-context" && unnecessaryReads == 0);

        var pinned = new SpotifyReadCache<string>(2);
        var flights = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int pinnedFetches = 0;
        Task<string>[] active = flights.Select((flight, index) => pinned.ReadAsync("pin-" + index, TimeSpan.Zero,
            () => { pinnedFetches++; return flight.Task; }, default)).ToArray();
        Task<string> joined = pinned.ReadAsync("pin-0", TimeSpan.Zero,
            () => { pinnedFetches++; return flights[0].Task; }, default);
        Check("cache pressure never evicts an in-flight request and duplicates its fetch", pinnedFetches == 3);
        foreach (var flight in flights) flight.SetResult("done");
        await Task.WhenAll(active.Append(joined));

        var temporary = new SpotifyReadCache<string>(cacheMaxAge: value => value == "loading" ? TimeSpan.Zero : TimeSpan.FromMinutes(1));
        await temporary.ReadAsync("player", TimeSpan.Zero, () => Task.FromResult("loading"), default);
        Check("temporary player absence cannot inherit the long metadata cache lifetime", !temporary.TryRead("player", TimeSpan.FromMinutes(2), out _));

        await SharedTrackContentChecksAsync();
        await DurableContentChecksAsync();
    }

    private static async Task SharedTrackContentChecksAsync()
    {
        var previousMedia = SpotifyClient.LocalMedia;
        TimeSpan previousAge = SpotifyClient.BackgroundReadMaxAge;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            _playing = true; _paused = false; _phoneActive = false; _localActive = true;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            var keys = Enumerable.Range(0, 12).Select(i => { var key = ListKey(); key.Id = "shared-list-" + i; return key; }).ToArray();
            Seen.Clear();
            var lists = await Task.WhenAll(keys.Select(key => SpotifyClient.ReadTrackListAsync(key, default)));
            Check("12 Tracks consumers share one player read and one playlist page", Seen.Count(path => path == "GET /v1/me/player") == 1
                && Seen.Count(path => path.Contains("/items?", StringComparison.Ordinal)) == 1 && lists.All(state => state.TrackList?.Rows.Count == 2));
            IntegrationMeasurements["SharedTracks"] = new { Consumers = keys.Length,
                PlayerReads = Seen.Count(path => path == "GET /v1/me/player"),
                PlaylistPageReads = Seen.Count(path => path.Contains("/items?", StringComparison.Ordinal)) };
            await SpotifyClient.ReadTrackListAsync(keys[0], default, loadMore: true);
            Seen.Clear();
            var another = await SpotifyClient.ReadTrackListAsync(keys[11], default);
            Check("pagination is shared rather than fetched again for each button", another.TrackList is { Rows.Count: 3, HasMore: false } && Seen.Count == 0);

            await SpotifyClient.CoverAsync(TrackPlaylist, default);
            Seen.Clear();
            await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
            Seen.Clear();
            await SpotifyClient.CoverAsync(TrackPlaylist, default);
            await SpotifyClient.ReadTrackListAsync(keys[0], default);
            Check("play/pause refreshes playback without refetching cover metadata or playlist pages",
                Seen.Count(path => path == "GET /v1/me/player") <= 1
                && !Seen.Any(path => path.StartsWith("GET /v1/playlists/", StringComparison.Ordinal)));
        }
        finally
        {
            SpotifyClient.LocalMedia = previousMedia;
            SpotifyClient.BackgroundReadMaxAge = previousAge;
            _paused = false;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }

    private static async Task DurableContentChecksAsync()
    {
        string? previousPath = SpotifyDiskCache.DirectoryPath;
        var previousMedia = SpotifyClient.LocalMedia;
        TimeSpan previousAge = SpotifyClient.BackgroundReadMaxAge;
        var settings = SpotifyStore.Load();
        string directory = Path.Combine(AppContext.BaseDirectory, "spotify-content-" + Guid.NewGuid().ToString("N"));
        SpotifyDiskCache.DirectoryPath = directory;
        try
        {
            SpotifyDiskCache.Write("account-a", "cover", "playlist", "cover-data");
            Check("disk content can be reused across memory-cache lifetimes", SpotifyDiskCache.Read<string>("account-a", "cover", "playlist", TimeSpan.FromMinutes(1)) == "cover-data");
            Check("disk content is isolated by account, kind and lifetime",
                SpotifyDiskCache.Read<string>("account-b", "cover", "playlist", TimeSpan.FromMinutes(1)) == null
                && SpotifyDiskCache.Read<string>("account-a", "tracks", "playlist", TimeSpan.FromMinutes(1)) == null
                && SpotifyDiskCache.Read<string>("account-a", "cover", "playlist", TimeSpan.Zero) == null);
            string generated = Directory.GetFiles(directory).Single();
            File.WriteAllText(generated, "{broken");
            Check("corrupt disk content is a cache miss", SpotifyDiskCache.Read<string>("account-a", "cover", "playlist", TimeSpan.FromMinutes(1)) == null);
            for (int i = 0; i < 260; i++) SpotifyDiskCache.Write("account-a", "image", i.ToString(), "image-data");
            Check("disk content remains bounded to 256 generated files", Directory.GetFiles(directory, "*.json").Length <= 256);
            Check("cached content does not contain credentials", Directory.GetFiles(directory).All(path =>
                !File.ReadAllText(path).Contains("test-access", StringComparison.Ordinal)
                && !File.ReadAllText(path).Contains("test-refresh", StringComparison.Ordinal)));

            SpotifyClient.LocalMedia = new FakeLocalMedia(); SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            _playing = true; _paused = false; _phoneActive = false; _localActive = true;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            await SpotifyClient.SaveUserConnectionAsync(settings, default);
            var key = ListKey(); key.Id = "durable-list";
            await SpotifyClient.ReadTrackListAsync(key, default);
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            Seen.Clear();
            var restored = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a new memory-cache lifetime reuses durable playlist rows after confirming the live context", restored.TrackList?.Rows.Count == 2
                && Seen.Count(path => path == "GET /v1/me/player") == 1 && !Seen.Any(path => path.Contains("/items?", StringComparison.Ordinal)));
            Check("durable rows preserve private URI and original playlist offsets", restored.TrackList!.Rows[1] is { Uri: "spotify:track:track3", Position: 2 });
            await SpotifyClient.SelectTrackAsync(key, restored.TrackList.Rows[1].Id, default);
            using (var body = System.Text.Json.JsonDocument.Parse(_body))
                Check("a restored row still selects the correct song in its original playlist", _trackCurrentId == "track3"
                    && body.RootElement.GetProperty("context_uri").GetString() == TrackPlaylist
                    && body.RootElement.GetProperty("offset").GetProperty("uri").GetString() == "spotify:track:track3"
                    && !body.RootElement.TryGetProperty("uris", out _));
            var otherAccount = SpotifyStore.Load(); otherAccount.CacheNamespace = Guid.NewGuid().ToString("N");
            await SpotifyClient.SaveUserConnectionAsync(otherAccount, default);
            Seen.Clear(); _trackPageFailure = 503;
            var isolated = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("another account cannot inherit a previous account's durable playlist", isolated.TrackList?.Rows.Count == 0 && !isolated.StateKnown);
        }
        finally
        {
            _trackPageFailure = 0;
            SpotifyDiskCache.DirectoryPath = previousPath;
            SpotifyClient.LocalMedia = previousMedia; SpotifyClient.BackgroundReadMaxAge = previousAge;
            await SpotifyClient.SaveUserConnectionAsync(settings, default);
            foreach (string path in Directory.GetFiles(directory)) File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
