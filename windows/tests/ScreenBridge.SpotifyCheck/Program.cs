using System.Net;
using System.Text;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

/// <summary>
/// Drives every Spotify component against a stand-in for the Web API, so the
/// method, path and query each key sends can be checked without an account,
/// including what happens when Spotify is closed and there is no active
/// device. No framework: it either prints PASS for everything or exits 1.
/// </summary>
internal static partial class Program
{
    private const string Prefix = "http://127.0.0.1:28199/";

    private static readonly List<string> Seen = [];
    private static readonly List<string> CoverRequests = [];
    private static readonly List<string> TokenRequests = [];
    private const string UserClientId = "0123456789abcdef0123456789abcdef";
    private static bool _playing = true;
    private static int _progress = 10000;
    private static string _body = string.Empty;
    private static bool _paused;
    private static string _repeatMode = "context";
    private static int _repeatLagReads;
    private static bool _saved;
    private static string _refusal = string.Empty;
    private static int _refusalStatus = 403;
    private static bool _anyDevice = true;
    private static int _failures;
    private static int _checks;
    private static readonly List<string> FailedChecks = [];
    private static readonly Dictionary<string, object> IntegrationMeasurements = new();
    private static int _blockedChecks;
    private static readonly FakeDesktopApp Desktop = new();
    private static bool _localActive = true;
    private static bool _phoneActive;
    private static bool _applyPlaybackWrites = true;
    private static int _deviceDelay;
    private static string _transferBody = string.Empty;

