using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static bool _duplicatePlaylistFixture;

    private static async Task ApiEfficiencyChecksAsync()
    {
        Console.WriteLine("-- full command budgets, slow reads and shared observers --");
        var previousMedia = SpotifyClient.LocalMedia;
        TimeSpan previousAge = SpotifyClient.BackgroundReadMaxAge;
        TimeSpan previousDiscoveryAge = SpotifyClient.DeviceDiscoveryReadMaxAge;
        TimeSpan previousStartup = SpotifyClient.StartupTimeout;
        var local = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:efficient",
            0, TimeSpan.FromSeconds(20).Ticks, false, "off") };
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = local;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            SpotifyClient.DeviceDiscoveryReadMaxAge = TimeSpan.FromSeconds(1);
            _playing = true; _paused = false; _phoneActive = false; _localActive = true; _anyDevice = true;
            _trackTitle = local.Reading.Title; _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist;
            var keys = Enumerable.Range(0, 12).Select(i => { var key = ListKey(); key.Id = "efficiency-" + i; return key; }).ToArray();
            var lists = await Task.WhenAll(keys.Select(key => SpotifyClient.ReadTrackListAsync(key, default)));
            string selected = lists[0].TrackList!.Rows[1].Id;
            Seen.Clear();
            var elapsed = Stopwatch.StartNew();
            var result = await SpotifyClient.SelectTrackAsync(keys[0], selected, default);
            elapsed.Stop();
            int selectionRequests = Seen.Count;
            Check("a warm native playlist selection costs exactly one PUT and one verification GET", selectionRequests == 2
                && Seen.Count(path => path == "GET /v1/me/player") == 1
                && Seen.Count(path => path.StartsWith("PUT /v1/me/player/play", StringComparison.Ordinal)) == 1);
            Check("ordinary selection does not fetch devices, playlist positions or queue", !Seen.Any(path =>
                path.Contains("/devices", StringComparison.Ordinal) || path.Contains("/items?", StringComparison.Ordinal)
                || path.Contains("/queue", StringComparison.Ordinal)));
            Check("selection returns the actual new current row without refetching Tracks", _trackCurrentId == "track3"
                && result.TrackList!.Rows.Single(row => row.Current).Uri == "spotify:track:track3");
            var beforeObservers = Seen.Count;
            await Task.WhenAll(keys.Select(key => SpotifyClient.ReadTrackListAsync(key, default)));
            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => SpotifyClient.ReadSnapshotAsync(default, false, true)));
            Check("24 consumers reuse the verified command response without any extra HTTP", Seen.Count == beforeObservers);
            IntegrationMeasurements["WarmNativeSelection"] = new { HttpRequests = selectionRequests,
                PlaybackWrites = 1, VerificationReads = 1, ExtraObserverRequests = Seen.Count - beforeObservers,
                Consumers = 24, ElapsedMs = elapsed.Elapsed.TotalMilliseconds, RealAccount = false };

            // This was previously a user-visible latency regression: a forced
            // preflight joined an older slow background request before PUT.
            SpotifyClient.NotifyPlaybackChanged();
            Seen.Clear(); _readDelay = TimeSpan.FromMilliseconds(700);
            Task background = SpotifyClient.ReadSnapshotAsync(default, false, true);
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), default);
            _readDelay = TimeSpan.Zero;
            elapsed.Restart();
            await SpotifyClient.SelectTrackAsync(keys[0], selected, default);
            elapsed.Stop();
            Check("a native selection sends and confirms without waiting for an obsolete background GET", elapsed.ElapsedMilliseconds < 250
                && !background.IsCompleted && Seen.Count(path => path.StartsWith("PUT /v1/me/player/play", StringComparison.Ordinal)) == 1);
            await background;
            IntegrationMeasurements["SlowBackgroundSelection"] = new { BackgroundDelayMs = 700,
                SelectionElapsedMs = elapsed.Elapsed.TotalMilliseconds, RealAccount = false };

            // The native session can become available while an earlier cloud
            // read is in flight. Its old answer must not undo a local command.
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            local.Reading = null;
            await SpotifyClient.ReadSnapshotAsync(default, false);
            SpotifyClient.NotifyPlaybackChanged();
            Seen.Clear(); _readDelay = TimeSpan.FromMilliseconds(200); _captureDelayedPlayerResponse = true;
            Task<SpotifyClient.SpotifySnapshot?> obsolete = SpotifyClient.ReadSnapshotAsync(default, false);
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), default);
            local.Reading = new(true, _trackTitle, "Daft Punk", "local:late-native",
                0, TimeSpan.FromSeconds(20).Ticks, false, "off");
            await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
            local.Reading = local.Reading with { Playing = false };
            var obsoleteResult = await obsolete;
            Check("a pre-command cloud response cannot restore playback after a local pause", obsoleteResult is { Playing: false });
            Check("discarding an obsolete cloud response does not add any HTTP requests", Seen.Count == 1);
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            _paused = false; local.Reading = local.Reading with { Playing = true };

            // A new local identity must still force one context read, even
            // with a long cache lifetime. Saving calls must not freeze Tracks.
            _trackPlaybackContext = OtherTrackPlaylist; _trackCurrentId = "track2"; _trackTitle = "External playlist song";
            local.Reading = local.Reading with { Title = _trackTitle, ArtworkKey = "local:external-efficient" };
            Seen.Clear();
            var switched = await SpotifyClient.ReadTrackListAsync(keys[0], default);
            Check("an external playlist switch updates Tracks with one player GET and one page GET", switched.TrackList is { Rows.Count: 1 }
                && switched.TrackList.Rows[0].Uri == "spotify:track:track2" && Seen.Count == 2);
            Seen.Clear();
            await Task.WhenAll(keys.Select(key => SpotifyClient.ReadTrackListAsync(key, default)));
            Check("the external switch is shared by all other consumers without another request", Seen.Count == 0);

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _syncNativeFixture = true; _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track2";
            _trackTitle = "Song track2";
            local.Reading = local.Reading with { Title = _trackTitle, Artist = "Daft Punk", ArtworkKey = "local:workload-initial" };
            var workloadKey = ListKey(); workloadKey.Id = "representative-workload";
            await SpotifyClient.ReadTrackListAsync(workloadKey, default);
            Seen.Clear();
            await SpotifyClient.ExecuteAsync(Action("play", OtherTrackPlaylist), default);
            await SpotifyClient.ReadTrackListAsync(workloadKey, default);
            // The second playlist switch is outside SB and sends no command.
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track2"; _trackTitle = "External selection";
            local.Reading = local.Reading with { Title = _trackTitle, ArtworkKey = "local:workload-external" };
            var workloadList = await SpotifyClient.ReadTrackListAsync(workloadKey, default);
            for (int index = 0; index < 5; index++)
            {
                string id = workloadList.TrackList!.Rows[(index + 1) % 2].Id;
                workloadList = await SpotifyClient.SelectTrackAsync(workloadKey, id, default);
                await Task.WhenAll(keys.Select(key => SpotifyClient.ReadTrackListAsync(key, default)));
            }
            int writes = Seen.Count(path => path.StartsWith("PUT", StringComparison.Ordinal));
            int playerReads = Seen.Count(path => path == "GET /v1/me/player");
            Check("two playlist switches, one external, plus five selections use 14 requests with 12 Tracks consumers",
                Seen.Count == 14 && writes == 6 && playerReads == 7
                && !Seen.Any(path => path.Contains("/devices", StringComparison.Ordinal) || path.Contains("/queue", StringComparison.Ordinal)));
            IntegrationMeasurements["RepresentativeWorkload"] = new { PlaylistSwitches = 2, ExternalPlaylistSwitches = 1,
                SongSelections = 5, TracksConsumers = 12, CacheState = "warm initial playlist and local target",
                HttpRequests = Seen.Count, PlaybackWrites = writes, PlayerReads = playerReads,
                PlaylistPageReads = Seen.Count(path => path.Contains("/items?", StringComparison.Ordinal)), RealAccount = false };
            _syncNativeFixture = false;

            // A cloud-controlled mode must be verified once and then reused.
            // Previously its pending flag could keep the API on a 1s cadence
            // forever when GSMTC did not expose RepeatMode.
            _repeatMode = "off"; _repeatLagReads = 0;
            local.Reading = local.Reading with { RepeatMode = null, CanRepeat = false };
            await SpotifyClient.ReadSnapshotAsync(default, false, true);
            Seen.Clear();
            await SpotifyClient.ExecuteAsync(Action("repeat", null), default);
            var mode = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("cloud repeat confirmation enriches a native session without repeat capability", mode is
                { RepeatMode: "context", RepeatKnown: true, Quality: "confirmed" });
            int modeRequests = Seen.Count;
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => SpotifyClient.ReadSnapshotAsync(default, false, true)));
            Check("a verified cloud mode does not keep all observers on confirmation polling", modeRequests == 2 && Seen.Count == modeRequests);
            local.Reading = local.Reading with { RepeatMode = "off", CanRepeat = true };

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _duplicatePlaylistFixture = true; _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            _trackTitle = "Around the World"; local.Reading = local.Reading with { Title = _trackTitle };
            var duplicateKey = ListKey(); duplicateKey.Id = "efficient-duplicates";
            var duplicateList = await SpotifyClient.ReadTrackListAsync(duplicateKey, default);
            string duplicateRow = duplicateList.TrackList!.Rows[2].Id;
            Seen.Clear();
            await SpotifyClient.SelectTrackAsync(duplicateKey, duplicateRow, default);
            using (var body = JsonDocument.Parse(_body))
                Check("a repeated URI retains the exact occurrence and performs one position check", body.RootElement
                    .GetProperty("offset").GetProperty("position").GetInt32() == 2
                    && Seen.Count(path => path.Contains("limit=1&offset=2", StringComparison.Ordinal)) == 1);
            _trackListChanged = true; Seen.Clear(); bool rejected = false;
            try { await SpotifyClient.SelectTrackAsync(duplicateKey, duplicateRow, default); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains("playlist changed"); }
            Check("an edited duplicate position cannot play another song", rejected && !Seen.Any(path => path.StartsWith("PUT", StringComparison.Ordinal)));
            _duplicatePlaylistFixture = false; _trackListChanged = false;

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            Desktop.Running = false; _playing = false; _anyDevice = false;
            SpotifyClient.StartupTimeout = TimeSpan.FromMilliseconds(650);
            Seen.Clear(); rejected = false;
            try { await SpotifyClient.ExecuteAsync(Action("play", TrackPlaylist), default); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains("same Spotify account"); }
            Check("cold-start waiting reuses an empty device response instead of scanning every 300 ms", rejected
                && Seen.Count(path => path.Contains("/devices", StringComparison.Ordinal)) == 1
                && !Seen.Any(path => path.StartsWith("PUT", StringComparison.Ordinal)));

            var cache = new SpotifyReadCache<string>();
            var old = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<string> stale = cache.ReadAsync("player", TimeSpan.Zero, () => old.Task, default);
            cache.Store("player", "verified", DateTimeOffset.UtcNow);
            old.SetResult("obsolete"); await stale;
            Check("an older flight cannot overwrite a stored command observation", cache.TryRead("player", TimeSpan.FromMinutes(1), out var verified)
                && verified == "verified");

            var failing = new SpotifyReadCache<string>(failureDelay: _ => TimeSpan.FromMinutes(1));
            int failures = 0;
            Task<string> Fail() { failures++; return Task.FromException<string>(new HttpRequestException("offline")); }
            for (int consumer = 0; consumer < 24; consumer++)
                try { await failing.ReadAsync("player", TimeSpan.Zero, Fail, default); }
                catch (HttpRequestException) { }
            Check("a failed resource does not cause 24 consumers to retry the same HTTP request", failures == 1);
            failing.Invalidate(key => key == "player");
            Check("resource invalidation permits recovery immediately instead of inheriting old failure backoff",
                await failing.ReadAsync("player", TimeSpan.Zero, () => Task.FromResult("recovered"), default) == "recovered");

            SpotifyUsage.Reset();
            using (SpotifyUsage.Observe("command:budget-check"))
            {
                using (var write = SpotifyUsage.Begin("webApi", "PUT", Prefix + "v1/me/player/play", UserClientId)) write.Complete(204);
                using (SpotifyUsage.Observe("confirmation"))
                using (var read = SpotifyUsage.Begin("webApi", "GET", Prefix + "v1/me/player", UserClientId)) read.Complete(200);
            }
            var report = SpotifyUsage.Read();
            Check("usage separates the intent and its confirmation cause", report.Today.Triggers.Any(cause =>
                cause.Trigger == "command:budget-check" && cause.WebApi == 1) && report.Today.Triggers.Any(cause =>
                cause.Trigger == "command:budget-check/confirmation" && cause.WebApi == 1));
            using (var read = SpotifyUsage.Begin("webApi", "GET", Prefix + "v1/me/player", UserClientId)) read.Complete(200);
            Check("a completed operation cannot leak its telemetry scope into later reads", SpotifyUsage.Read().Today.Triggers.Any(cause =>
                cause.Trigger == "unattributed" && cause.WebApi == 1));
        }
        finally
        {
            _syncNativeFixture = false; _duplicatePlaylistFixture = false; _trackListChanged = false;
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            _anyDevice = true; _playing = true; _paused = false; _localActive = true; _phoneActive = false; Desktop.Running = true;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1"; _trackTitle = "Around the World";
            SpotifyClient.LocalMedia = previousMedia; SpotifyClient.BackgroundReadMaxAge = previousAge;
            SpotifyClient.DeviceDiscoveryReadMaxAge = previousDiscoveryAge; SpotifyClient.StartupTimeout = previousStartup;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
