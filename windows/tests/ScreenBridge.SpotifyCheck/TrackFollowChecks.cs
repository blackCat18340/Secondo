using System.Collections.Concurrent;
using System.Diagnostics;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task TrackFollowChecksAsync()
    {
        Console.WriteLine("-- tracks follows playback outside the deck --");
        var previous = SpotifyClient.LocalMedia;
        var fake = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:shared-cover",
            0, TimeSpan.FromSeconds(20).Ticks, false, "off") };
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = fake;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(5);
            _playing = true; _paused = false; _localActive = true; _phoneActive = false;
            _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist;
            var key = ListKey(); key.Id = "external-list";
            var first = await SpotifyClient.ReadTrackListAsync(key, default);
            _trackCurrentId = "track2"; _trackTitle = "Another song"; _trackPlaybackContext = OtherTrackPlaylist;
            fake.Reading = fake.Reading! with { Title = _trackTitle };
            Seen.Clear();
            var local = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("a same-cover track change supplies local feedback without HTTP", local?.Title == _trackTitle && Seen.Count == 0);
            var changed = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("an external playlist not on a key replaces tracks before the five-second cache expires",
                changed.TrackList is { Rows.Count: 1 } && changed.TrackList.ContextId != first.TrackList!.ContextId
                && changed.TrackList.Rows[0] is { Uri: "spotify:track:track2", Current: true }
                && Seen.Count(path => path == "GET /v1/me/player") == 1);
            Seen.Clear();
            _ = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("reading the unchanged playlist again costs no extra HTTP", Seen.Count == 0);

            _trackPlaybackContext = TrackPlaylist;
            fake.Reading = fake.Reading with { Artist = "Changed artist" };
            Seen.Clear();
            changed = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("an artist-only change also refreshes the playback context", changed.TrackList!.Rows.Count == 2
                && Seen.Count(path => path == "GET /v1/me/player") == 1);

            _trackPlaybackContext = OtherTrackPlaylist; _trackTitle = "Paused external song"; _paused = true;
            fake.Reading = fake.Reading with { Title = _trackTitle, Playing = false };
            changed = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("tracks follows an externally changed song even while paused", changed.TrackList!.Rows.Count == 1
                && changed.TrackList.Rows[0] is { Current: true, Playing: false });

            // Third-party playlists can return 403 under Spotify's current
            // development-mode rules. Their live queue must replace old rows.
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _trackPlaybackContext = TrackPlaylist; _trackTitle = "Restricted playlist song"; _paused = false;
            fake.Reading = fake.Reading with { Title = _trackTitle, Artist = "Daft Punk", Playing = true };
            _selectionQueue = ["track3", "track4"]; _trackPageFailure = 403;
            TimeSpan previousPlaylistAge = SpotifyClient.PlaylistReadMaxAge;
            SpotifyClient.PlaylistReadMaxAge = TimeSpan.Zero;
            Seen.Clear();
            var restricted = await SpotifyClient.ReadTrackListAsync(key, default);
            SpotifyClient.PlaylistReadMaxAge = previousPlaylistAge;
            Check("a restricted playlist shows its real queue instead of the previous playlist", restricted is { StateKnown: true }
                && restricted.TrackList is { Rows.Count: 3, HasMore: false }
                && restricted.TrackList.Rows.Select(row => row.Uri).SequenceEqual(["spotify:track:track2", "spotify:track:track3", "spotify:track:track4"])
                && restricted.TrackList.Rows[0] is { Current: true, Playing: true });
            Seen.Clear();
            _ = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("restricted playlist access is not retried on every poll", Seen.Count == 0);
            Seen.Clear();
            // Not being allowed to list the playlist does not stop a song
            // inside it being started: the offset names the track's URI and
            // Spotify resolves it. This is the same request the listable
            // path already sends, so refusing it here was an asymmetry, not
            // a safeguard.
            _body = string.Empty; string? failed = null;
            try { await SpotifyClient.SelectTrackAsync(key, restricted.TrackList!.Rows[1].Id, default); }
            catch (InvalidOperationException error) { failed = error.Message; }
            Check("a row in a playlist Spotify will not list is still selectable",
                failed == null && _body.Contains("\"context_uri\":\"" + TrackPlaylist + "\"", StringComparison.Ordinal)
                && _body.Contains("spotify:track:track3", StringComparison.Ordinal), failed ?? _body);
            Check("selecting it never replaces the queue with a bare track list",
                !_body.Contains("\"uris\"", StringComparison.Ordinal)
                && !Seen.Any(path => path.Contains("/me/player/next", StringComparison.Ordinal)), _body);
        }
        finally
        {
            _trackPageFailure = 0; _selectionQueue = null; _trackTitle = "Around the World";
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1"; _paused = false;
            SpotifyClient.LocalMedia = previous; SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }

    private static async Task NonblockingObserverChecksAsync()
    {
        Console.WriteLine("-- local feedback while the API is slow --");
        var previous = SpotifyClient.LocalMedia;
        var fake = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:slow-api",
            0, TimeSpan.FromSeconds(20).Ticks, false, "off") };
        var now = new VirtualDeckButton { Id = "fast-now", Actions = [Action("nowplaying", null)] };
        var play = new VirtualDeckButton { Id = "fast-play", Actions = [Action("playpause", null)] };
        var playlist = new VirtualDeckButton { Id = "cloud-playlist", Actions = [Action("play", TrackPlaylist)] };
        var tracks = ListKey(); tracks.Id = "fast-tracks";
        var states = new ConcurrentDictionary<string, VirtualDeckState>();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task? observer = null;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = fake; SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(5);
            _playing = true; _paused = false; _localActive = true; _phoneActive = false;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1"; _readDelay = TimeSpan.FromSeconds(2);
            var elapsed = Stopwatch.StartNew();
            observer = SpotifyClient.ObserveDeckAsync([now, play, playlist, tracks], state =>
            { states[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token);
            await WaitUntilAsync(() => states.ContainsKey(now.Id) && states.GetValueOrDefault(play.Id)?.Active == true, lifetime.Token);
            Console.WriteLine($"    local first feedback: {elapsed.Elapsed.TotalMilliseconds:F0} ms (API delayed 2000 ms)");
            Check("initial local feedback does not wait for the slow API", elapsed.Elapsed < TimeSpan.FromMilliseconds(300));
            fake.Reading = fake.Reading! with { Playing = false };
            elapsed.Restart(); SpotifyClient.RequestObserverRefresh();
            await WaitUntilAsync(() => states.GetValueOrDefault(play.Id)?.Active == false, lifetime.Token);
            Console.WriteLine($"    local pause feedback: {elapsed.Elapsed.TotalMilliseconds:F0} ms");
            Check("pause feedback stays responsive during an in-flight metadata read", elapsed.Elapsed < TimeSpan.FromMilliseconds(300));

            _readDelay = TimeSpan.Zero; _trackPlaybackContext = OtherTrackPlaylist; _trackCurrentId = "track2";
            _trackTitle = "External new song";
            fake.Reading = fake.Reading with { Title = _trackTitle, Playing = true };
            elapsed.Restart(); SpotifyClient.RequestObserverRefresh();
            await WaitUntilAsync(() => states.GetValueOrDefault(tracks.Id)?.TrackList?.Rows.FirstOrDefault()?.Uri == "spotify:track:track2", lifetime.Token);
            Check("switching tracks cancels the old slow read instead of queuing behind it", elapsed.Elapsed < TimeSpan.FromMilliseconds(600)
                && states[tracks.Id].TrackList!.Rows.Count == 1);
        }
        finally
        {
            lifetime.Cancel();
            if (observer != null) try { await observer; } catch (OperationCanceledException) { }
            _readDelay = TimeSpan.Zero; _trackTitle = "Around the World";
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            SpotifyClient.LocalMedia = previous; SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition()) await Task.Delay(5, ct);
    }
}
