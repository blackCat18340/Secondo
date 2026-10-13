using System.Diagnostics;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task VolumeReadPlaybackLatencyChecksAsync()
    {
        Console.WriteLine("-- playlist dispatch during a slow volume read --");
        var oldMedia = SpotifyClient.LocalMedia;
        var oldAge = SpotifyClient.VolumeReadMaxAge;
        var oldBackgroundAge = SpotifyClient.BackgroundReadMaxAge;
        Task? command = null;
        Task? reading = null;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = new FakeLocalMedia
            {
                Reading = new(true, "Around the World", "Daft Punk", "local:volume-latency",
                    0, TimeSpan.FromSeconds(200).Ticks, false, "off"),
            };
            _playing = true; _paused = false; _localActive = true; _phoneActive = false; _anyDevice = true;
            _playerFailure = 0; _playerItemNull = true;
            SpotifyClient.ApplyApiLimit(null);
            await SpotifyClient.ReadSnapshotAsync(default, false, requireVolume: true);
            // A native track can exist before the cloud has confirmed its
            // context. A volume refresh must not become a play preflight.
            _playerItemNull = false;
            SpotifyClient.VolumeReadMaxAge = TimeSpan.Zero;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            _readDelay = TimeSpan.FromSeconds(2);
            _captureDelayedPlayerResponse = true;
            Seen.Clear();
            reading = SpotifyClient.ReadSnapshotAsync(default, false, requireVolume: true);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await WaitUntilAsync(() => Seen.Contains("GET /v1/me/player"), deadline.Token);
            _readDelay = TimeSpan.Zero;
            _captureDelayedPlayerResponse = false;
            var elapsed = Stopwatch.StartNew();
            command = SpotifyClient.ExecuteAsync(Action("play", OtherTrackPlaylist), deadline.Token);
            await WaitUntilAsync(() => Seen.Any(path => path.StartsWith("PUT /v1/me/player/play", StringComparison.Ordinal)), deadline.Token);
            double dispatchMs = elapsed.Elapsed.TotalMilliseconds;
            Console.WriteLine($"  INFO  playlist PUT dispatched in {dispatchMs:F0} ms; volume read delayed 2000 ms");
            Check("an explicit playlist starts without joining an unrelated slow volume read", dispatchMs < 500);
            await command;
            await reading;
            Check("an older volume read cannot restore the previous playlist",
                (await SpotifyClient.ReadSnapshotAsync(default, false))?.Context == OtherTrackPlaylist);
        }
        finally
        {
            if (command != null) try { await command; } catch (Exception) { }
            if (reading != null) try { await reading; } catch (Exception) { }
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false; _playerItemNull = false;
            SpotifyClient.LocalMedia = oldMedia;
            SpotifyClient.VolumeReadMaxAge = oldAge;
            SpotifyClient.BackgroundReadMaxAge = oldBackgroundAge;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
