using System.Collections.Concurrent;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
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
