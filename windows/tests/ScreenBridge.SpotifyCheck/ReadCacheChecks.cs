using System.Net;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task ReadCacheChecksAsync()
    {
        var cache = new SpotifyReadCache<string>(cacheWhen: value => value.Length > 0);
        int reads = 0;
        async Task<string> Fetch()
        {
            Interlocked.Increment(ref reads);
            await Task.Delay(30);
            return "cover";
        }
        string[] values = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => cache.ReadAsync("cover", TimeSpan.FromMinutes(1), Fetch, default)));
        Check("simultaneous reads share one request", reads == 1 && values.All(value => value == "cover"));
        Check("successful cached content remains available", cache.TryRead("cover", TimeSpan.FromMinutes(1), out var value) && value == "cover");
        cache.Invalidate();
        Check("commands invalidate earlier background readings", !cache.TryRead("cover", TimeSpan.FromMinutes(1), out _));
        await cache.ReadAsync("cover", TimeSpan.FromMinutes(1), Fetch, default);
        Check("invalidated readings are fetched again", reads == 2);
        await cache.ReadAsync("empty", TimeSpan.FromMinutes(1), () => Task.FromResult(""), default);
        Check("empty artwork is not cached as a successful download", !cache.TryRead("empty", TimeSpan.FromMinutes(1), out _));

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        bool propagated = false;
        try { await cache.ReadAsync("canceled", TimeSpan.FromMinutes(1), Fetch, canceled.Token); }
        catch (OperationCanceledException) { propagated = true; }
        Check("cancellation propagates without caching content", propagated && !cache.TryRead("canceled", TimeSpan.FromMinutes(1), out _));

        var inFlight = new TaskCompletionSource<string>();
        Task<string> pending = cache.ReadAsync("old", TimeSpan.FromMinutes(1), () => inFlight.Task, default);
        cache.Invalidate();
        inFlight.SetResult("old response");
        await pending;
        Check("a read started before a command cannot revalidate stale content", !cache.TryRead("old", TimeSpan.FromMinutes(1), out _));
        bool failed = false;
        try { await cache.ReadAsync("failure", TimeSpan.FromMinutes(1), () => Task.FromException<string>(new HttpRequestException("offline")), default); }
        catch (HttpRequestException) { failed = true; }
        string recovery = await cache.ReadAsync("failure", TimeSpan.FromMinutes(1), () => Task.FromResult("recovered"), default);
        Check("a failed request releases the gate and does not poison its cache", failed && recovery == "recovered");
    }

    private static async Task RateLimitRecoveryChecksAsync()
    {
        Console.WriteLine("-- shared polling and transient read recovery --");
        await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        _playing = true; _paused = false; _phoneActive = false; _localActive = true;
        _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
        SpotifyClient.BackgroundReadMaxAge = SpotifyClient.PollInterval;
        SpotifyClient.NotifyPlaybackChanged();
        var key = ListKey();
        key.Id = "rate-limit-list";
        try
        {
            Seen.Clear(); _readDelay = TimeSpan.FromMilliseconds(50);
            var reads = Enumerable.Range(0, 10)
                .Select(_ => SpotifyClient.ReadSnapshotAsync(default, false)).ToArray();
            await Task.WhenAll(reads);
            _readDelay = TimeSpan.Zero;
            var list = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("snapshots and the track list use one player read per polling interval",
                Seen.Count(path => path == "GET /v1/me/player") == 1 && list.TrackList?.Rows.Count == 2);
            var before = await SpotifyClient.ReadSnapshotAsync(default);
            Check("the last successful snapshot has artwork", before?.Art.Length > 0);

            SpotifyClient.NotifyPlaybackChanged();
            _playerFailure = 429; _retryAfter = TimeSpan.FromSeconds(1);
            Seen.Clear();
            var limited = await SpotifyClient.ReadSnapshotAsync(default, false);
            var kept = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("429 preserves playback values and marks them stale", limited is { Quality: "stale" }
                && limited.VolumeQuality == "stale"
                && limited with { Quality = before!.Quality, VolumeQuality = before.VolumeQuality } == before);
            Check("429 preserves track rows, covers, context and paging", kept is { StateKnown: false }
                && kept.TrackList?.ContextId == list.TrackList?.ContextId
                && kept.TrackList?.Rows.Count == list.TrackList?.Rows.Count
                && kept.TrackList?.Rows[0].ImageUrl == list.TrackList?.Rows[0].ImageUrl
                && kept.TrackList?.HasMore == list.TrackList?.HasMore && kept.TrackList?.Message == "");
            var cold = ListKey(); cold.Id = "rate-limit-cold";
            var coldState = await SpotifyClient.ReadTrackListAsync(cold, default);
            Check("a cold limited list explains automatic recovery", coldState.TrackList is { Message: "rateLimited", Rows.Count: 0 });
            bool blocked = false;
            try { await SpotifyClient.ExecuteAsync(Action("next", null), default); }
            catch (SpotifyRateLimitException error) { blocked = error.RetryAfter > TimeSpan.Zero; }
            Check("cooldown blocks background reads and commands without sending more requests", blocked && Seen.Count == 1);
            _playerFailure = 0;
            await Task.Delay(1100);
            Seen.Clear();
            var recovered = await SpotifyClient.ReadSnapshotAsync(default, false);
            var recoveredList = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("polling recovers after Retry-After without reconnecting", recovered is { Playing: true }
                && recoveredList is { StateKnown: true } && recoveredList.TrackList?.Error == ""
                && Seen.Count(path => path == "GET /v1/me/player") == 1);

            SpotifyClient.NotifyPlaybackChanged(); _playerFailure = 503;
            var unavailable = await SpotifyClient.ReadSnapshotAsync(default, false);
            var retained = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("server failures retain readings without claiming fresh confirmation", unavailable is { Quality: "stale" }
                && unavailable with { Quality = recovered!.Quality } == recovered
                && retained.TrackList?.Rows.Count == recoveredList.TrackList?.Rows.Count);
            _playerFailure = 0;

            _trackPlaybackContext = OtherTrackPlaylist;
            SpotifyClient.NotifyPlaybackChanged(); _trackPageFailure = 503;
            var failedContext = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a failed new-context request retains disabled old rows without claiming the new playlist loaded",
                failedContext.TrackList?.ContextId == recoveredList.TrackList?.ContextId
                && failedContext.TrackList!.Rows.Select(row => row.Id).SequenceEqual(recoveredList.TrackList!.Rows.Select(row => row.Id))
                && failedContext.TrackList.Rows.All(row => !row.Enabled && !row.Current && !row.Playing)
                && !failedContext.StateKnown && failedContext.Quality == "stale");
            _trackPageFailure = 0;
            Seen.Clear();
            await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a failed playlist page respects backoff instead of retrying for every observer", Seen.Count == 0);
            await Task.Delay(SpotifyClient.TransientReadRetryDelay + TimeSpan.FromMilliseconds(30));
            var changedContext = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a recovered new-context request replaces the preserved list", changedContext is { StateKnown: true }
                && changedContext.TrackList?.ContextId != recoveredList.TrackList?.ContextId && changedContext.TrackList?.Rows.Count == 1);

            _coverFailure = true;
            const string coverUri = "spotify:playlist:retrycover12345678901234";
            string failed = await SpotifyClient.CoverAsync(coverUri, default);
            _coverFailure = false;
            string restored = await SpotifyClient.CoverAsync(coverUri, default);
            Check("an unsuccessful cover download is retried rather than cached forever", failed.Length == 0 && restored.Length > 0);
            Check("cover download recovery reuses previously fetched metadata",
                Seen.Count(path => path.StartsWith("GET /v1/playlists/retrycover", StringComparison.Ordinal)) == 1);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            bool canceled = false;
            try { await SpotifyClient.ReadArtworkAsync(Prefix + "uncached-cover.jpg", cancellation.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Check("artwork cancellation is not swallowed as an empty cover", canceled);

            Seen.Clear();
            var volume = Action("volume", null);
            volume.Settings["level"] = "63";
            await SpotifyClient.ExecuteAsync(volume, default); // Discover the target once after the isolated fixture reset.
            Seen.Clear();
            var confirmedVolume = await SpotifyClient.ExecuteAsync(volume, default);
            Check("an absolute volume update sends one command without device/player readback",
                confirmedVolume?.Level == .63 && Seen.SequenceEqual(["PUT /v1/me/player/volume?volume_percent=63&device_id=device-1"]));
            var volumeKey = new ScreenBridge.Protocol.VirtualDeckButton { Actions = [volume] };
            Check("API-only continuous Spotify controls use a bounded update cadence",
                await SpotifyClient.ContinuousControlIntervalAsync(volumeKey, default) >= TimeSpan.FromMilliseconds(500));

            using var dated = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            dated.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddSeconds(2));
            SpotifyClient.RecordRateLimit(dated);
            Check("HTTP-date Retry-After is respected", SpotifyClient.RateLimitRemaining > TimeSpan.FromSeconds(1));
            using var shorter = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            shorter.Headers.RetryAfter = new(TimeSpan.Zero);
            SpotifyClient.RecordRateLimit(shorter);
            Check("a shorter response cannot shorten an existing cooldown", SpotifyClient.RateLimitRemaining > TimeSpan.FromSeconds(1));
            using var missing = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            SpotifyClient.RecordRateLimit(missing);
            Check("a missing Retry-After applies a bounded default cooldown", SpotifyClient.RateLimitRemaining > TimeSpan.FromSeconds(29)
                && SpotifyClient.RateLimitRemaining <= TimeSpan.FromSeconds(30));
        }
        finally
        {
            _playerFailure = 0; _trackPageFailure = 0; _coverFailure = false; _retryAfter = TimeSpan.Zero; _readDelay = TimeSpan.Zero;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            SpotifyClient.NotifyPlaybackChanged();
        }
    }
}
