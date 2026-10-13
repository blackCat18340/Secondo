using System.Reflection;
using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task ExternalPlaylistHandoffChecksAsync()
    {
        Console.WriteLine("-- external playlist handoff and out-of-order player replies --");
        var oldMedia = SpotifyClient.LocalMedia;
        var oldAge = SpotifyClient.BackgroundReadMaxAge;
        Task<VirtualDeckState>? delayed = null;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = new FakeLocalMedia
            {
                Reading = new(true, "Around the World", "Daft Punk", "local:external-handoff",
                    0, TimeSpan.FromSeconds(200).Ticks, false, "off"),
            };
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            _playing = true; _paused = false; _localActive = true; _phoneActive = false;
            _trackCurrentId = "track2"; _trackPlaybackContext = OtherTrackPlaylist;
            var key = ListKey(); key.Id = "external-handoff-no-play-buttons";
            var initial = await SpotifyClient.ReadTrackListAsync(key, default);
            string context = initial.TrackList!.ContextId;
            string[] rows = initial.TrackList.Rows.Select(row => row.Id).ToArray();

            // A background request starts in the same command revision as a
            // later authoritative reading, but captures a context-less handoff.
            SpotifyClient.NotifyPlaybackChanged();
            _trackPlaybackContext = "";
            _selectionQueue = ["track3", "track4"];
            _readDelay = TimeSpan.FromMilliseconds(750);
            _captureDelayedPlayerResponse = true;
            Seen.Clear();
            delayed = SpotifyClient.ReadTrackListAsync(key, default);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), deadline.Token);
            _trackPlaybackContext = OtherTrackPlaylist;
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            var get = typeof(SpotifyClient).GetMethod("GetAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
            await (Task<JsonElement?>)get.Invoke(null,
                ["me/player", "test-access", deadline.Token, TimeSpan.Zero, "", true])!;
            var result = await delayed;
            var snapshot = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("a retired context-less reply cannot replace an external playlist with a queue",
                result.TrackList!.ContextId == context && result.TrackList.Rows.Select(row => row.Id).SequenceEqual(rows));
            Check("a retired reply cannot erase the current external playlist metadata",
                snapshot?.Context == OtherTrackPlaylist);
            Check("discarding an old player reply does not fetch or rebuild a queue",
                !Seen.Contains("GET /v1/me/player/queue") && !Seen.Any(path => path.StartsWith("PUT", StringComparison.Ordinal)));

            SpotifyClient.NotifyPlaybackChanged();
            _localActive = false; _phoneActive = true;
            _readDelay = TimeSpan.FromMilliseconds(750); _captureDelayedPlayerResponse = true;
            Seen.Clear();
            delayed = SpotifyClient.ReadTrackListAsync(key, default);
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), deadline.Token);
            _localActive = true; _phoneActive = false;
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            await (Task<JsonElement?>)get.Invoke(null,
                ["me/player", "test-access", deadline.Token, TimeSpan.Zero, "", true])!;
            result = await delayed;
            Check("a retired remote-device reply cannot remove the current local playlist view",
                result.TrackList!.ContextId == context && result.TrackList.Rows.Select(row => row.Id).SequenceEqual(rows));
        }
        finally
        {
            if (delayed != null) try { await delayed; } catch (Exception) { }
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false; _selectionQueue = null;
            _localActive = true; _phoneActive = false;
            _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist;
            SpotifyClient.LocalMedia = oldMedia; SpotifyClient.BackgroundReadMaxAge = oldAge;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }

    private static async Task SelectionEventBudgetChecksAsync()
    {
        Console.WriteLine("-- unrelated native events must not exhaust selection confirmation --");
        var oldMedia = SpotifyClient.LocalMedia;
        var oldAge = SpotifyClient.BackgroundReadMaxAge;
        using var events = new CancellationTokenSource();
        Task? changes = null;
        Task? handoff = null;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            var fake = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk",
                "local:external-event-storm", 0, TimeSpan.FromSeconds(200).Ticks, false, "off") };
            SpotifyClient.LocalMedia = fake;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            _playing = true; _paused = false; _localActive = true; _phoneActive = false;
            _trackCurrentId = "track2"; _trackPlaybackContext = TrackPlaylist;
            var key = ListKey(); key.Id = "external-delayed-selection-no-play-buttons";
            var list = await SpotifyClient.ReadTrackListAsync(key, default);
            string[] rows = list.TrackList!.Rows.Select(row => row.Id).ToArray();
            _selectionNoOp = true;
            Seen.Clear();
            changes = Task.Run(async () =>
            {
                try
                {
                    while (!events.IsCancellationRequested)
                    {
                        await Task.Delay(20, events.Token);
                        fake.ReportChange();
                    }
                }
                catch (OperationCanceledException) when (events.IsCancellationRequested) { }
            });
            handoff = Task.Run(async () => { await Task.Delay(600); _trackCurrentId = "track3"; });
            bool confirmed = false;
            try { await SpotifyClient.SelectTrackAsync(key, list.TrackList.Rows[1].Id, default); confirmed = true; }
            catch (InvalidOperationException error) when (error.Message.Contains("has not started", StringComparison.Ordinal)) { }
            await handoff;
            Check("timeline/volume events do not consume all confirmation reads before the song starts", confirmed);
            Check("delayed external playlist selection still uses at most three confirmation reads",
                Seen.Count(path => path == "GET /v1/me/player") <= 3);
            Check("a delayed selection sends exactly one play command and no skip or queue replacement",
                Seen.Count(path => path.StartsWith("PUT /v1/me/player/play", StringComparison.Ordinal)) == 1
                && !Seen.Any(path => path.StartsWith("POST", StringComparison.Ordinal)));
            list = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("selecting a row in an unconfigured playlist preserves its source and all rows",
                list.TrackList!.Rows.Select(row => row.Id).SequenceEqual(rows)
                && list.TrackList.Rows[1] is { Current: true, Playing: true });

            // A real target-track event can still confirm promptly; spacing
            // unrelated events must not impose a fixed delay on every click.
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _trackCurrentId = "track2";
            list = await SpotifyClient.ReadTrackListAsync(key, default);
            var target = list.TrackList!.Rows[1];
            var timer = System.Diagnostics.Stopwatch.StartNew();
            handoff = Task.Run(async () =>
            {
                await Task.Delay(90);
                _trackCurrentId = "track3"; _trackTitle = target.Title;
                fake.Reading = fake.Reading! with { Title = target.Title, Artist = target.Artist };
                fake.ReportChange();
            });
            Seen.Clear();
            await SpotifyClient.SelectTrackAsync(key, target.Id, default);
            timer.Stop();
            await handoff;
            Check("the actual selected-track event confirms before the scheduled 250 ms retry",
                timer.Elapsed < TimeSpan.FromMilliseconds(250));
            IntegrationMeasurements["NativeExternalPlaylistAcknowledgement"] = new
            {
                ElapsedMs = timer.Elapsed.TotalMilliseconds, RealAccount = false,
                PlayerReads = Seen.Count(path => path == "GET /v1/me/player"),
            };
        }
        finally
        {
            events.Cancel();
            if (changes != null) await changes;
            if (handoff != null) await handoff;
            _selectionNoOp = false; _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist;
            _trackTitle = "Around the World";
            SpotifyClient.LocalMedia = oldMedia; SpotifyClient.BackgroundReadMaxAge = oldAge;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
