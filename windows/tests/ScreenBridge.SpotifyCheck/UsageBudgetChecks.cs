using System.Collections.Concurrent;
using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task UsageBudgetChecksAsync()
    {
        Console.WriteLine("-- visible-page API budget and durable HTTP accounting --");
        var priorMedia = SpotifyClient.LocalMedia;
        var priorAge = SpotifyClient.BackgroundReadMaxAge;
        var priorMetadataAge = SpotifyClient.MetadataReadMaxAge;
        var priorPlaylistAge = SpotifyClient.PlaylistReadMaxAge;
        var priorDirectory = SpotifyUsage.DirectoryPath;
        var priorClock = SpotifyUsage.Clock;
        string? usageFixtureRoot = null;
        var local = new FakeLocalMedia { Reading = new(true, "Song track2", "Daft Punk", "local:usage",
            0, TimeSpan.FromSeconds(200).Ticks, false, "off") };
        var key = ListKey(); key.Id = "usage-tracks";
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = local;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromMilliseconds(10);
            SpotifyClient.MetadataReadMaxAge = TimeSpan.FromSeconds(2);
            SpotifyClient.PlaylistReadMaxAge = TimeSpan.FromMinutes(10);
            SpotifyUsage.DirectoryPath = null; SpotifyUsage.Reset();
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track2"; _trackTitle = "Song track2";
            _playing = true; _paused = false; _localActive = true; _phoneActive = false;
            Seen.Clear();
            for (int index = 0; index < 4; index++)
            {
                await SpotifyClient.ReadTrackListAsync(key, default);
                await SpotifyClient.ReadSnapshotAsync(default, false, true);
                await Task.Delay(20);
            }
            Check("Tracks and metadata share one context read, not the cloud-only polling age",
                Seen.Count(path => path == "GET /v1/me/player") == 1);
            Check("unchanged playlist contents are fetched once",
                Seen.Count(path => path.Contains("/items?limit=50", StringComparison.Ordinal)) == 1);
            int initial = Seen.Count;
            await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
            var paused = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("local pause changes the current row without another Web API request",
                Seen.Count == initial && paused.TrackList!.Rows.Single(row => row.Current).Playing == false);
            var seek = Action("seek", null); seek.Settings["level"] = "65";
            await SpotifyClient.ExecuteAsync(seek, default);
            await SpotifyClient.ReadSnapshotAsync(default, false, true);
            Check("local seeking keeps the cloud context cache valid", Seen.Count == initial);
            var counted = SpotifyUsage.Read();
            Check("HTTP totals match the handler; cache hits and native commands are not counted",
                counted.Last30Seconds.WebApi == Seen.Count && counted.Last30Seconds.Images == 0);

            local.Reading = local.Reading! with { Title = "External new song", Playing = true };
            _trackTitle = "External new song"; _trackCurrentId = "track2"; _trackPlaybackContext = OtherTrackPlaylist;
            var switched = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("an external playlist switch refreshes immediately even with a shared album cover",
                switched.TrackList!.ContextId != paused.TrackList!.ContextId && switched.TrackList.Rows.Count == 1
                && Seen.Count(path => path == "GET /v1/me/player") == 2);

            SpotifyClient.MetadataReadMaxAge = TimeSpan.FromMilliseconds(1);
            await Task.Delay(10);
            await SpotifyClient.ReadTrackListAsync(key, default);
            Check("low-frequency correction still refreshes the playback context",
                Seen.Count(path => path == "GET /v1/me/player") == 3);
            SpotifyClient.MetadataReadMaxAge = TimeSpan.FromSeconds(2);
            Seen.Clear();
            string missing = "spotify:playlist:deniedbudgetcover";
            for (int index = 0; index < 5; index++) await SpotifyClient.CoverAsync(missing, default);
            Check("denied cover metadata is not retried on every observation",
                Seen.Count(path => path == "GET /v1/playlists/deniedbudgetcover") == 1);

            bool visible = false;
            var states = new ConcurrentDictionary<string, VirtualDeckState>();
            using (var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                Seen.Clear(); SpotifyClient.NotifyPlaybackChanged();
                Task observation = SpotifyClient.ObserveDeckAsync([key], state =>
                    { states[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token, _ => visible);
                await Task.Delay(100);
                Check("hidden Spotify pages make zero HTTP requests", Seen.Count == 0 && states.IsEmpty);
                visible = true; SpotifyClient.RequestObserverRefresh();
                await WaitUntilAsync(() => states.ContainsKey(key.Id), lifetime.Token);
                Check("opening a page publishes its Tracks immediately", states[key.Id].TrackList!.Rows.Count == 1);
                visible = false; SpotifyClient.RequestObserverRefresh();
                await Task.Delay(40); int hiddenStart = Seen.Count;
                await Task.Delay(100);
                Check("leaving a page stops its Spotify background reads", Seen.Count == hiddenStart);
                lifetime.Cancel();
                try { await observation; } catch (OperationCanceledException) { }
            }
            var pinned = new VirtualDeckButton { Id = "pinned", Pinned = true, Column = 1 };
            var blockedPin = new VirtualDeckButton { Id = "blocked-pin", Pinned = true };
            var page = new VirtualDeckPage { Buttons = [new() { Id = "own" }] };
            var profile = new VirtualDeckProfile { Pages = [page, new() { Buttons = [pinned, blockedPin] }] };
            Check("Desktop and Android visibility includes only non-overlapping pinned keys",
                VirtualDeckVisibility.Buttons(profile, page).Select(button => button.Id).SequenceEqual(["own", "pinned"]));

            usageFixtureRoot = Path.Combine(Path.GetTempPath(), "ScreenBridge.Tests",
                "spotify-api-budget", Guid.NewGuid().ToString("N"));
            string directory = Path.Combine(usageFixtureRoot, "usage-check");
            SpotifyUsage.DirectoryPath = directory; SpotifyUsage.Reset();
            var now = DateTimeOffset.UtcNow;
            SpotifyUsage.Clock = () => now;
            string client = Guid.NewGuid().ToString("N");
            using (var attempt = SpotifyUsage.Begin("webApi", "GET", "https://api.spotify.com/v1/playlists/private-id/items?token=secret", client))
                attempt.Complete(429);
            using (var attempt = SpotifyUsage.Begin("oauth", "POST", "https://accounts.spotify.com/api/token", client))
                attempt.Complete(200);
            using (var attempt = SpotifyUsage.Begin("image", "GET", "https://cdn.test/private-cover?secret=yes", client))
                attempt.Fail("networkError");
            using (var attempt = SpotifyUsage.Begin("webApi", "PUT", "https://api.spotify.com/v1/me/player/play", client))
                attempt.Complete(204);
            var report = SpotifyUsage.Read(client);
            Check("start and completion records count as one HTTP attempt", report.Last30Seconds.WebApi == 2);
            Check("Web API, OAuth and cover downloads are separate counts",
                report.Last30Seconds.OAuth == 1 && report.Last30Seconds.Images == 1);
            Check("429 responses and transport failures are counted",
                report.Last30Seconds.Endpoints.Sum(endpoint => endpoint.Rejected429) == 1
                && report.Last30Seconds.Endpoints.Sum(endpoint => endpoint.NoResponse) == 1);
            SpotifyUsage.Reset();
            Check("usage survives restart without counting journal completions twice", SpotifyUsage.Read(client).LastHour.WebApi == 2);
            Check("client counters stay separate", SpotifyUsage.Read("another-client").LastHour.WebApi == 0);
            string journal = string.Join('\n', Directory.EnumerateFiles(directory, "http-*.jsonl").Select(File.ReadAllText));
            Check("journal redacts Client ID, query strings, playlist IDs and image addresses",
                !journal.Contains(client, StringComparison.Ordinal) && !journal.Contains("secret", StringComparison.Ordinal)
                && !journal.Contains("private-id", StringComparison.Ordinal) && !journal.Contains("cdn.test", StringComparison.Ordinal));
            now = now.AddSeconds(31);
            Check("rolling 30-second count expires while hourly totals remain",
                SpotifyUsage.Read(client).Last30Seconds.WebApi == 0 && SpotifyUsage.Read(client).LastHour.WebApi == 2);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(directory)!, "accounting-check.json"),
                JsonSerializer.Serialize(new { Scope = "Synthetic HTTP fixture, not this user's API traffic", Report = report },
                    new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            SpotifyUsage.Clock = priorClock; SpotifyUsage.DirectoryPath = priorDirectory; SpotifyUsage.Reset();
            SpotifyClient.LocalMedia = priorMedia;
            SpotifyClient.BackgroundReadMaxAge = priorAge; SpotifyClient.MetadataReadMaxAge = priorMetadataAge;
            SpotifyClient.PlaylistReadMaxAge = priorPlaylistAge;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1"; _trackTitle = "Around the World";
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            if (usageFixtureRoot is not null && Directory.Exists(usageFixtureRoot))
                Directory.Delete(usageFixtureRoot, recursive: true);
        }
    }
}