    private static async Task<int> Main(string[] args)
    {
        string? reportPath = args.Length == 2 && args[0] == "--report" ? args[1] : null;
        bool tracksRegressionOnly = args.Length == 1 && args[0] == "--tracks-regression";
        bool startupRegressionOnly = args.Length == 1 && args[0] == "--startup-regression";
        if (args.Length == 1 && args[0] == "--live-volume")
        {
            await LiveVolumeProbe.RunAsync();
            return 0;
        }
        if (args.Length > 0 && reportPath == null && !tracksRegressionOnly && !startupRegressionOnly) return await RunBrokerClientAsync(args);
        SpotifyClient.LocalMedia = new FakeLocalMedia();
        SpotifyClient.LimitStatePath = null;
        SpotifyUsage.DirectoryPath = null;
        SpotifyDiskCache.DirectoryPath = null;
        using var http = new HttpClient(new FakeSpotifyHandler());
        HttpClient previousHttp = SpotifyClient.Http;
        SpotifyClient.Http = http;
        // A playlist Spotify will not list over the API is read off its
        // public page, which is a real request to open.spotify.com and does
        // not go through this fake handler. The page's own parsing is
        // checked offline, and the page itself live.
        SpotifyClient.UseEmbedPlaylist = false;
        // Same reason: the client-protocol read starts a process and talks to
        // Spotify's access point, neither of which the fake handler sees.
        SpotifyClient.UseClientProtocol = false;
        SpotifyClient.ProtocolCredential = "ScreenBridge/VirtualDeck/SpotifyCheck/protocol/"
            + Guid.NewGuid().ToString("N");
        SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;

        SpotifyClient.ApiBase = Prefix + "v1/";
        SpotifyClient.TokenEndpoint = Prefix + "token";
        SpotifyClient.DesktopApp = Desktop;
        SpotifyClient.StartupTimeout = TimeSpan.FromSeconds(1);
        SpotifyClient.DeviceDiscoveryReadMaxAge = TimeSpan.Zero;

        // Its own entry: the real one is never read, written or removed.
        SpotifyStore.TargetName = "ScreenBridge/VirtualDeck/SpotifyCheck/" + Guid.NewGuid().ToString("N");
        SpotifyStore.Save(new SpotifySettings
        {
            AccessToken = "test-access",
            RefreshToken = "test-refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            ClientId = UserClientId,
            Scope = "user-read-playback-state user-modify-playback-state "
                + "user-read-currently-playing user-library-modify "
                + "user-library-read playlist-read-private "
                + "playlist-read-collaborative user-read-private",
        });

        try
        {
            if (startupRegressionOnly)
            {
                await PlayerStartupChecksAsync();
            }
            else if (tracksRegressionOnly)
            {
                await TrackListRegressionChecksAsync();
                await QueueHistoryChecksAsync();
            }
            else
            {
                StateContractChecks();
                ConnectProbeContractChecks();
                await CapabilityPersistenceChecksAsync();
                await UserClientIdChecksAsync();
                await ObserverColdStartChecksAsync();
                await PlayingAsync();
                await SnapshotAsync();
                await PlaylistAsync();
                await ClosedAsync();
                await NoDeviceAsync();
                await LocalPlaybackAsync();
                ButtonStateChecks();
                await RefusalAsync();
                await DisplayAsync();
                await TrackListChecksAsync();
                await ObserverChecksAsync();
                await RepeatConfirmationChecksAsync();
                await ReadCacheChecksAsync();
                await RateLimitRecoveryChecksAsync();
                await LocalMediaChecksAsync();
                Console.WriteLine("-- a Mi device on the network --");
                await XiaomiLanChecks.RunAsync((what, ok) => Check(what, ok));
                await XiaomiLanChecks.RunRebootAsync((what, ok) => Check(what, ok));
                await MetadataBudgetChecksAsync();
                await PlaylistContextChecksAsync();
                await TrackFollowChecksAsync();
                await NonblockingObserverChecksAsync();
                await UsageBudgetChecksAsync();
                await RealtimeBudgetChecksAsync();
                await TrackSelectionChecksAsync();
                await IntegrationCacheChecksAsync();
                await ApiEfficiencyChecksAsync();
                await PlayerStartupChecksAsync();
                await VolumeChecksAsync();
                await VolumeReadPlaybackLatencyChecksAsync();
                await ExternalPlaylistHandoffChecksAsync();
                await SelectionEventBudgetChecksAsync();
                await TrackListRegressionChecksAsync();
                await QueueHistoryChecksAsync();
                await BrokerChecksAsync();
            }
        }
        finally
        {
            SpotifyBroker.Stop();
            SpotifyStore.Clear();
            SpotifyClient.Http = previousHttp;
            SpotifyClient.BackgroundReadMaxAge = SpotifyClient.PollInterval;
        }


        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? $"All {_checks} checks passed."
            : $"{_failures} of {_checks} checks FAILED.");
        if (_blockedChecks > 0) Console.WriteLine($"{_blockedChecks} integration checks BLOCKED by the execution environment, not passed.");
        if (reportPath != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            File.WriteAllText(reportPath, System.Text.Json.JsonSerializer.Serialize(new
            {
                Schema = 1, Scope = "offline-contracts-and-fake-spotify", RealAccount = false,
                Checks = _checks, Failures = _failures, Blocked = _blockedChecks,
                FailedChecks,
                Status = _failures > 0 ? "Fail" : _blockedChecks > 0 ? "Blocked" : "Pass",
                Measurements = IntegrationMeasurements,
                CompletedAt = DateTimeOffset.UtcNow,
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        return _failures > 0 ? 1 : _blockedChecks > 0 ? 2 : 0;
    }

    // ---- the scenarios --------------------------------------------------

    /// <summary>Spotify open and playing: every key hits its endpoint.</summary>
    private static async Task PlayingAsync()
    {
        Console.WriteLine("-- Spotify open, a track playing --");
        _playing = true;
        _anyDevice = true;
        await ExpectAsync("playPause", "PUT /v1/me/player/pause");
        await ExpectAsync("next", "POST /v1/me/player/next");
        await ExpectAsync("shuffle", "PUT /v1/me/player/shuffle?state=true");
        await ExpectAsync("repeat", "PUT /v1/me/player/repeat?state=track");
        await ExpectAsync("volumeUp", "PUT /v1/me/player/volume?volume_percent=50");
        await ExpectAsync("volumeDown", "PUT /v1/me/player/volume?volume_percent=40");
        await ExpectAsync("seekForward", "PUT /v1/me/player/seek?position_ms=25000");
        await ExpectAsync("seekBack", "PUT /v1/me/player/seek?position_ms=0");
        await ExpectAsync("like", "PUT /v1/me/library?uris=spotify%3Atrack%3Atrack1");
        await ExpectAsync("like", "DELETE /v1/me/library?uris=spotify%3Atrack%3Atrack1");
        await ExpectAsync("play", "PUT /v1/me/player/play",
            uri: "https://open.spotify.com/playlist/1AbCdEfGhIjKlMnOpQrStU");
        await ExpectAsync("nowPlaying", "PUT /v1/me/player/pause");

        _progress = 90000;
        await ExpectAsync("previous", "PUT /v1/me/player/seek?position_ms=0");
        _progress = 1000;
        await ExpectAsync("previous", "POST /v1/me/player/previous");
        _progress = 10000;

        // Pressing a control key must not rename it to the song.
        VirtualDeckState? state = await RunAsync("next");
        Check("next leaves the key's own title alone",
            state != null && state.Title.Length == 0);
        state = await RunAsync("nowPlaying");
        Check("now playing shows artist and track",
            state != null && state.Title == "Around the World"
                && state.Subtitle == "Daft Punk");
    }

    /// <summary>What the display key is given to draw.</summary>
    private static async Task SnapshotAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- what the now playing key receives --");
        _playing = true;
        _anyDevice = true;
        SpotifyClient.SpotifySnapshot? shot =
            await SpotifyClient.ReadSnapshotAsync(default);
        Check("a snapshot comes back", shot != null);
        if (shot == null)
        {
            return;
        }
        Check("track name", shot.Title == "Around the World");
        Check("artist on its own line", shot.Artist == "Daft Punk");
        Check("album art arrives as plain base64 the decoders accept",
            shot.Art.Length > 0
                && !shot.Art.StartsWith("data:", StringComparison.Ordinal),
            shot.Art.Length == 0 ? "(empty)" : shot.Art[..24]);
        Check("art came from the 300px cover, not the 64px one",
            CoverRequests.Contains("/cover300.jpg") && !CoverRequests.Contains("/cover64.jpg"),
            string.Join(" | ", CoverRequests));
        Check("progress is a third of the way in",
            Math.Abs(shot.Progress - 0.5) < 0.01,
            shot.Progress.ToString("0.000"));
        Check("shuffle is read from the player", !shot.Shuffle);
        Check("repeat is read from the player", shot.Repeat);
        Check("the track id is carried for the like key",
            shot.TrackId == "track1");
        Check("saved state is read for the heart",
            !await SpotifyClient.IsSavedAsync("track1", default));

        // The cover is fetched once and kept: this key is read every few
        // seconds and the art only changes with the track.
        Seen.Clear();
        _ = await SpotifyClient.ReadSnapshotAsync(default);
        Check("the cover is not downloaded again",
            !Seen.Any(line => line.Contains("cover300", StringComparison.Ordinal)),
            string.Join(" | ", Seen));
    }

    /// <summary>The playlist key, given what people actually paste.</summary>
    private static async Task PlaylistAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- the playlist key --");
        _playing = true;
        _anyDevice = true;
        _trackPlaybackContext = TrackPlaylist;
        _paused = false;
        SpotifyClient.NotifyPlaybackChanged();
        // The stand-in reports this one as the playing context.
        const string id = "37i9dQZF1DX0XUsuxWHRQd";
        const string other = "1AbCdEfGhIjKlMnOpQrStU";

        await BodyAsync(
            "https://open.spotify.com/playlist/" + other + "?si=9a2b",
            "context_uri", "spotify:playlist:" + other, "share link");
        await BodyAsync(
            "https://open.spotify.com/intl-ja/album/" + other,
            "context_uri", "spotify:album:" + other,
            "localised album link");
        await BodyAsync(
            "spotify:playlist:" + other,
            "context_uri", "spotify:playlist:" + other, "spotify uri");
        await BodyAsync(
            "https://open.spotify.com/track/" + other,
            "uris", "spotify:track:" + other,
            "a track plays as one item");
        await BodyAsync(
            "https://open.spotify.com/episode/" + other,
            "uris", "spotify:episode:" + other,
            "an episode plays as one item");
        await BodyAsync(
            "  https://open.spotify.com/artist/" + other + "  ",
            "context_uri", "spotify:artist:" + other,
            "spaces are trimmed");

        // Pressing the key for what is already on should not restart it.
        _trackPlaybackContext = "spotify:playlist:" + id;
        _trackCurrentId = "track1";
        _trackCurrentKind = "track";
        _paused = false;
        SpotifyClient.NotifyPlaybackChanged();
        Seen.Clear();
        _ = await SpotifyClient.ExecuteAsync(
            Action("play", "spotify:playlist:" + id),
            default);
        Check("pressing the playlist that is playing pauses it",
            Seen.Contains("PUT /v1/me/player/pause?device_id=device-1"),
            string.Join(" | ", Seen));
        _paused = true;
        Seen.Clear();
        _ = await SpotifyClient.ExecuteAsync(
            Action("play", "spotify:playlist:" + id),
            default);
        Check("pressing it again resumes where it stopped",
            Seen.Contains("PUT /v1/me/player/play?device_id=device-1"),
            string.Join(" | ", Seen));

        // Spotify reports the state from before the press for a second or
        // two, so the key must answer from what was commanded.
        _paused = false;
        VirtualDeckState? after = await SpotifyClient.ExecuteAsync(
            Action("play", "spotify:playlist:" + id),
            default);
        Check("pausing the current playlist retains its context indicator",
            after is { Active: true }, after?.Active.ToString() ?? "null");
        _paused = true;
        after = await SpotifyClient.ExecuteAsync(
            Action("play", "spotify:playlist:" + id),
            default);
        Check("and playing the moment it is pressed to resume",
            after is { Active: true }, after?.Active.ToString() ?? "null");
        _paused = false;

        Check("the playing context is read, to light the right key",
            (await SpotifyClient.ReadSnapshotAsync(default))?.Context
                == "spotify:playlist:" + id);
        Check("a link points at the uri the key would light for",
            SpotifyClient.PlayableUri(
                "https://open.spotify.com/playlist/" + id + "?si=1")
                == "spotify:playlist:" + id);
        Check("a link Spotify cannot play lights nothing",
            SpotifyClient.PlayableUri("https://example.com/x/y") == null);

        await RefusesAsync("", "playlist, album or track link", "nothing typed");
        await RefusesAsync(
            "https://www.youtube.com/watch?v=abc",
            "not a Spotify link",
            "some other site");
        await RefusesAsync(
            "just some words",
            "not a Spotify link",
            "not a link at all");
    }

    private static async Task BodyAsync(
        string uri,
        string field,
        string expected,
        string what)
    {
        Seen.Clear();
        _body = string.Empty;
        try
        {
            _ = await SpotifyClient.ExecuteAsync(Action("play", uri), default);
        }
        catch (Exception error)
        {
            Check(what, false, error.Message);
            return;
        }
        Check(
            $"{what}: {field} = {expected}",
            _body.Contains(field, StringComparison.Ordinal)
                && _body.Contains(expected, StringComparison.Ordinal),
            _body.Length == 0 ? "(no body sent)" : _body);
    }

    private static async Task RefusesAsync(
        string uri,
        string expected,
        string what)
    {
        try
        {
            _ = await SpotifyClient.ExecuteAsync(Action("play", uri), default);
            Check($"{what} is refused", false, "it was sent to Spotify");
        }
        catch (Exception error)
        {
            Check(
                $"{what} is refused: \"{expected}\"",
                error.Message.Contains(
                    expected,
                    StringComparison.OrdinalIgnoreCase),
                error.Message);
        }
    }

    /// <summary>Spotify closed: 404, then the same command with a device.</summary>
    private static async Task ClosedAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- Spotify closed, no active device --");
        _playing = false;
        _anyDevice = true;
        Desktop.Running = false;
        int starts = Desktop.Starts;
        await ExpectAsync("playPause",
            "PUT /v1/me/player/play?device_id=device-1",
            also: "GET /v1/me/player/devices");
        await ExpectAsync("next",
            "POST /v1/me/player/next?device_id=device-1");
        await ExpectAsync("previous",
            "POST /v1/me/player/previous?device_id=device-1");
        await ExpectAsync("shuffle",
            "PUT /v1/me/player/shuffle?state=true&device_id=device-1");
        await ExpectAsync("repeat",
            "PUT /v1/me/player/repeat?state=context&device_id=device-1");
        await ThrowsAsync("volumeUp", "has not reported a controllable volume");
        await ExpectAsync("play",
            "PUT /v1/me/player/play?device_id=device-1",
            uri: "spotify:playlist:37i9dQZF1DX0XUsuxWHRQd");

        // These two need a track, and used to fail silently.
        _playing = false;
        SpotifyClient.NotifyPlaybackChanged();
        await ThrowsAsync("seekForward", "nothing to seek");
        await ThrowsAsync("seekBack", "nothing to seek");
        await ThrowsAsync("like", "no track to save");
        Check("a closed desktop app is opened once", Desktop.Starts == starts + 1);
    }

