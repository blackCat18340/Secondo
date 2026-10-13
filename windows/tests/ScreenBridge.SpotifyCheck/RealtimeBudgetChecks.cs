using System.Collections.Concurrent;
using System.Diagnostics;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task RealtimeBudgetChecksAsync()
    {
        Console.WriteLine("-- event-driven feedback without extra API polling --");
        var previous = SpotifyClient.LocalMedia;
        var metadataAge = SpotifyClient.MetadataReadMaxAge;
        var local = new FakeLocalMedia { Reading = new(true, "Realtime song", "Daft Punk", "local:realtime",
            TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(200).Ticks, false, "off") };
        var now = new VirtualDeckButton { Id = "realtime-now", Actions = [Action("nowplaying", null)] };
        var play = new VirtualDeckButton { Id = "realtime-play", Actions = [Action("playpause", null)] };
        var repeat = new VirtualDeckButton { Id = "realtime-repeat", Actions = [Action("repeat", null)] };
        var shuffle = new VirtualDeckButton { Id = "realtime-shuffle", Actions = [Action("shuffle", null)] };
        var states = new ConcurrentDictionary<string, VirtualDeckState>();
        var mirror = new ConcurrentDictionary<string, VirtualDeckState>();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        Task? first = null, second = null;
        try
        {
            SpotifyClient.LocalMedia = local;
            SpotifyClient.MetadataReadMaxAge = TimeSpan.FromMinutes(2);
            SpotifyClient.NotifyPlaybackChanged();
            first = SpotifyClient.ObserveDeckAsync([now, play, repeat, shuffle], state =>
            { states[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token);
            second = SpotifyClient.ObserveDeckAsync([now, play, repeat, shuffle], state =>
            { mirror[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token);
            await WaitUntilAsync(() => states.Count == 4 && mirror.Count == 4, lifetime.Token);
            Seen.Clear();
            var samples = new List<double>();
            for (int index = 0; index < 24; index++)
            {
                bool playing = index % 2 != 0;
                local.Reading = local.Reading! with { Playing = playing };
                var elapsed = Stopwatch.StartNew();
                local.ReportChange(); // No manual observer refresh or API invalidation.
                await WaitUntilAsync(() => states[play.Id].Active == playing && mirror[play.Id].Active == playing, lifetime.Token);
                samples.Add(elapsed.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            double p95 = samples[(int)Math.Ceiling(samples.Count * .95) - 1];
            IntegrationMeasurements["FakeLocalEvents"] = new { Samples = samples.Count, Consumers = 2,
                MeanMs = samples.Average(), P95Ms = p95, MaximumMs = samples[^1], WebApiRequests = Seen.Count };
            Console.WriteLine($"    event → both observers: mean {samples.Average():F1} ms, P95 {p95:F1} ms, max {samples[^1]:F1} ms; Web API {Seen.Count}");
            Check("external play/pause events reach both consumers without the one-second poll", p95 < 150 && samples[^1] < 300);
            Check("multiple decks share a single local event waiter", local.MaximumWaiters == 1);

            local.Reading = local.Reading! with { PositionTicks = TimeSpan.FromSeconds(140).Ticks, RepeatMode = "track", Shuffle = true };
            local.ReportChange();
            await WaitUntilAsync(() => states[now.Id].Progress > .69 && mirror[now.Id].Progress > .69
                && states[repeat.Id].Icon == "repeatone" && mirror[shuffle.Id].Active, lifetime.Token);
            Check("external seek, repeat and shuffle update without a cloud read", Seen.Count == 0);
            Check("native continuous seek is not throttled like a cloud API command",
                (await SpotifyClient.ContinuousControlIntervalAsync(now, lifetime.Token)).TotalMilliseconds == 80);
            local.Reading = local.Reading! with { CanSeek = false };
            Check("API-only continuous seek retains its request budget",
                (await SpotifyClient.ContinuousControlIntervalAsync(now, lifetime.Token)).TotalMilliseconds == 500 && Seen.Count == 0);
            local.Reading = local.Reading with { CanSeek = true };

            await SpotifyClient.ExecuteAsync(Action("playpause", null), lifetime.Token);
            local.Reading = local.Reading with { Playing = false };
            await SpotifyClient.ReadSnapshotAsync(lifetime.Token, false); // Native acknowledgement.
            local.Reading = local.Reading with { Playing = true };
            long externalResumeRevision = SpotifyClient.PlaybackRevision;
            local.ReportChange();
            // The two displays can already contain the previous ON state.
            // Wait for this native event to be consumed before asserting that
            // the next independent broker wait has no pending notification.
            await WaitUntilAsync(() => SpotifyClient.PlaybackRevision > externalResumeRevision
                && states[play.Id].Active && mirror[play.Id].Active, lifetime.Token);
            Check("an acknowledged local command cannot mask a following external change", Seen.Count == 0);

            long revision = SpotifyClient.PlaybackRevision;
            Task<bool>[] waiting = Enumerable.Range(0, 4).Select(_ => SpotifyClient.WaitForPlaybackChangeAsync(revision, lifetime.Token)).ToArray();
            Check("broker subscribers wait without polling or HTTP", waiting.All(task => !task.IsCompleted) && Seen.Count == 0);
            var notified = Stopwatch.StartNew();
            SpotifyClient.NotifyPlaybackChanged(invalidateApi: false);
            await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromMilliseconds(300));
            Check("one local event wakes all pending broker subscribers", waiting.All(task => task.Result) && notified.ElapsedMilliseconds < 300);
            Check("a change preceding the broker wait cannot be missed",
                await SpotifyClient.WaitForPlaybackChangeAsync(revision, lifetime.Token));

            // Refresh cloud-only context on a genuinely new track, including
            // a track selected externally while Spotify is paused.
            _trackTitle = "Paused event song"; _trackCurrentId = "track2"; _trackPlaybackContext = OtherTrackPlaylist;
            _playing = true; _paused = true; _localActive = true; _phoneActive = false;
            local.Reading = local.Reading with { Title = _trackTitle, Playing = false };
            Seen.Clear(); local.ReportChange();
            _readDelay = TimeSpan.FromMilliseconds(50);
            Task<SpotifyClient.SpotifySnapshot?> pausedRead = SpotifyClient.ReadSnapshotAsync(lifetime.Token, false, requireApiMetadata: true);
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), lifetime.Token);
            SpotifyClient.NotifyPlaybackChanged(invalidateApi: false);
            var paused = await pausedRead;
            _readDelay = TimeSpan.Zero;
            Check("a paused external track switch refreshes context immediately", paused?.Context == OtherTrackPlaylist
                && Seen.Count(path => path == "GET /v1/me/player") == 1);
            await SpotifyClient.ReadSnapshotAsync(lifetime.Token, false, requireApiMetadata: true);
            Check("re-reading the same paused track reuses its context", Seen.Count(path => path == "GET /v1/me/player") == 1);
        }
        finally
        {
            _readDelay = TimeSpan.Zero;
            lifetime.Cancel();
            foreach (Task task in new[] { first, second }.OfType<Task>())
                try { await task; } catch (OperationCanceledException) { }
            SpotifyClient.LocalMedia = previous;
            SpotifyClient.MetadataReadMaxAge = metadataAge;
            _trackTitle = "Around the World"; _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist; _paused = false;
            SpotifyClient.NotifyPlaybackChanged();
        }
    }
}
