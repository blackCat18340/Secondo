using System.Collections.Concurrent;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task PlayerStartupChecksAsync()
    {
        Console.WriteLine("-- initial player metadata must not wait out the idle cache --");
        var previousMedia = SpotifyClient.LocalMedia;
        var previousAge = SpotifyClient.BackgroundReadMaxAge;
        var previousVolumeAge = SpotifyClient.VolumeReadMaxAge;
        var fake = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:startup",
            0, TimeSpan.FromSeconds(20).Ticks, false, "off") };
        var key = ListKey(); key.Id = "startup-tracks";
        async Task<SpotifyClient.SpotifySnapshot?> Volume() =>
            await SpotifyClient.ReadSnapshotAsync(default, false, requireVolume: true);
        int Reads() => Seen.Count(path => path == "GET /v1/me/player");
        try
        {
            SpotifyClient.LocalMedia = fake;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            SpotifyClient.VolumeReadMaxAge = TimeSpan.FromSeconds(30);
            _volumeFixture = true; _volumeReading = 72; _volumeSupported = true;
            _localActive = true; _phoneActive = false; _anyDevice = true;
            _paused = false; _playerFailure = 0; _playerItemNull = false;
            _trackTitle = "Around the World"; _trackCurrentId = "track1"; _trackPlaybackContext = TrackPlaylist;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _playing = false;
            var waiting = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("native playback with a 204 player response shows loading rather than asking to start playback",
                waiting.TrackList is { Message: "loading", Rows.Count: 0 });
            Check("startup does not invent a volume before the provider reports one", (await Volume()) is { Volume: -1 });
            _playing = true; Seen.Clear();
            await Task.Delay(650);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Volume()));
            var ready = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("the first playlist arrives without waiting for the 30-second idle cache",
                ready.TrackList is { Rows.Count: > 0, Message: "" });
            Check("startup volume is the provider's actual level", (await Volume()) is { Volume: 72, VolumeQuality: "confirmed" });
            Check("24 volume consumers and the track list share one startup recovery read", Reads() == 1);
            Seen.Clear();
            await Task.Delay(650);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Volume()));
            await SpotifyClient.ReadTrackListAsync(key, default);
            Check("successful startup returns immediately to the normal shared cache", Reads() == 0);

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _selectionNullReads = 1;
            waiting = await SpotifyClient.ReadTrackListAsync(key, default);
            Seen.Clear();
            await Task.Delay(650);
            ready = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a player with a temporarily null item also recovers before the idle cache expires",
                waiting.TrackList is { Message: "loading" } && ready.TrackList is { Rows.Count: > 0 }
                && Reads() == 1);

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            fake.Reading = fake.Reading! with { Playing = false }; _playing = false;
            waiting = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a genuinely paused or idle player retains the normal idle state", waiting.TrackList is { Message: "idle" });
            Seen.Clear(); await Task.Delay(650);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Volume()));
            Check("idle playback does not trigger frequent startup polling", Reads() == 0);
            fake.Reading = fake.Reading! with { Playing = true }; _playing = true;
            ready = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("resuming the same song refreshes an earlier idle read without requiring a track change",
                ready.TrackList is { Rows.Count: > 0 } && (await Volume()) is { Volume: 72 } && Reads() == 1);

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _playing = false;
            await SpotifyClient.ReadTrackListAsync(key, default);
            Seen.Clear(); await Task.Delay(8300);
            waiting = await SpotifyClient.ReadTrackListAsync(key, default);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Volume()));
            Check("startup retries stop after their bounded window instead of polling forever", Reads() == 0);
            Check("an unready provider after startup is not mislabeled as stopped native playback",
                waiting.TrackList is { Message: "unavailable", Rows.Count: 0 });
        }
        finally
        {
            _volumeFixture = false; _volumeReading = null; _volumeSupported = true;
            _playing = true; _paused = false; _playerItemNull = false;
            _selectionNullReads = 0;
            SpotifyClient.LocalMedia = previousMedia;
            SpotifyClient.BackgroundReadMaxAge = previousAge;
            SpotifyClient.VolumeReadMaxAge = previousVolumeAge;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }

    private static async Task ObserverColdStartChecksAsync()
    {
        var key = ListKey(); key.Id = "cold-observer";
        var states = new ConcurrentDictionary<string, VirtualDeckState>();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        _playerFailure = 429; _retryAfter = TimeSpan.FromMilliseconds(100);
        Task watcher = SpotifyClient.ObserveDeckAsync([key], state =>
        { states[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token);
        try
        {
            for (int index = 0; index < 50 && !states.ContainsKey(key.Id); index++)
                await Task.Delay(10, lifetime.Token);
            Check("a receiver with no successful snapshot gets a cold-start retry state",
                states.TryGetValue(key.Id, out var state) && state is { StateKnown: false }
                && state.TrackList is { Message: "rateLimited", Rows.Count: 0 });
        }
        finally
        {
            lifetime.Cancel();
            try { await watcher; } catch (OperationCanceledException) { }
            _playerFailure = 0; _retryAfter = TimeSpan.Zero;
            await Task.Delay(120);
        }
    }

    private static async Task ObserverChecksAsync()
    {
        _playing = true; _paused = false; _anyDevice = true; _localActive = true; _phoneActive = false;
        var now = new VirtualDeckButton { Id = "observer-now", Action = "spotify", Value = "nowplaying", Actions = [Action("nowplaying", null)] };
        var play = new VirtualDeckButton { Id = "observer-play", Action = "spotify", Value = "playPause", Actions = [Action("playPause", null)] };
        var states = new ConcurrentDictionary<string, VirtualDeckState>();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        Task watcher = SpotifyClient.ObserveDeckAsync([now, play], state => { states[state.ButtonId] = state; return Task.CompletedTask; }, lifetime.Token);
        async Task Wait(bool playing)
        {
            for (int index = 0; index < 150 && (!states.TryGetValue(play.Id, out var state) || state.Active != playing
                || !states.TryGetValue(now.Id, out var display) || display.Active != playing || display.IconData.Length == 0); index++)
                await Task.Delay(20, lifetime.Token);
        }
        try
        {
            await Wait(true);
            Check("receiver initially receives playing, pause icon and album cover without a click",
                states.TryGetValue(play.Id, out var playing) && playing.Active && playing.Icon == "pause"
                && states.TryGetValue(now.Id, out var initial) && initial.IconData.Length > 0);
            _paused = true; SpotifyClient.NotifyPlaybackChanged();
            await Wait(false);
            Check("external pause updates every receiver key and preserves the cover",
                states[play.Id].Icon == "play" && !states[now.Id].Active && states[now.Id].IconData.Length > 0);
            _paused = false; SpotifyClient.NotifyPlaybackChanged();
            await Wait(true);
            Check("external resume restores pause icon and matching now-playing state",
                states[play.Id].Active && states[play.Id].Icon == "pause" && states[now.Id].Active);
            Seen.Clear();
            var sought = await VirtualDeckActionExecutor.ExecuteLevelAsync(now, 75, null, lifetime.Token);
            Check("now-playing drag seeks on this PC rather than changing volume",
                Seen.Contains("PUT /v1/me/player/seek?position_ms=15000&device_id=device-1")
                && !Seen.Any(path => path.Contains("/volume?")));
            Check("seek response keeps song metadata and progress", sought != null && sought.Title.Length > 0 && sought.Progress >= 0);
        }
        finally
        {
            lifetime.Cancel();
            try { await watcher; } catch (OperationCanceledException) { }
        }
        using var limited = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
        SpotifyClient.RecordRateLimit(limited);
        Seen.Clear();
        var retained = await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, includeArtwork: false);
        Check("rate-limited readers preserve playback and respect Retry-After without issuing another API request", retained != null && Seen.Count == 0);
        await Task.Delay(1100);
        Check("playback polling recovers after Retry-After", await SpotifyClient.ReadSnapshotAsync(CancellationToken.None, includeArtwork: false) != null);
    }
}