    /// <summary>Not a single device on the account: say so plainly.</summary>
    private static async Task NoDeviceAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- Spotify closed, no devices at all --");
        _playing = false;
        _anyDevice = false;
        SpotifyClient.StartupTimeout = TimeSpan.Zero;
        await ThrowsAsync("playPause", "same Spotify account on this PC");
        await ThrowsAsync("next", "same Spotify account on this PC");
        await ThrowsAsync("volumeUp", "same Spotify account on this PC");
        Check("no device does not send playback to another player", !Seen.Any(line => line.Contains("device_id=")));
        SpotifyClient.StartupTimeout = TimeSpan.FromSeconds(1);
    }

    private static async Task LocalPlaybackAsync()
    {
        _paused = false;
        Console.WriteLine();
        Console.WriteLine("-- desktop targeting and startup --");
        _anyDevice = true;
        _playing = true;
        _phoneActive = true;
        _localActive = false;
        _ = await RunAsync("playPause");
        Check("a phone is not selected as the playback target", Seen.All(line => !line.Contains("device_id=phone-1")));
        Check("the desktop is selected explicitly", Seen.Contains("PUT /v1/me/player/pause?device_id=device-1"));
        Check("transfer is silent and targets this PC only", _transferBody.Contains("device-1")
            && _transferBody.Contains("\"play\":false") && !_transferBody.Contains("phone-1"));
        _phoneActive = true;
        _localActive = false;
        SpotifyClient.SpotifySnapshot? remote = await SpotifyClient.ReadSnapshotAsync(default);
        Check("phone playback is not shown as desktop playback", remote is { Playing: false, Progress: -1 });
        _phoneActive = false;
        _localActive = true;
        Desktop.Running = false;
        int starts = Desktop.Starts;
        _deviceDelay = 2;
        _ = await RunAsync("next");
        Check("startup waits for this PC to appear", Desktop.Starts == starts + 1 && _deviceDelay == 0);
        var volume = Action("volume", null);
        volume.Settings["level"] = "73";
        Seen.Clear();
        VirtualDeckState? level = await SpotifyClient.ExecuteAsync(volume, default);
        Check("the volume fader sends an absolute value", Seen.Contains("PUT /v1/me/player/volume?volume_percent=73&device_id=device-1"));
        Check("the volume fader returns its normalised level", level?.Level == .73);
    }

    private static void ButtonStateChecks()
    {
        Console.WriteLine();
        Console.WriteLine("-- shared desktop / Android button states --");
        var snapshot = new SpotifyClient.SpotifySnapshot(true, "Track", "Artist", "cover", .5,
            true, true, "track1", "spotify:playlist:list", "track", 73);
        VirtualDeckButton Key(string operation) => new() { Action = "spotify", Value = operation };
        Check("playing exposes the pause icon", SpotifyClient.StateForButton(Key("playPause"), snapshot, false).Icon == "pause");
        Check("paused exposes the play icon", SpotifyClient.StateForButton(Key("playPause"), snapshot with { Playing = false }, false).Icon == "play");
        Check("single-track repeat has its own icon", SpotifyClient.StateForButton(Key("repeat"), snapshot, false) is { Active: true, Icon: "repeatone" });
        Check("repeat off is not lit", !SpotifyClient.StateForButton(Key("repeat"), snapshot with { Repeat = false, RepeatMode = "off" }, false).Active);
        Check("shuffle reflects shuffle rather than playback", !SpotifyClient.StateForButton(Key("shuffle"), snapshot with { Shuffle = false }, false).Active);
        Check("saved / unsaved states differ", SpotifyClient.StateForButton(Key("like"), snapshot, true).Active
            && !SpotifyClient.StateForButton(Key("like"), snapshot, false).Active);
        Check("momentary actions are not lit as playing", !SpotifyClient.StateForButton(Key("next"), snapshot, false).Active);
        Check("now-playing carries art, title and progress", SpotifyClient.StateForButton(Key("nowPlaying"), snapshot, false)
            is { Title: "Track", Subtitle: "Artist", IconData: "cover", Progress: .5 });
        Check("idle playback remains clickable to open Spotify", SpotifyClient.StateForButton(Key("playPause"),
            snapshot with { Playing = false, TrackId = "" }, false).Enabled);
        Check("a fader receives its playback volume", SpotifyClient.StateForButton(Key("volume"), snapshot, false).Level == .73);
        Check("a muted fader remains at zero", SpotifyClient.StateForButton(Key("volume"), snapshot with { Volume = 0 }, false).Level == 0);
        Check("a full-volume fader remains at one", SpotifyClient.StateForButton(Key("volume"), snapshot with { Volume = 100 }, false).Level == 1);
        Check("Spotify toggles have the shared on/off treatment", VirtualDeckButtonSemantics.HasToggleState(Key("like"))
            && VirtualDeckButtonSemantics.HasToggleState(Key("playPause")) && !VirtualDeckButtonSemantics.HasToggleState(Key("next")));
        var playlist = new VirtualDeckButton { Actions = [Action("play", "spotify:playlist:list")] };
        Check("playlist indicators remain active while their context is paused",
            SpotifyClient.StateForButton(playlist, snapshot with { Playing = false }, false) is { Active: true, StateKnown: true });
        Check("playlist indicators clear when the context changes",
            !SpotifyClient.StateForButton(playlist, snapshot with { Context = "spotify:playlist:other" }, false).Active);
        Check("unknown context is not presented as a confirmed playlist",
            !SpotifyClient.StateForButton(playlist, snapshot with { ContextKnown = false }, false).StateKnown);
        Check("playlist keys have active-only lighting",
            VirtualDeckButtonSemantics.LightsWhenActive(playlist) && !VirtualDeckButtonSemantics.LightsWhenActive(Key("playPause")));
    }

    /// <summary>What Spotify says when it says no.</summary>
    private static async Task RefusalAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- refusals carry Spotify's own reason --");
        _playing = true;
        _anyDevice = true;

        _refusal = "{\"error\":{\"status\":403,"
            + "\"message\":\"Player command failed: Premium required\","
            + "\"reason\":\"PREMIUM_REQUIRED\"}}";
        await ThrowsAsync("next", "Premium");

        _refusal = "{\"error\":{\"status\":403,"
            + "\"message\":\"Insufficient client scope\"}}";
        await ThrowsAsync("next", "Connect Spotify again");

        _refusal = "{\"error\":{\"status\":429,\"message\":\"slow down\"}}";
        _refusalStatus = 429;
        await ThrowsAsync("next", "rate limiting");

        _refusal = string.Empty;
        _refusalStatus = 403;
    }

    /// <summary>The display key when nothing is playing.</summary>
    private static async Task DisplayAsync()
    {
        Console.WriteLine();
        Console.WriteLine("-- the now playing key --");
        _playing = false;
        _anyDevice = true;
        VirtualDeckState? idle = await SpotifyClient.ReadStateAsync(default);
        Check("idle reports a state instead of nothing", idle != null);
        Check("stopping keeps the last track on the key",
            idle != null && idle.Title == "Around the World"
                && idle.Subtitle == "Daft Punk"
                && idle.IconData.Length > 0);
        Check("idle is not marked playing", idle is { Active: false });
        _playing = true;
        _paused = false;
        VirtualDeckState? live = await SpotifyClient.ReadStateAsync(default);
        Check("playing reports the track",
            live != null && live.Title == "Around the World"
                && live.Subtitle == "Daft Punk");
        Check("playing is marked active", live is { Active: true });
    }

    // ---- helpers --------------------------------------------------------

    private static VirtualDeckAction Action(string operation, string? uri)
    {
        var action = new VirtualDeckAction
        {
            Type = "spotify",
            Value = operation,
        };
        if (uri != null)
        {
            action.Settings["uri"] = uri;
        }
        return action;
    }

    private static async Task<VirtualDeckState?> RunAsync(
        string operation,
        string? uri = null)
    {
        Seen.Clear();
        return await SpotifyClient.ExecuteAsync(Action(operation, uri), default);
    }

    private static async Task ExpectAsync(
        string operation,
        string? request,
        string? also = null,
        string? uri = null)
    {
        if (request != null && request.Contains("/me/player/", StringComparison.Ordinal)
            && !request.Contains("device_id=", StringComparison.Ordinal))
            request += (request.Contains('?') ? "&" : "?") + "device_id=device-1";
        try
        {
            _ = await RunAsync(operation, uri);
        }
        catch (Exception error)
        {
            Check($"{operation} runs", false, error.Message);
            return;
        }
        if (request == null)
        {
            Check($"{operation} changes nothing",
                !Seen.Any(line => !line.StartsWith("GET", StringComparison.Ordinal)));
            return;
        }
        Check($"{operation} -> {request}", Seen.Contains(request),
            string.Join(" | ", Seen));
        if (also != null)
        {
            Check($"{operation} asked for devices first", Seen.Contains(also),
                string.Join(" | ", Seen));
        }
    }

    private static async Task ThrowsAsync(string operation, string expected)
    {
        try
        {
            _ = await RunAsync(operation);
            Check($"{operation} refuses with a reason", false, "it succeeded");
        }
        catch (Exception error)
        {
            Check($"{operation} refuses: \"{expected}\"",
                error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase),
                error.Message);
        }
    }

    private static void Check(string what, bool ok, string detail = "")
    {
        _checks++;
        if (!ok)
        {
            _failures++;
            FailedChecks.Add(what + (detail.Length == 0 ? "" : ": " + detail));
        }
        Console.WriteLine("  {0}  {1}{2}",
            ok ? "PASS" : "FAIL",
            what,
            ok || detail.Length == 0 ? string.Empty : "   <- " + detail);
    }

    // ---- the stand-in Web API -------------------------------------------

    private sealed class FakeSpotifyHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string method = request.Method.Method;
            string path = request.RequestUri?.PathAndQuery ?? string.Empty;
            if (path.Contains("/me/player/play", StringComparison.Ordinal) && request.Content == null) _body = string.Empty;
            if (request.Content != null)
            {
                string requestBody = await request.Content.ReadAsStringAsync(cancellationToken);
                if (path.Contains("/me/player/play", StringComparison.Ordinal)) _body = requestBody;
                if (path == "/v1/me/player" && method == "PUT") _transferBody = requestBody;
                if (path.StartsWith("/token", StringComparison.Ordinal)) TokenRequests.Add(requestBody);
            }
            if (!path.StartsWith("/token", StringComparison.Ordinal))
            {
                lock (Seen) Seen.Add(method + " " + path);
            }
            (int, string)? captured = _captureDelayedPlayerResponse && method == "GET" && path == "/v1/me/player"
                ? Answer(method, path) : null;
            if (_readDelay > TimeSpan.Zero && method == "GET" && path == "/v1/me/player")
                await Task.Delay(_readDelay, cancellationToken);
            (int status, string body) = captured ?? Answer(method, path);
            var response = new HttpResponseMessage((HttpStatusCode)status)
                { Content = new StringContent(body, Encoding.UTF8, "application/json"), RequestMessage = request };
            if (status == 429) response.Headers.RetryAfter = new(_retryAfter);
            return response;
        }
    }

    private static (int, string) Answer(string method, string path)
    {
        if (method == "GET" && path == "/v1/playlists/deniedbudgetcover")
            return (403, "{\"error\":{\"message\":\"Forbidden\"}}");
        if (method == "GET" && path == "/v1/me/player" && _playerFailure != 0)
            return (_playerFailure, "{\"error\":{\"message\":\"temporary read failure\"}}");
        if (method == "GET" && path == "/image/test") return (200, "cover");
        if (method == "GET" && path == "/retry-cover.jpg")
            return _coverFailure ? (503, "unavailable") : (200, "retried-cover");
        if (method == "GET" && path.StartsWith("/v1/playlists/retrycover", StringComparison.Ordinal))
            return (200, "{\"images\":[{\"url\":\"" + Prefix + "retry-cover.jpg\"}]}");
        if (method == "GET" && TrackListAnswer(path) is { } tracks) return tracks;
        if (_refusal.Length > 0
            && !path.StartsWith("/token", StringComparison.Ordinal)
            && method != "GET")
        {
            return (_refusalStatus, _refusal);
        }
        if (!_anyDevice && method != "GET" && path.Contains("device_id=", StringComparison.Ordinal))
            return (404, "{\"error\":{\"message\":\"No active device found\"}}");
        if (path.StartsWith("/token", StringComparison.Ordinal))
        {
            return (200, "{\"access_token\":\"test-access\",\"expires_in\":3600,"
                + "\"refresh_token\":\"test-refresh\"}");
        }
        if (path.StartsWith("/v1/me/player/devices", StringComparison.Ordinal))
        {
            if (_deviceDelay > 0) { _deviceDelay--; return (200, "{\"devices\":[]}"); }
            return _anyDevice
                ? (200, "{\"devices\":[{\"id\":\"phone-1\",\"type\":\"smartphone\",\"name\":\"iPhone\",\"is_active\":"
                    + (_phoneActive ? "true" : "false") + "},{\"id\":\"device-1\",\"type\":\"computer\",\"is_active\":"
                    + (_localActive ? "true" : "false") + ",\"is_restricted\":false,\"name\":\"Desk\"}]}")
                : (200, "{\"devices\":[]}");
        }
        if (path == "/v1/me/player" && method == "PUT")
        {
            _localActive = true;
            _phoneActive = false;
            return (204, string.Empty);
        }
        if (path.StartsWith("/cover", StringComparison.Ordinal))
        {
            CoverRequests.Add(path);
            return (200, "not-really-a-jpeg");
        }
        if (path.StartsWith("/v1/me/library/contains", StringComparison.Ordinal))
        {
            return (200, _saved ? "[true]" : "[false]");
        }
        if (path.StartsWith("/v1/me/library?", StringComparison.Ordinal))
        {
            _saved = method == "PUT";
            return (200, string.Empty);
        }
        if (path == "/v1/me/player" && method == "GET")
        {
            if (_selectionNullReads > 0)
            {
                _selectionNullReads--;
                return (200, "{\"device\":{\"id\":\"device-1\",\"name\":\"Desk\",\"type\":\"computer\"},\"item\":null,\"context\":null,\"is_playing\":false}");
            }
            // 204 is what Spotify answers when it is closed or idle.
            return _playing
                ? (200, "{\"is_playing\":" + (_paused ? "false" : "true")
                    + ",\"progress_ms\":" + _progress + ","
                    + "\"shuffle_state\":false,\"repeat_state\":\"" + (_repeatLagReads-- > 0 ? "off" : _repeatMode) + "\","
                    + "\"device\":{\"id\":\"" + (_phoneActive ? "phone-1" : "device-1")
                    + "\",\"name\":\"" + (_phoneActive ? "iPhone" : "Desk")
                    + "\",\"type\":\"" + (_phoneActive ? "smartphone" : "computer")
                    + "\",\"supports_volume\":" + (_volumeSupported ? "true" : "false")
                    + ",\"volume_percent\":" + (_volumeFixture ? _volumeReading?.ToString() ?? "null" : "40") + "},"
                    + "\"context\":{\"uri\":" + System.Text.Json.JsonSerializer.Serialize(_trackPlaybackContext) + "},"
                    + (_playerItemNull ? "\"item\":null}"
                        : "\"item\":{\"id\":\"" + _trackCurrentId + "\",\"uri\":\"spotify:" + _trackCurrentKind + ":" + _trackCurrentId + "\",\"duration_ms\":20000,"
                        + "\"name\":" + System.Text.Json.JsonSerializer.Serialize(_trackTitle) + ","
                        + "\"album\":{\"images\":["
                        + "{\"url\":\"" + Prefix + "cover300.jpg\",\"width\":300},"
                        + "{\"url\":\"" + Prefix + "cover64.jpg\",\"width\":64}]},"
                        + "\"artists\":[{\"name\":\"Daft Punk\"}]}}"))
                : (204, string.Empty);
        }
        if (method == "PUT" && path.StartsWith("/v1/me/player/repeat?state=", StringComparison.Ordinal))
        {
            _repeatMode = path.Split("state=")[1].Split('&')[0];
            if (_lagAfterRepeatWrite) _repeatLagReads = 2;
            return (204, string.Empty);
        }
        if (path.Contains("device_id=", StringComparison.Ordinal))
        {
            if (_volumeFixture && _volumeApplyWrites && method == "PUT" && path.StartsWith("/v1/me/player/volume?", StringComparison.Ordinal))
                _volumeReading = int.Parse(path.Split("volume_percent=")[1].Split('&')[0]);
            ApplyTrackSelectionWrite(method, path);
            if (_applyPlaybackWrites && method == "PUT")
            {
                if (path.StartsWith("/v1/me/player/pause", StringComparison.Ordinal)) _paused = true;
                if (path.StartsWith("/v1/me/player/play", StringComparison.Ordinal)) _paused = false;
            }
            return (204, string.Empty);
        }
        // Everything else with no active device is a 404, exactly as Spotify
        // answers once its app is closed.
        return _playing ? (204, string.Empty) : (404, string.Empty);
    }

    private static TimeSpan _readDelay;
    private static bool _captureDelayedPlayerResponse;
    private static TimeSpan _retryAfter;
    private static int _playerFailure;
    private static bool _coverFailure;
    private static int _trackPageFailure;

    private sealed class FakeDesktopApp : ISpotifyDesktopApp
    {
        internal bool Running = true;
        internal int Starts;
        public string DeviceName => "Desk";
        public bool IsRunning => Running;
        public void Start() { Starts++; Running = true; }
    }
}
