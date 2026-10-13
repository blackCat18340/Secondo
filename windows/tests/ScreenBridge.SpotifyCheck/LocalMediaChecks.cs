using System.Net;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private sealed class FakeLocalMedia : ISpotifyLocalMedia
    {
        internal SpotifyLocalReading? Reading;
        internal readonly List<(int Operation, long Argument)> Commands = [];
        internal bool Accepted = true;
        private readonly SemaphoreSlim _changes = new(0, 1);
        private int _waiters;
        internal int MaximumWaiters;
        internal void ReportChange() { if (_changes.CurrentCount == 0) _changes.Release(); }
        public async Task WaitForChangeAsync(CancellationToken ct)
        {
            int active = Interlocked.Increment(ref _waiters);
            MaximumWaiters = Math.Max(MaximumWaiters, active);
            try { await _changes.WaitAsync(ct); }
            finally { Interlocked.Decrement(ref _waiters); }
        }
        public Task<SpotifyLocalReading?> ReadAsync(CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return Task.FromResult(Reading); }
        public Task<bool> ExecuteAsync(int operation, long argument, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Commands.Add((operation, argument)); return Task.FromResult(Accepted); }
        public Task<string> ArtworkAsync(string key, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); return Task.FromResult(Convert.ToBase64String([1, 2, 3])); }
        internal int Invalidated;
        public void Invalidate() => Invalidated++;
    }


    /// <summary>
    /// The metadata read follows the track, not a clock.
    /// </summary>
    /// <remarks>
    /// The playlist context and the library state are the only things the
    /// Windows media session cannot answer, and neither moves while one
    /// track plays. Reading them on a timer burned a request every
    /// few seconds for an answer that had not changed, and that is what
    /// exhausted the developer quota. These hold the rule in place: nothing
    /// while paused, nothing twice for the same track, once when it changes.
    /// </remarks>
    private static async Task MetadataBudgetChecksAsync()
    {
        Console.WriteLine("-- API budget: the metadata read follows the track --");
        SpotifyClient.ApplyApiLimit(null);
        _playing = true; _paused = false; _localActive = true; _phoneActive = false;
        var fake = new FakeLocalMedia
        {
            Reading = new(true, "Budget song", "Budget artist", "local:budget-1",
                TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(200).Ticks, false, "off"),
        };
        SpotifyClient.LocalMedia = fake;
        SpotifyClient.NotifyPlaybackChanged();

        int Reads() => Seen.Count(path => path == "GET /v1/me/player");

        // A deck with a volume or play key needs the API facts.
        Seen.Clear();
        for (int index = 0; index < 10; index++)
            await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("ten reads of one playing track cost a single metadata request", Reads() == 1);

        // The window behind the track rule is a backstop: it is what notices
        // a playlist or library change made in the Spotify app during one
        // long track. It has to still fire, just rarely.
        SpotifyClient.MetadataReadMaxAge = TimeSpan.FromMilliseconds(1);
        await Task.Delay(20);
        Seen.Clear();
        await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("the backstop still catches a change made outside ScreenBridge", Reads() == 1);
        SpotifyClient.MetadataReadMaxAge = TimeSpan.FromMinutes(5);

        // A new track can mean a new playlist, so that one is asked about.
        fake.Reading = fake.Reading! with { Title = "Second song", ArtworkKey = "local:budget-2" };
        Seen.Clear();
        await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("a track change reads the context exactly once", Reads() == 1);

        // Paused, nothing can change without a press, and a press invalidates.
        fake.Reading = fake.Reading with { Playing = false };
        Seen.Clear();
        for (int index = 0; index < 10; index++)
            await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("a paused player costs nothing", Reads() == 0);

        // A deck with no key that needs them never asks at all.
        fake.Reading = fake.Reading with { Playing = true, ArtworkKey = "local:budget-3" };
        Seen.Clear();
        for (int index = 0; index < 10; index++)
            await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: false);
        Check("a deck needing no cloud-only fact never reaches the API", Reads() == 0);

        // Spotify's own volume is cloud-only; transport controls remain native.
        static VirtualDeckButton Key(string operation) => new()
        {
            Id = operation, Action = "spotify", Value = operation,
            Actions = [new VirtualDeckAction { Type = "spotify", Value = operation }],
        };
        Check("Spotify volume requires its own API reading rather than Windows mixer gain",
            SpotifyClient.NeedsApiMetadata([Key("volume"), Key("volumeup"), Key("volumedown")]));
        Check("a transport deck needs nothing from the cloud",
            !SpotifyClient.NeedsApiMetadata(
                [Key("playpause"), Key("next"), Key("previous"), Key("shuffle"),
                 Key("repeat"), Key("nowplaying"), Key("seek")]));
        Check("a play key still needs the playlist context",
            SpotifyClient.NeedsApiMetadata([Key("playpause"), Key("play")]));
        Check("a like key still needs the library state",
            SpotifyClient.NeedsApiMetadata([Key("like")]));

        // The media session reports its own changes, which is what lets the
        // deck stop reading it every second. A silent failure here would
        // leave the deck showing a stale track, so prove it attached.
        ulong reported = 0;
        bool watching = false;
        try
        {
            for (int attempt = 0; attempt < 20 && !watching; attempt++)
            {
                if (ScreenBridgeSpotifyRevision(out reported) != 0) break;
                watching = reported > 0;
                if (!watching) await Task.Delay(100);
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            Console.WriteLine("    " + error.GetType().Name + ": " + error.Message);
        }
        Check("the media session reports its own changes", watching, "revision " + reported);

        // Between reports the position is worked out from the clock, so the
        // progress bar still moves without touching the session.
        var playing = new SpotifyLocalReading(true, "Advance", "Advance",
            "local:advance", TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(200).Ticks, false, "off");
        Check("the position moves on between reports",
            SpotifyLocalMedia.Advance(playing, TimeSpan.FromSeconds(7))?.PositionTicks
                == TimeSpan.FromSeconds(17).Ticks);
        Check("a paused position is left where it is",
            SpotifyLocalMedia.Advance(playing with { Playing = false }, TimeSpan.FromSeconds(7))?.PositionTicks
                == TimeSpan.FromSeconds(10).Ticks);
        Check("running past the end asks the session instead of guessing",
            SpotifyLocalMedia.Advance(playing, TimeSpan.FromSeconds(195)) == null);
        Check("a track with no duration is never extrapolated",
            SpotifyLocalMedia.Advance(playing with { DurationTicks = 0 }, TimeSpan.FromSeconds(7))?.PositionTicks
                == TimeSpan.FromSeconds(10).Ticks);

        SpotifyClient.MetadataReadMaxAge = TimeSpan.FromMinutes(5);
        SpotifyClient.LocalMedia = new FakeLocalMedia();
        SpotifyClient.NotifyPlaybackChanged();
    }

    [System.Runtime.InteropServices.DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyRevision(out ulong revision);

    /// <summary>
    /// A playlist key knows it is the one playing.
    /// </summary>
    /// <remarks>
    /// Pressing a playlist key, or picking a row out of the track list, goes
    /// through the Web API, so the Windows media session is still describing
    /// the previous track for a moment afterwards. Both of these used to be
    /// read together, and the mismatch was taken to mean "no idea which
    /// playlist this is": the key someone had just pressed came back OFF,
    /// and the track list fell back to the queue, where picking a row sends
    /// a bare list of URIs and clears the playlist for real.
    /// </remarks>
    private static async Task PlaylistContextChecksAsync()
    {
        Console.WriteLine("-- a playlist key knows it is the one playing --");
        SpotifyClient.ApplyApiLimit(null);
        _playerFailure = 0; _paused = false; _playing = true;
        _localActive = true; _phoneActive = false;
        _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";

        // The session is still on the track that was playing before.
        var fake = new FakeLocalMedia
        {
            Reading = new(true, "The previous song", "Someone else", "local:previous",
                TimeSpan.FromSeconds(4).Ticks, TimeSpan.FromSeconds(180).Ticks, false, "off"),
        };
        SpotifyClient.LocalMedia = fake;
        SpotifyClient.NotifyPlaybackChanged();
        Check("starting playback drops the cached session reading", fake.Invalidated > 0);

        var snapshot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("the playlist is known before the session catches up",
            snapshot?.Context == TrackPlaylist, "context " + (snapshot?.Context ?? "<null>"));

        var playKey = new VirtualDeckButton
        {
            Id = "play-key", Action = "spotify", Value = "play",
            Actions = [new VirtualDeckAction
            {
                Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = TrackPlaylist },
            }],
        };
        Check("the key for that playlist is on",
            SpotifyClient.StateForButton(playKey, snapshot!, false).Active);

        var otherKey = new VirtualDeckButton
        {
            Id = "other-key", Action = "spotify", Value = "play",
            Actions = [new VirtualDeckAction
            {
                Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = OtherTrackPlaylist },
            }],
        };
        Check("the key for a different playlist stays off",
            !SpotifyClient.StateForButton(otherKey, snapshot!, false).Active);

        // Picking a row out of the track list is the other half of the
        // report: it changes the track inside the same playlist, and the key
        // for the playlist being listened to went off the moment someone
        // chose a song from it.
        _trackCurrentId = "track2";
        fake.Reading = fake.Reading! with { Title = "A third song", ArtworkKey = "local:row" };
        SpotifyClient.NotifyPlaybackChanged();
        var picked = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("picking a song out of the list leaves its playlist key on",
            SpotifyClient.StateForButton(playKey, picked!, false).Active);

        // Once the session agrees, nothing changes -- the answer was already
        // coming from the player.
        fake.Reading = fake.Reading! with
        {
            Title = "Around the World", Artist = "Daft Punk", ArtworkKey = "local:caughtup",
        };
        _trackCurrentId = "track1";
        SpotifyClient.NotifyPlaybackChanged();
        var settled = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("the playlist is still known once the session agrees",
            settled?.Context == TrackPlaylist && settled.TrackId == "track1");

        // Spotify answers with a null item, not a missing one, when the
        // active device has nothing loaded. Reading a name out of that threw
        // InvalidOperationException up through the whole read, so the deck
        // stopped refreshing and sat on the previous playlist's songs.
        _playerItemNull = true;
        SpotifyClient.NotifyPlaybackChanged();
        Exception? thrown = null;
        SpotifyClient.SpotifySnapshot? empty = null;
        try { empty = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true); }
        catch (Exception error) { thrown = error; }
        Check("a player with nothing loaded does not take the read down with it",
            thrown == null, thrown?.Message ?? "");
        Check("a player with nothing loaded still reports the local track",
            empty?.Title == "Around the World", empty?.Title ?? "<null>");
        _playerItemNull = false;

        SpotifyClient.LocalMedia = new FakeLocalMedia();
        SpotifyClient.NotifyPlaybackChanged();
    }

    private static async Task LocalMediaChecksAsync()
    {
        Console.WriteLine("-- local Windows media controls during Web API cooldown --");
        await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        SpotifyClient.ApplyApiLimit(null);
        var fake = new FakeLocalMedia
        {
            Reading = new(true, "Local song", "Local artist", "local:fixture", TimeSpan.FromSeconds(10).Ticks,
                TimeSpan.FromSeconds(200).Ticks, false, "off"),
        };
        SpotifyClient.LocalMedia = fake;
        Seen.Clear();
        using var quota = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        quota.RequestMessage = new(HttpMethod.Get, Prefix + "v1/me/player");
        SpotifyClient.RecordRateLimit(quota, "{\"error\":{\"status\":429,\"message\":\"Too many requests\",\"reason\":\"QUOTA_EXCEEDED\"}}");
        Check("quota exhaustion is identified by the server reason", SpotifyClient.ApiLimit is
            { Kind: "quotaExceeded", Reason: "QUOTA_EXCEEDED", RetryAfterSeconds: null, Endpoint: "/v1/me/player" });
        Check("missing quota reset time is not presented as a 30-second server deadline",
            SpotifyClient.ApiLimit!.Description.Contains("did not provide a reset time") && SpotifyClient.RateLimitRemaining > TimeSpan.FromMinutes(14));
        var shot = await SpotifyClient.ReadSnapshotAsync(default);
        Check("local song, artist, artwork and timeline remain available during quota exhaustion",
            shot is { Title: "Local song", Artist: "Local artist", Art.Length: > 0 } && Math.Abs(shot.Progress - .05) < .001 && Seen.Count == 0);
        var pause = await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
        var resume = await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
        Check("local play/pause confirms each press without a cloud read or a stale-state reversal",
            pause is { Active: false, Icon: "play" } && resume is { Active: true, Icon: "pause" }
                && fake.Commands.Take(2).SequenceEqual([(2, 0L), (1, 0L)]) && Seen.Count == 0);
        await SpotifyClient.ExecuteAsync(Action("next", null), default);
        await SpotifyClient.ExecuteAsync(Action("previous", null), default);
        Check("local next and previous/restart use only the Spotify session", fake.Commands[^2].Operation == 3
            && fake.Commands[^1] == (5, 0L) && Seen.Count == 0);
        fake.Reading = fake.Reading! with { PositionTicks = TimeSpan.FromSeconds(1).Ticks };
        await SpotifyClient.ExecuteAsync(Action("previous", null), default);
        Check("local previous skips when near the start", fake.Commands[^1].Operation == 4);
        var seek = Action("seek", null); seek.Settings["level"] = "75";
        var sought = await SpotifyClient.ExecuteAsync(seek, default);
        var stale = await SpotifyClient.ReadSnapshotAsync(default, false);
        Check("local seek uses the requested fraction and is not reset by a lagging timeline", fake.Commands[^1] == (5, TimeSpan.FromSeconds(150).Ticks)
            && sought?.Progress == .75 && stale?.Progress == .75 && Seen.Count == 0);
        Check("native command acceptance does not claim playback confirmation", pause is { StateKnown: false, Quality: "pending" }
            && sought is { StateKnown: false, Quality: "pending" } && stale is { Quality: "pending" });
        seek.Settings["level"] = "100";
        await SpotifyClient.ExecuteAsync(seek, default);
        Check("local seek leaves the last second alone", fake.Commands[^1].Argument == TimeSpan.FromSeconds(199).Ticks);
        var context = await SpotifyClient.ExecuteAsync(Action("repeat", null), default);
        var track = await SpotifyClient.ExecuteAsync(Action("repeat", null), default);
        var off = await SpotifyClient.ExecuteAsync(Action("repeat", null), default);
        Check("repeat cycles context/track/off with no intermediate OFF", context is { Active: true }
            && track is { Active: true, Icon: "repeatone" } && off is { Active: false }
            && fake.Commands.TakeLast(3).Select(command => command.Argument).SequenceEqual([1L, 2L, 0L]));
        await SpotifyClient.ExecuteAsync(Action("shuffle", null), default);
        Check("local shuffle uses the confirmed state", fake.Commands[^1] == (6, 1L));
        int count = fake.Commands.Count;
        fake.Accepted = false;
        bool refused = false;
        try { await SpotifyClient.ExecuteAsync(Action("next", null), default); }
        catch (InvalidOperationException error) { refused = error.Message.Contains("did not accept"); }
        Check("a refused local command is not silently repeated through the Web API", refused && fake.Commands.Count == count + 1 && Seen.Count == 0);
        fake.Accepted = true;
        var key = ListKey(); key.Id = "quota-list";
        var list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("cloud-only lists report quota exhaustion rather than temporary rate limiting", list.TrackList?.Message == "quotaExceeded"
            && list.TrackList.Error.Contains("QUOTA_EXCEEDED"));
        fake.Reading = fake.Reading! with { Title = "Different song", ArtworkKey = "local:different", PositionTicks = 0, Shuffle = null, RepeatMode = null };
        var changed = await SpotifyClient.ReadSnapshotAsync(default, false);
        var shuffleKey = new ScreenBridge.Protocol.VirtualDeckButton { Action = "spotify", Value = "shuffle", Actions = [Action("shuffle", null)] };
        Check("a new track clears seek confirmations and unknown local modes are not reported OFF", changed?.Progress == 0
            && changed.Art.Length == 0 && !SpotifyClient.StateForButton(shuffleKey, changed!, false).StateKnown);
        _ = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("optional cloud metadata cannot block local playback during quota exhaustion", Seen.Count == 0);
        var settings = SpotifyStore.Load();
        DateTimeOffset expiresAt = settings.ExpiresAt;
        settings.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        SpotifyStore.Save(settings);
        _ = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("an expired token is not refreshed repeatedly during the shared cooldown", Seen.Count == 0);
        settings.ExpiresAt = expiresAt;
        SpotifyStore.Save(settings);
        SpotifyClient.ApplyApiLimit(null);
        SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(5);
        SpotifyClient.NotifyPlaybackChanged();
        _playerFailure = 0; _paused = false; _playing = true; _localActive = true; _phoneActive = false;
        _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
        fake.Reading = fake.Reading! with { Title = "Around the World", Artist = "Daft Punk", ArtworkKey = "local:metadata", Shuffle = false, RepeatMode = "off" };
        var metadata = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        _ = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
        Check("playlist, library ID and volume enrich local playback through one cached metadata read",
            metadata is { TrackId: "track1", Volume: 40, Context: TrackPlaylist }
                && metadata.Progress == 0 && Seen.Count(path => path == "GET /v1/me/player") == 1);
        SpotifyClient.LocalMedia = new FakeLocalMedia();
        SpotifyClient.ApplyApiLimit(null);
        using var unknown = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        SpotifyClient.RecordRateLimit(unknown, "not JSON");
        Check("an unclassified 429 explicitly says its reset time is unknown", SpotifyClient.ApiLimit is { Kind: "unknown429", RetryAfterSeconds: null }
            && SpotifyClient.ApiLimit.Description.Contains("unknown"));
        SpotifyClient.ApplyApiLimit(null);
    }
}
