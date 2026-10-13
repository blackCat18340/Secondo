using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static bool _volumeFixture;
    private static int? _volumeReading;
    private static bool _volumeSupported = true;
    private static bool _volumeApplyWrites = true;

    private static async Task VolumeChecksAsync()
    {
        Console.WriteLine("-- authoritative Spotify volume and shared budget --");
        var previousMedia = SpotifyClient.LocalMedia;
        var previousAge = SpotifyClient.BackgroundReadMaxAge;
        var previousVolumeAge = SpotifyClient.VolumeReadMaxAge;
        var previousQuiet = SpotifyClient.VolumeCommandQuietTime;
        var fake = new FakeLocalMedia { Reading = new(true, "Around the World", "Daft Punk", "local:volume",
            0, TimeSpan.FromSeconds(20).Ticks, false, "off") };
        var key = new VirtualDeckButton { Id = "spotify-volume", Actions = [Action("volume", null)] };
        async Task<SpotifyClient.SpotifySnapshot?> Read() => await SpotifyClient.ReadSnapshotAsync(default, false, requireVolume: true);
        async Task<VirtualDeckState?> Set(int level)
        {
            var action = Action("volume", null); action.Settings["level"] = level.ToString();
            return await SpotifyClient.ExecuteAsync(action, default);
        }
        int Reads() => Seen.Count(path => path == "GET /v1/me/player");
        try
        {
            _volumeFixture = true; _volumeReading = 17; _volumeSupported = true;
            _playing = true; _paused = false; _localActive = true; _phoneActive = false; _anyDevice = true;
            _playerFailure = 0; _playerItemNull = false; _trackTitle = "Around the World"; _trackCurrentId = "track1";
            SpotifyClient.ApplyApiLimit(null);
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = fake;
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(30);
            SpotifyClient.VolumeReadMaxAge = TimeSpan.FromSeconds(30);
            // Exercise the actual production quiet window. An 80 ms shortcut
            // can expire during the simulated consumer burst under build load.
            SpotifyClient.VolumeCommandQuietTime = TimeSpan.FromMilliseconds(750);
            Seen.Clear();
            var first = await Read();
            Check("a native playback snapshot reports Spotify's own volume", first is { Volume: 17, VolumeQuality: "confirmed" });
            Check("volume provenance is independent of native playback provenance",
                first != null && first.Source == "windows-media-session" && SpotifyClient.StateForButton(key, first, false) is
                    { Source: "spotify-web-api", StateKnown: true, Level: .17 });
            Seen.Clear();
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Read()));
            Check("24 desktop/phone consumers reuse one volume reading", Reads() == 0);
            _playerItemNull = true; SpotifyClient.NotifyPlaybackChanged();
            await Read(); Seen.Clear(); await Task.Delay(2100);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Read()));
            Check("an idle player with device volume does not cause two-second API polling", Reads() == 0 && (await Read())?.Volume == 17);
            fake.Reading = null;
            Check("a device volume remains readable without a loaded track or native session", (await Read()) is
                { Volume: 17, VolumeQuality: "confirmed" });
            fake.Reading = new(true, "Around the World", "Daft Punk", "local:volume", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            _playerItemNull = false; SpotifyClient.NotifyPlaybackChanged(); await Read();

            Seen.Clear();
            var request = await Set(63);
            var preview = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("volume controls target this PC's Spotify player", Seen.Contains("PUT /v1/me/player/volume?volume_percent=63&device_id=device-1"));
            Check("accepted volume commands are pending, not falsely confirmed", request is { Level: .63, StateKnown: false, Quality: "pending" });
            Check("a native playback tick cannot revert a requested volume to the old reading", preview is { Volume: 63, VolumeQuality: "pending" });
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Read()));
            Check("intermediate drag samples do not trigger player readback", Reads() == 0);
            await Set(28); await Set(73);
            await Task.Delay(850);
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Read()));
            var confirmed = await Read();
            Check("one shared read confirms the final drag sample", Reads() == 1 && confirmed is { Volume: 73, VolumeQuality: "confirmed" });

            Seen.Clear();
            await Set(70);
            var up = await SpotifyClient.ExecuteAsync(Action("volumeup", null), default);
            var down = await SpotifyClient.ExecuteAsync(Action("volumedown", null), default);
            Check("consecutive volume steps build on the latest command rather than an old reading", up?.Level == .8 && down?.Level == .7);
            Check("volume steps during a burst need no additional reads", Reads() == 0);
            await Task.Delay(850); await Read();
            await Set(0); await Task.Delay(850);
            Check("Spotify mute maps exactly to zero", (await Read()) is { Volume: 0, VolumeQuality: "confirmed" });
            await Set(100); await Task.Delay(850);
            Check("Spotify maximum maps exactly to one", SpotifyClient.StateForButton(key, (await Read())!, false).Level == 1);

            // Keep the scaled TTL longer than a 24-consumer scheduling burst.
            // A 50 ms TTL expires legitimately mid-burst under build load and
            // measures a second expiration, not failed request coalescing.
            SpotifyClient.VolumeReadMaxAge = TimeSpan.FromSeconds(1);
            _volumeReading = 22; await Task.Delay(1100); Seen.Clear();
            await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Read()));
            int externalReads = Reads();
            var externalVolume = await Read();
            Console.WriteLine($"  INFO  external volume refresh: GETs={externalReads}, actual={externalVolume?.Volume}, quality={externalVolume?.VolumeQuality}");
            Check("external Spotify volume changes refresh through one shared request", externalReads == 1 && externalVolume?.Volume == 22);
            SpotifyClient.VolumeReadMaxAge = TimeSpan.FromMilliseconds(50);
            _volumeReading = 19; await Task.Delay(65); Seen.Clear();
            for (int i = 0; i < 12; i++) await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("a hidden volume control does not poll Spotify", Reads() == 0);
            await Read();

            await Task.Delay(65); Seen.Clear();
            _readDelay = TimeSpan.FromMilliseconds(120); _captureDelayedPlayerResponse = true;
            var oldRead = Read(); await Task.Delay(25); await Set(82); await oldRead;
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            _playerItemNull = false;
            Check("an older in-flight response cannot replace the volume command", (await SpotifyClient.ReadSnapshotAsync(default, false)) is
                { Volume: 82, VolumeQuality: "pending" });
            await Task.Delay(850);
            Check("readback after the older response confirms the new volume", (await Read()) is { Volume: 82, VolumeQuality: "confirmed" });

            SpotifyClient.VolumeReadMaxAge = TimeSpan.FromSeconds(30);
            _volumeApplyWrites = false; Seen.Clear();
            await Set(52); await Task.Delay(850);
            Check("a mismatched readback does not falsely confirm an accepted command", (await Read()) is
                { Volume: 52, VolumeQuality: "pending" });
            await Task.Delay(3100);
            Check("an unapplied command resolves to the provider's actual level rather than a permanent preview", (await Read()) is
                { Volume: 82, VolumeQuality: "confirmed" } && Reads() == 1);
            _volumeApplyWrites = true;
            _phoneActive = true; SpotifyClient.NotifyPlaybackChanged();
            Check("a phone's Spotify volume is never displayed as this PC's volume", (await Read()) is
                { Volume: -1, VolumeQuality: "unknown", VolumeSupported: false });
            _phoneActive = false;

            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            _volumeReading = null;
            var unknown = await Read(); Seen.Clear();
            Check("a nullable volume never becomes a guessed 50 percent", unknown is { Volume: -1, VolumeQuality: "unknown" }
                && SpotifyClient.StateForButton(key, unknown, false) is { Enabled: false, StateKnown: false, Level: < 0 });
            await ThrowsAsync("volumeup", "has not reported a controllable volume");
            Check("unknown relative volume sends no command", !Seen.Any(path => path.StartsWith("PUT /v1/me/player/volume")));
            _volumeSupported = false; _volumeReading = 35; SpotifyClient.NotifyPlaybackChanged();
            var unsupported = await Read(); Seen.Clear();
            Check("unsupported volume controls are disabled", unsupported is { VolumeSupported: false, Volume: -1 }
                && !SpotifyClient.StateForButton(key, unsupported, false).Enabled);
            bool refused = false;
            try { await Set(60); } catch (InvalidOperationException error) { refused = error.Message.Contains("does not support volume"); }
            Check("unsupported absolute volume cannot be sent", refused && !Seen.Any(path => path.StartsWith("PUT /v1/me/player/volume")));
            _volumeSupported = true; _volumeReading = 35; SpotifyClient.NotifyPlaybackChanged(); await Read();
            using var limited = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(1)); SpotifyClient.RecordRateLimit(limited);
            Seen.Clear(); var stale = await Read();
            Check("quota cooldown keeps an honest stale Spotify reading without mixer substitution", stale is { Volume: 35, VolumeQuality: "stale" }
                && !SpotifyClient.StateForButton(key, stale, false).StateKnown && Reads() == 0);
            IntegrationMeasurements["SpotifyVolumeBudget"] = new { IdleVisibleReadsPerMinute = 2,
                DragReadbackPerBurst = 1, ContinuousWriteIntervalMs = 500, SharedConsumers = 24 };
        }
        finally
        {
            _volumeFixture = false; _volumeReading = null; _volumeSupported = true; _volumeApplyWrites = true;
            _readDelay = TimeSpan.Zero; _captureDelayedPlayerResponse = false;
            SpotifyClient.LocalMedia = previousMedia; SpotifyClient.BackgroundReadMaxAge = previousAge;
            SpotifyClient.VolumeReadMaxAge = previousVolumeAge; SpotifyClient.VolumeCommandQuietTime = previousQuiet;
            SpotifyClient.ApplyApiLimit(null);
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
