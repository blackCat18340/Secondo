using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenBridge.Protocol;
using System.Globalization;

namespace ScreenBridge.Host.Input;

public sealed class SpotifySettings
{
    [JsonPropertyName("clientId")]
    public string ClientId { get; set; } = string.Empty;

    [JsonPropertyName("accessToken")]
    public string AccessToken { get; set; } = string.Empty;

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = string.Empty;

    [JsonPropertyName("refreshToken")]
    public string RefreshToken { get; set; } = string.Empty;

    [JsonPropertyName("expiresAt")]
    public DateTimeOffset ExpiresAt { get; set; }

    [JsonPropertyName("cacheNamespace")]
    public string CacheNamespace { get; set; } = string.Empty;
}

/// <summary>
/// Spotify Web API access owned by the per-user local broker. PKCE avoids
/// shipping a client secret; Spotify's quota and allowlist rules still apply.
/// </summary>
internal static partial class SpotifyClient
{
    /// <summary>
    /// Where the Web API lives. Only a test points this anywhere else, and
    /// it is how every key below gets exercised without a real account.
    /// </summary>
    internal static string ApiBase { get; set; } =
        "https://api.spotify.com/v1/";

    /// <summary>Where tokens are minted; same reason.</summary>
    internal static string TokenEndpoint { get; set; } =
        "https://accounts.spotify.com/api/token";

    private const string Redirect = "http://127.0.0.1:28187/spotify/";

    /// <summary>
    /// The address Spotify sends the browser back to, which has to be
    /// allowlisted in whichever Spotify application is being used. Shown to
    /// anyone registering their own, because it is the one thing they cannot
    /// guess and the one thing that silently breaks the consent if it is
    /// wrong. Loopback over plain http is what Spotify's own example uses.
    /// </summary>
    internal static string RedirectUri => Redirect;

    /// <summary>Where to register an application, for the same reason.</summary>
    internal const string DashboardUrl = "https://developer.spotify.com/dashboard/create";
    private const string Scopes =
        "user-read-playback-state user-modify-playback-state "
        + "user-read-currently-playing user-library-modify "
        + "user-library-read playlist-read-private "
        // Reading the account tells free from Premium, which is the
        // difference between "this is broken" and "Spotify does not allow
        // apps to control playback on a free account".
        + "playlist-read-collaborative user-read-private "
        // Spotify's queue is "now and next": it carries no history, so for
        // a playlist it will not let us list, the songs already played have
        // to come from somewhere. They come from here, with the context
        // they were played from attached, which is what makes them
        // placeable above the current song instead of guessed at.
        + "user-read-recently-played";

    internal static HttpClient Http { get; set; } = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim PlaybackGate = new(1, 1);
    private static readonly SpotifyReadCache<JsonElement?> ApiReads = new(cacheMaxAge: value =>
        value == null || value.Value.ValueKind == JsonValueKind.Object
            && value.Value.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Null
            ? BackgroundReadMaxAge : TimeSpan.MaxValue,
        failureDelay: error => error is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.NotFound }
            ? TimeSpan.FromSeconds(30) : error is HttpRequestException ? TransientReadRetryDelay : TimeSpan.Zero);
    private static readonly SpotifyReadCache<string> ArtworkReads = new(64, value => value.Length > 0);
    internal static TimeSpan BackgroundReadMaxAge { get; set; } = TimeSpan.FromSeconds(30);
    internal static TimeSpan TransientReadRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long the playlist context, device volume and library state may be
    /// reused while Windows is supplying the playback itself.
    /// </summary>
    // Track changes and commands invalidate this shared player cache immediately.
    // The timer only corrects changes that Windows media events cannot identify.
    internal static TimeSpan MetadataReadMaxAge { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The track the playlist context, volume and library state were last
    /// read for.
    /// </summary>
    // Track identity comes from Windows events. Context-only changes are not
    // exposed by GSMTC and still require cloud correction.
    private static string _metadataTrack = "";
    internal static TimeSpan PollInterval => TimeSpan.FromSeconds(1);
    internal static async Task<TimeSpan> ContinuousControlIntervalAsync(VirtualDeckButton key, CancellationToken ct)
    {
        if (SpotifyBroker.UseRemote)
            return TimeSpan.FromMilliseconds(await SpotifyBroker.CallAsync<double>("controlInterval", key, ct).ConfigureAwait(false));
        bool native = ButtonOperation(key) == "nowplaying"
            && (await LocalMedia.ReadAsync(ct).ConfigureAwait(false)) is { CanSeek: true, DurationTicks: > 0 };
        return TimeSpan.FromMilliseconds(native ? 80 : 500);
    }
    internal static TimeSpan RateLimitRemaining => ApiLimit?.Remaining ?? TimeSpan.Zero;

    private static void CheckApiAvailability()
    {
        TimeSpan remaining = RateLimitRemaining;
        if (remaining > TimeSpan.Zero) throw new SpotifyRateLimitException(remaining, ApiLimit);
    }
    private static long _playbackRevision;
    private static long _playbackCommandRevision;
    internal static long PlaybackRevision => SpotifyBroker.UseRemote ? SpotifyBroker.Revision : Interlocked.Read(ref _playbackRevision);
    internal static event Action? PlaybackChanged;
    internal static void RequestObserverRefresh() => PlaybackChanged?.Invoke();
    internal static void ReceiveBrokerRevision() => RequestObserverRefresh();
    internal static void NotifyPlaybackChanged(bool invalidateApi = true)
    {
        if (invalidateApi) InvalidatePlaybackReads(includeQueue: true);
        LocalMedia.Invalidate();
        Interlocked.Increment(ref _playbackRevision);
        SignalPlaybackChange();
        PlaybackChanged?.Invoke();
    }
    private static string _localDeviceId = string.Empty;
    private static bool _playerObservedElsewhere;
    internal static ISpotifyDesktopApp DesktopApp { get; set; } = new SpotifyDesktopApp();
    internal static TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(15);

    internal static bool IsConnected
    {
        get
        {
            SpotifySettings settings = SpotifyStore.Load();
            return settings.RefreshToken.Length > 0 && IsUserClientId(settings.ClientId);
        }
    }

    /// <summary>
    /// True when the account was connected before ScreenBridge needed one of
    /// the permissions it now uses. Spotify answers 403 for anything the old
    /// token does not cover, and only a new consent fixes it.
    /// </summary>
    internal static bool NeedsReconnect
    {
        get
        {
            SpotifySettings settings = SpotifyStore.Load();
            if (settings.RefreshToken.Length == 0)
            {
                return false;
            }
            if (!IsUserClientId(settings.ClientId)) return true;
            string[] granted = settings.Scope.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries);
            return Scopes
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Any(wanted => !granted.Contains(
                    wanted,
                    StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Runs the browser consent once and keeps the refresh token. The code
    /// verifier never leaves this process, so nothing secret is shipped.
    /// </summary>
    internal static async Task<SpotifySettings> ConnectAsync(
        string clientId,
        CancellationToken cancellationToken)
    {
        string id = RequireUserClientId(clientId);
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<SpotifySettings>("connect", id, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("auth:connect");
        string verifier = RandomText(64);
        string challenge = Convert.ToBase64String(
                SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        using var listener = new HttpListener();
        listener.Prefixes.Add(Redirect);
        listener.Start();
        try
        {
            string url = "https://accounts.spotify.com/authorize"
                + "?response_type=code"
                + "&client_id=" + Uri.EscapeDataString(id)
                + "&scope=" + Uri.EscapeDataString(Scopes)
                + "&redirect_uri=" + Uri.EscapeDataString(Redirect)
                + "&code_challenge_method=S256"
                + "&code_challenge=" + challenge;
            OpenBrowser(url);

            HttpListenerContext context = await listener
                .GetContextAsync()
                .WaitAsync(TimeSpan.FromMinutes(3), cancellationToken)
                .ConfigureAwait(false);
            string? code = context.Request.QueryString["code"];
            await RespondAsync(context, code != null).ConfigureAwait(false);
            if (code == null)
            {
                throw new InvalidOperationException(
                    "Spotify did not return an authorization code.");
            }

            using var request = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "authorization_code",
                    ["code"] = code,
                    ["redirect_uri"] = Redirect,
                    ["client_id"] = id,
                    ["code_verifier"] = verifier,
                });
            SpotifySettings settings = await ExchangeAsync(
                    request,
                    id,
                    string.Empty,
                    cancellationToken)
                .ConfigureAwait(false);
            await SaveUserConnectionAsync(settings, cancellationToken).ConfigureAwait(false);
            return settings;
        }
        finally
        {
            listener.Stop();
        }
    }

    internal static async Task<VirtualDeckState?> ExecuteAsync(
        VirtualDeckAction action,
        CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<VirtualDeckState?>("execute", action, cancellationToken).ConfigureAwait(false);
        string usageOperation = action.GetSetting("operation", action.Value).Trim().ToLowerInvariant();
        using var usage = SpotifyUsage.Observe("command:" + (usageOperation is "play" or "playpause" or "nowplaying"
            or "next" or "previous" or "shuffle" or "repeat" or "volume" or "volumeup" or "volumedown"
            or "seek" or "seekforward" or "seekback" or "like" ? usageOperation : "playpause"));
        await PlaybackGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _playbackCommandRevision);
        Interlocked.Increment(ref _playbackRevision);
        Interlocked.Exchange(ref _selectedPlayback, null);
        try
        {
            if (await TryExecuteLocalAsync(action, cancellationToken).ConfigureAwait(false) is { } local)
            {
                // Local controls do not change playlist contents or cloud-only
                // facts. A different song invalidates those through ObserveLocalTrack.
                return local;
            }
            CheckApiAvailability();
            string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
            string operation = action.GetSetting("operation", action.Value).ToLowerInvariant();
            await EnsureLocalPlayerAsync(token, cancellationToken,
                reuseKnownDevice: true,
                willPlay: operation == "play")
                .ConfigureAwait(false);
            return await ExecuteOnLocalPlayerAsync(action, token, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            PlaybackGate.Release();
            NotifyPlaybackChanged(invalidateApi: false);
        }
    }

    private static async Task<VirtualDeckState?> ExecuteOnLocalPlayerAsync(
        VirtualDeckAction action,
        string token,
        CancellationToken cancellationToken)
    {
        string operation = action.GetSetting("operation", action.Value)
            .Trim()
            .ToLowerInvariant();
        bool? commanded = null;
        bool? switched = null;
        string? repeatMode = null;
        int? volumeLevel = null;

        switch (operation)
        {
            case "next":
                await SendAsync(HttpMethod.Post, "me/player/next", token,
                    cancellationToken).ConfigureAwait(false);
                break;
            case "previous":
                // Past the first few seconds, "previous" means "start this
                // one again" — which is what Spotify's own button does.
                JsonElement? current = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
                if (current is JsonElement now
                    && now.TryGetProperty("progress_ms", out JsonElement into)
                    && into.ValueKind == JsonValueKind.Number
                    && into.GetInt32() > 3000)
                {
                    await SendAsync(HttpMethod.Put,
                        "me/player/seek?position_ms=0", token,
                        cancellationToken).ConfigureAwait(false);
                    break;
                }
                await SendAsync(HttpMethod.Post, "me/player/previous", token,
                    cancellationToken).ConfigureAwait(false);
                break;
            case "shuffle":
                switched = !await ShuffleAsync(token, cancellationToken).ConfigureAwait(false);
                await SendAsync(HttpMethod.Put,
                    "me/player/shuffle?state=" + (switched.Value ? "true" : "false"),
                    token, cancellationToken).ConfigureAwait(false);
                break;
            case "volume":
            case "volumeup":
            case "volumedown":
                volumeLevel = await VolumeAsync(
                        action,
                        operation == "volumedown" ? -1 : 1,
                        token,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "repeat":
                repeatMode = await RepeatAsync(token, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "seekforward":
            case "seekback":
                await SeekAsync(
                        action,
                        operation == "seekback" ? -1 : 1,
                        token,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "seek":
                await SeekToAsync(action, token, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "nowplaying":
                // Every other deck plugin makes the display key a play/pause
                // as well; a key that does nothing when pressed feels broken.
                commanded = await PlayPauseAsync(token, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "like":
                return await LikeAsync(token, cancellationToken)
                    .ConfigureAwait(false);
            case "play":
                string previousTrack = string.Join('\n', _metadataTrack.Split('\n').Take(2));
                var playback = await PlayContextAsync(
                        action.GetSetting("uri"),
                        token,
                        cancellationToken)
                    .ConfigureAwait(false);
                bool single = playback.Context.Contains(":track:", StringComparison.Ordinal)
                    || playback.Context.Contains(":episode:", StringComparison.Ordinal);
                SpotifySnapshot confirmed = await ConfirmPlaybackAsync(single ? playback.Context : null, token,
                    cancellationToken, single ? null : playback.Context, playback.Playing, previousTrack).ConfigureAwait(false);
                return new VirtualDeckState { Enabled = true, Active = true,
                    StateKnown = true, Quality = "confirmed", Source = confirmed.Source, ObservedAt = confirmed.ObservedAt };
            default:
                commanded = await PlayPauseAsync(token, cancellationToken)
                    .ConfigureAwait(false);
                break;
        }
        if (volumeLevel is int requestedVolume)
        {
            if (_last != null) _last = ReconcileVolume(_last);
            return new VirtualDeckState { Enabled = true, Level = requestedVolume / 100.0,
                StateKnown = false, Quality = "pending", Source = "spotify-web-api-command" };
        }
        SpotifySnapshot snapshot = await ReadSnapshotAsync(cancellationToken, includeArtwork: false, requireApiMetadata: true).ConfigureAwait(false)
            ?? new SpotifySnapshot(false, string.Empty, string.Empty, string.Empty, -1, false, false, string.Empty);
        if (commanded is bool running && snapshot.Playing != running)
            snapshot = snapshot with { Playing = running, Quality = "pending" };
        if (switched is bool shuffled && snapshot.Shuffle != shuffled)
            snapshot = snapshot with { Shuffle = shuffled, Quality = "pending" };
        if (repeatMode != null && snapshot.RepeatMode != repeatMode)
            snapshot = snapshot with { Repeat = repeatMode != "off", RepeatMode = repeatMode, Quality = "pending" };
        _last = snapshot;
        var key = new VirtualDeckButton { Action = "spotify", Value = operation, Actions = [action] };
        VirtualDeckState state = StateForButton(key, snapshot, false);
        return state;
    }

    /// <summary>
    /// What one read of the player tells every Spotify key: the display key
    /// wants art and progress, shuffle and repeat want their own switch, and
    /// the like key wants to know whether this track is saved.
    /// </summary>
    internal sealed record SpotifySnapshot(
        bool Playing,
        string Title,
        string Artist,
        string Art,
        double Progress,
        bool Shuffle,
        bool Repeat,
        string TrackId,
        string Context = "",
        string RepeatMode = "off",
        int Volume = -1,
        string ArtworkUrl = "",
        bool ShuffleKnown = true,
        bool RepeatKnown = true,
        string Source = "spotify-web-api",
        string Quality = "confirmed",
        DateTimeOffset? ObservedAt = null,
        bool ContextKnown = true,
        string VolumeQuality = "confirmed",
        DateTimeOffset? VolumeObservedAt = null,
        bool VolumeSupported = true);

    private static readonly SpotifyReadCache<string> CoverReads = new(128);
    private static SpotifySnapshot? _last;

    internal static async Task<SpotifySnapshot?> ReadSnapshotAsync(
        CancellationToken cancellationToken,
        bool includeArtwork = true,
        bool requireApiMetadata = false,
        bool requireVolume = false)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<SpotifySnapshot?>("snapshot", new { includeArtwork, requireApiMetadata, requireVolume }, cancellationToken).ConfigureAwait(false);
        if (requireVolume) PrepareVolumeRead();
        using var usage = SpotifyUsage.Observe(requireApiMetadata ? "read:metadata" : "read:snapshot");
        if (await ReadLocalSnapshotAsync(cancellationToken).ConfigureAwait(false) is { } local)
        {
            // GSMTC supplies playback and artwork, not playlist context,
            // library IDs or Spotify's device volume. Fetch those only when
            // the deck actually contains controls that need them.
            // A source/track can change in Spotify even while it is paused.
            // Its identity invalidates the shared cache on the next local read.
            if ((requireApiMetadata || requireVolume || CloudConfirmationPending) && IsConnected
                && (!requireVolume || VolumeReadReady))
            {
                try
                {
                    string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
                    _ = await GetAsync("me/player", token, cancellationToken,
                        requireVolume ? VolumeReadMaxAge : MetadataReadMaxAge).ConfigureAwait(false);
                    local = await ReadLocalSnapshotAsync(cancellationToken).ConfigureAwait(false) ?? local;
                }
                catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsTransientReadFailure(error)) { }
            }
            long localRevision = PlaybackRevision;
            if (includeArtwork && local.Art.Length == 0)
                local = local with { Art = await ReadArtworkAsync(local.ArtworkUrl, cancellationToken).ConfigureAwait(false) };
            return localRevision == PlaybackRevision ? _last = local : _last ?? local with { Quality = "stale" };
        }
        if (!IsConnected)
        {
            return null;
        }
        long cloudRevision = PlaybackRevision;
        JsonElement? player;
        try
        {
            string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
            player = await GetAsync("me/player", token, cancellationToken,
                BackgroundReadMaxAge).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && IsTransientReadFailure(error))
        {
            // A failed read says nothing about playback. Keep the last confirmed state.
            return _last is { } previous ? ReconcileVolume(previous) with { Quality = "stale" } : null;
        }
        // A command or native event may have overtaken this HTTP read. Do
        // not let its response overwrite the newer shared playback state.
        if (cloudRevision != PlaybackRevision) return _last;
        if (player is not JsonElement state
            || !state.TryGetProperty("item", out JsonElement item)
            || item.ValueKind != JsonValueKind.Object)
        {
            if (_playerObservedElsewhere)
                return _last == null ? ReconcileVolume(new SpotifySnapshot(false, "", "", "", -1, false, false, "",
                    ContextKnown: false, ShuffleKnown: false, RepeatKnown: false))
                    : ReconcileVolume(_last) with { Playing = false, Progress = -1, ContextKnown = false,
                        ShuffleKnown = false, RepeatKnown = false };
            if (ReconcileSelectedPlayback(null) is { } selected) return selected;
            // During a confirmed repeat transition the read endpoint can
            // briefly return 204. That is not evidence that repeat is OFF.
            if (_last != null && Volatile.Read(ref _repeatConfirmation) is { } pending
                && System.Diagnostics.Stopwatch.GetTimestamp() < pending.Expires)
                return _last with { Repeat = pending.Mode != "off", RepeatMode = pending.Mode, Quality = "pending" };
            // A missing player is not a confirmed pause/repeat/shuffle change.
            // Retain the last observation, but receivers must not present it as truth.
            return _last == null
                ? ReconcileVolume(new SpotifySnapshot(
                    false, string.Empty, string.Empty, string.Empty, -1,
                    false, false, string.Empty, Quality: "unknown", ContextKnown: false,
                    ShuffleKnown: false, RepeatKnown: false))
                : ReconcileVolume(_last) with { Quality = "stale", ContextKnown = false };
        }
        SpotifySnapshot snapshot = ReconcileSeek(await SnapshotFromPlayerAsync(state, includeArtwork, cancellationToken).ConfigureAwait(false));
        return cloudRevision == PlaybackRevision ? _last = snapshot : _last;
    }

    private static async Task<SpotifySnapshot> SnapshotFromPlayerAsync(
        JsonElement state, bool includeArtwork, CancellationToken cancellationToken)
    {
        JsonElement item = state.GetProperty("item");
        double progress = state.TryGetProperty("progress_ms", out JsonElement at)
            && at.TryGetInt32(out int position)
            && item.TryGetProperty("duration_ms", out JsonElement span)
            && span.TryGetInt32(out int duration) && duration > 0
                ? Math.Clamp(position / (double)duration, 0, 1) : -1;
        string actualRepeat = state.TryGetProperty("repeat_state", out JsonElement repeatReading)
            ? repeatReading.GetString() ?? "off" : "off";
        string confirmedRepeat = ReconcileRepeat(actualRepeat);
        return ReconcileVolume(new SpotifySnapshot(
            state.TryGetProperty("is_playing", out JsonElement on)
                && on.ValueKind == JsonValueKind.True,
            Track(item),
            Artist(item),
            includeArtwork ? await ArtAsync(item, cancellationToken).ConfigureAwait(false)
                : ArtworkReads.TryRead(ArtworkUrl(item), TimeSpan.FromHours(24), out string art) ? art : string.Empty,
            progress,
            state.TryGetProperty("shuffle_state", out JsonElement mixed)
                && mixed.ValueKind == JsonValueKind.True,
            confirmedRepeat != "off",
            item.TryGetProperty("id", out JsonElement id)
                ? id.GetString() ?? string.Empty
                : string.Empty,
            state.TryGetProperty("context", out JsonElement source)
                && source.ValueKind == JsonValueKind.Object
                && source.TryGetProperty("uri", out JsonElement from)
                    ? from.GetString() ?? string.Empty
                    : string.Empty,
            confirmedRepeat,
            state.TryGetProperty("device", out JsonElement playbackDevice)
                && playbackDevice.TryGetProperty("volume_percent", out JsonElement volume)
                && volume.ValueKind == JsonValueKind.Number
                && volume.TryGetInt32(out int percent) ? percent : -1,
            ArtworkUrl(item), Quality: Volatile.Read(ref _repeatConfirmation) == null ? "confirmed" : "pending",
            ObservedAt: _webPlayerObservedAt));
    }

    /// <summary>
    /// A row in the picker. Everything here comes back with the listing, so
    /// showing a cover and a second line costs no extra call.
    /// </summary>
    internal sealed record SpotifyPlaylist(
        string Name,
        string Uri,
        string ImageUrl,
        string Kind,
        int Count,
        string Owner);

    /// <summary>
    /// What this account can play from, so a key is chosen from a list
    /// rather than by pasting a link. Saved playlists first, then albums.
    /// </summary>
    internal static async Task<IReadOnlyList<SpotifyPlaylist>> LibraryAsync(
        CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<List<SpotifyPlaylist>>("library", null, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("read:playlists");
        // The client protocol knows the account's own playlists, so the
        // picker costs no Web API call at all when the pairing is there --
        // this listing used to be read on every start of the app and every
        // open of the editor, and was empty whenever the quota was spent.
        if (await ReadProtocolLibraryAsync(cancellationToken).ConfigureAwait(false)
            is { Count: > 0 } paired)
        {
            return paired;
        }
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<SpotifyPlaylist>();
        await CollectAsync(
                "me/playlists?limit=50",
                token,
                item => item,
                "playlist",
                found,
                cancellationToken)
            .ConfigureAwait(false);
        await CollectAsync(
                "me/albums?limit=50",
                token,
                item => item.TryGetProperty("album", out JsonElement album)
                    ? album
                    : item,
                "album",
                found,
                cancellationToken)
            .ConfigureAwait(false);
        return found;
    }

    private static async Task CollectAsync(
        string path,
        string token,
        Func<JsonElement, JsonElement> unwrap,
        string kind,
        List<SpotifyPlaylist> into,
        CancellationToken cancellationToken)
    {
        JsonElement? page = await GetAsync(path, token, cancellationToken, TimeSpan.FromMinutes(1))
            .ConfigureAwait(false);
        if (page is not JsonElement body
            || !body.TryGetProperty("items", out JsonElement items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        foreach (JsonElement row in items.EnumerateArray())
        {
            JsonElement item = unwrap(row);
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("uri", out JsonElement uri)
                || uri.GetString() is not string address
                || address.Length == 0)
            {
                continue;
            }
            string name = item.TryGetProperty("name", out JsonElement label)
                ? label.GetString() ?? address
                : address;
            into.Add(new SpotifyPlaylist(
                name,
                address,
                Smallest(item),
                kind,
                // A playlist's song count moved from "tracks" to "items" in
                // Spotify's February 2026 change, so every playlist in the
                // picker had been reporting nought songs. The old name is
                // still read for a token issued before the change.
                (item.TryGetProperty("items", out JsonElement tracks)
                    || item.TryGetProperty("tracks", out tracks))
                    && tracks.ValueKind == JsonValueKind.Object
                    && tracks.TryGetProperty("total", out JsonElement total)
                    && total.ValueKind == JsonValueKind.Number
                        ? total.GetInt32()
                        : 0,
                Owner(item, kind)));
        }
    }

    /// <summary>The smallest cover offered: these are shown at 44 px.</summary>
    private static string Smallest(JsonElement item)
    {
        if (!item.TryGetProperty("images", out JsonElement images)
            || images.ValueKind != JsonValueKind.Array
            || images.GetArrayLength() == 0)
        {
            return string.Empty;
        }
        string url = string.Empty;
        int best = int.MaxValue;
        foreach (JsonElement image in images.EnumerateArray())
        {
            if (!image.TryGetProperty("url", out JsonElement address)
                || address.GetString() is not string candidate
                || candidate.Length == 0)
            {
                continue;
            }
            int width = image.TryGetProperty("width", out JsonElement size)
                && size.ValueKind == JsonValueKind.Number
                    ? size.GetInt32()
                    : int.MaxValue;
            if (url.Length == 0 || width < best)
            {
                url = candidate;
                best = width;
            }
        }
        return url;
    }

    private static string Owner(JsonElement item, string kind)
    {
        if (kind == "album")
        {
            if (item.TryGetProperty("artists", out JsonElement artists)
                && artists.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement artist in artists.EnumerateArray())
                {
                    if (artist.TryGetProperty("name", out JsonElement who)
                        && who.GetString() is string performer
                        && performer.Length > 0)
                    {
                        return performer;
                    }
                }
            }
            return string.Empty;
        }
        return item.TryGetProperty("owner", out JsonElement owner)
            && owner.TryGetProperty("display_name", out JsonElement display)
                ? display.GetString() ?? string.Empty
                : string.Empty;
    }

    /// <summary>
    /// The cover of whatever a playlist key points at, so the key shows the
    /// playlist rather than a generic list glyph. Fetched once per link.
    /// </summary>
    internal static async Task<string> CoverAsync(
        string uri,
        CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<string>("cover", uri, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("read:playlist-cover");
        if (!IsConnected || PlayableUri(uri) is not string context)
        {
            return string.Empty;
        }
        try
        {
            return await CoverReads.ReadAsync(ApiBase + context, TimeSpan.FromHours(1),
                ct => FetchCoverAsync(context, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException
            || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // A transient download failure is not a known-missing cover.
            return string.Empty;
        }
    }

    private static async Task<string> FetchCoverAsync(string context, CancellationToken cancellationToken)
    {
        string scope = AccountCacheScope();
        if (SpotifyDiskCache.Read<string>(scope, "cover", context, TimeSpan.FromHours(1)) is { } cached) return cached;
        string[] fields = context.Split(':');
        string path = fields[^2].ToLowerInvariant() switch
        {
            "playlist" => "playlists/",
            "album" => "albums/",
            "artist" => "artists/",
            "show" => "shows/",
            "track" => "tracks/",
            "episode" => "episodes/",
            _ => string.Empty,
        };
        if (path.Length == 0)
        {
            return string.Empty;
        }
        // Spotify publishes the cover of anything playable in its public
        // oEmbed answer: 794 bytes, about a quarter of a second, no token
        // and -- what matters on a deck full of playlist keys -- no API
        // quota. The read below needs one API request per key every time a
        // cover expires, and answers 403 for a playlist belonging to
        // somebody else, which was then cached as "no cover" for an hour.
        if (await ReadEmbedCoverAsync(context, cancellationToken).ConfigureAwait(false) is { Length: > 0 } published)
        {
            string art = await DownloadArtworkAsync(published, cancellationToken).ConfigureAwait(false);
            if (art.Length > 0)
            {
                SpotifyDiskCache.Write(scope, "cover", context, art);
                return art;
            }
        }
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        JsonElement? item;
        try { item = await GetAsync(
                path + fields[^1],
                token,
                cancellationToken, TimeSpan.FromHours(1))
            .ConfigureAwait(false); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            // Permission-denied/missing covers are not transient failures.
            // Cache the empty result instead of asking again every second.
            return string.Empty;
        }
        if (item is not JsonElement found)
        {
            return string.Empty;
        }
        JsonElement images = default;
        bool has = found.TryGetProperty("images", out images)
            || (found.TryGetProperty("album", out JsonElement album)
                && album.TryGetProperty("images", out images));
        string data = string.Empty;
        if (has && images.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement image in images.EnumerateArray())
            {
                if (image.TryGetProperty("url", out JsonElement address)
                    && address.GetString() is string url
                    && url.Length > 0)
                {
                    data = await DownloadArtworkAsync(url, cancellationToken).ConfigureAwait(false);
                    break;
                }
            }
        }
        if (data.Length > 0) SpotifyDiskCache.Write(scope, "cover", context, data);
        return data;
    }

    /// <summary>Is this track in the library? For the like key's heart.</summary>
    internal static async Task<bool> IsSavedAsync(
        string trackId,
        CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<bool>("saved", trackId, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("read:library-state");
        if (!IsConnected) return false;
        if (trackId.StartsWith("local:", StringComparison.Ordinal))
        {
            string access = await TokenAsync(cancellationToken).ConfigureAwait(false);
            var player = await GetAsync("me/player", access, cancellationToken, MetadataReadMaxAge).ConfigureAwait(false);
            if (player is not { } now || !now.TryGetProperty("item", out var current)) return false;
            trackId = String(current, "id");
        }
        if (trackId.Length == 0 || !IsConnected)
        {
            return false;
        }
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        JsonElement? saved = await GetAsync(
                "me/library/contains?uris=" + Uri.EscapeDataString("spotify:track:" + trackId),
                token,
                cancellationToken, MetadataReadMaxAge)
            .ConfigureAwait(false);
        return saved is JsonElement array
            && array.ValueKind == JsonValueKind.Array
            && array.GetArrayLength() > 0
            && array[0].ValueKind == JsonValueKind.True;
    }

    private static string Track(JsonElement item)
    {
        return item.TryGetProperty("name", out JsonElement name)
            ? name.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string Artist(JsonElement item)
    {
        if (!item.TryGetProperty("artists", out JsonElement artists)
            || artists.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        var names = new List<string>();
        foreach (JsonElement artist in artists.EnumerateArray())
        {
            if (artist.TryGetProperty("name", out JsonElement who)
                && who.GetString() is string performer
                && performer.Length > 0)
            {
                names.Add(performer);
            }
        }
        return string.Join(", ", names);
    }

    /// <summary>
    /// The album cover, as the key image. Downloaded once per track: the
    /// display key is read every few seconds and the art rarely changes.
    /// </summary>
    private static async Task<string> ArtAsync(
        JsonElement item,
        CancellationToken cancellationToken)
    {
        return await ReadArtworkAsync(ArtworkUrl(item), cancellationToken).ConfigureAwait(false);
    }

    private static string ArtworkUrl(JsonElement item)
    {
        if (!item.TryGetProperty("album", out JsonElement album)
            || !album.TryGetProperty("images", out JsonElement images)
            || images.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        string url = string.Empty;
        int best = int.MaxValue;
        foreach (JsonElement image in images.EnumerateArray())
        {
            if (!image.TryGetProperty("url", out JsonElement address)
                || address.GetString() is not string candidate
                || candidate.Length == 0)
            {
                continue;
            }
            int width = image.TryGetProperty("width", out JsonElement size)
                && size.ValueKind == JsonValueKind.Number
                    ? size.GetInt32()
                    : 0;
            // The smallest cover that still fills a key.
            if (url.Length == 0 || (width >= 160 && width < best))
            {
                url = candidate;
                best = width >= 160 ? width : best;
            }
        }
        return url;
    }

    internal static async Task<string> ReadArtworkAsync(string url, CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<string>("art", url, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("read:artwork");
        if (url.StartsWith("local:", StringComparison.Ordinal))
            return await LocalMedia.ArtworkAsync(url, cancellationToken).ConfigureAwait(false);
        if (url.Length == 0)
        {
            return string.Empty;
        }
        try
        {
            return await DownloadArtworkAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (
            error is HttpRequestException || error is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    private static Task<string> DownloadArtworkAsync(string url, CancellationToken cancellationToken) =>
        ArtworkReads.ReadAsync(url, TimeSpan.FromHours(24), async ct =>
        {
            string scope = AccountCacheScope();
            if (SpotifyDiskCache.Read<string>(scope, "image", url, TimeSpan.FromHours(24)) is { } cached) return cached;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await SendSpotifyHttpAsync(request, "image", ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            string data = Convert.ToBase64String(bytes);
            if (data.Length > 0) SpotifyDiskCache.Write(scope, "image", url, data);
            return data;
        }, cancellationToken);

    /// <summary>The current track, for a key that shows what is playing.</summary>
    internal static async Task<VirtualDeckState?> NowPlayingAsync(
        string token,
        CancellationToken cancellationToken)
    {
        JsonElement? player = await GetAsync(
                "me/player",
                token,
                cancellationToken)
            .ConfigureAwait(false);
        if (player is not JsonElement state
            || !state.TryGetProperty("item", out JsonElement item)
            || item.ValueKind != JsonValueKind.Object)
        {
            // Spotify answers 204 when it is closed or idle. Keep the last
            // track on the key rather than blanking it; an empty title is
            // only for the case where nothing has played at all, and is the
            // caller's cue to word that itself.
            return new VirtualDeckState
            {
                Enabled = false,
                Active = false,
                Title = _last?.Title ?? string.Empty,
                Subtitle = _last?.Artist ?? string.Empty,
                IconData = _last?.Art ?? string.Empty,
            };
        }
        string title = Track(item);
        string performers = Artist(item);
        bool playing = state.TryGetProperty("is_playing", out JsonElement on)
            && on.ValueKind == JsonValueKind.True;
        return new VirtualDeckState
        {
            Enabled = true,
            Active = playing,
            Title = title,
            Subtitle = performers,
        };
    }

    /// <summary>Returns whether it is playing after the press.</summary>
    /// <summary>
    /// Start or stop, whichever the player is not already doing.
    /// </summary>
    /// <remarks>
    /// Asking "is_playing" and sending the opposite looks right and produces
    /// "Player command failed: Restriction violated" often enough to be
    /// noticed: the field lags a moment behind the player, so a key pressed
    /// just after a track starts sends play to something already playing, and
    /// Spotify refuses.
    ///
    /// The same answer carries actions.disallows, which says outright what
    /// cannot be done right now — resuming is disallowed while it plays,
    /// pausing while it does not. That is a statement about the command rather
    /// than a guess from a state, so it is believed first. If it is absent the
    /// old reading stands, and a refusal is taken to mean the player was the
    /// other way round, so the other command is sent rather than an error put
    /// in front of someone who only wanted the music to stop.
    /// </remarks>
    private static async Task<bool> PlayPauseAsync(
        string token,
        CancellationToken cancellationToken)
    {
        JsonElement? player = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        bool playing = player is JsonElement state
            && state.TryGetProperty("is_playing", out JsonElement on)
            && on.ValueKind == JsonValueKind.True;

        if (player is JsonElement answer
            && answer.TryGetProperty("actions", out JsonElement actions)
            && actions.TryGetProperty("disallows", out JsonElement disallows))
        {
            if (Disallowed(disallows, "resuming"))
            {
                playing = true;
            }
            else if (Disallowed(disallows, "pausing"))
            {
                playing = false;
            }
        }

        try
        {
            await SendAsync(
                    HttpMethod.Put,
                    playing ? "me/player/pause" : "me/player/play",
                    token,
                    cancellationToken)
                .ConfigureAwait(false);
            return !playing;
        }
        catch (InvalidOperationException error)
            when (error.Message.Contains(
                "Restriction violated",
                StringComparison.OrdinalIgnoreCase))
        {
            await SendAsync(
                    HttpMethod.Put,
                    playing ? "me/player/play" : "me/player/pause",
                    token,
                    cancellationToken)
                .ConfigureAwait(false);
            return playing;
        }
    }

    private static bool Disallowed(JsonElement disallows, string action) =>
        disallows.TryGetProperty(action, out JsonElement value)
        && value.ValueKind == JsonValueKind.True;

    private static async Task<bool> ShuffleAsync(
        string token,
        CancellationToken cancellationToken)
    {
        JsonElement? player = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        return player is JsonElement state
            && state.TryGetProperty("shuffle_state", out JsonElement shuffle)
            && shuffle.ValueKind == JsonValueKind.True;
    }

    /// <summary>Repeat cycles the way the Spotify client does.</summary>
    private static async Task<string> RepeatAsync(
        string token,
        CancellationToken cancellationToken)
    {
        JsonElement? player = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        string current = player is JsonElement state
            && state.TryGetProperty("repeat_state", out JsonElement repeat)
                ? repeat.GetString() ?? "off"
                : "off";
        current = ReconcileRepeat(current);
        string next = current switch
        {
            "off" => "context",
            "context" => "track",
            _ => "off",
        };
        await SendAsync(
                HttpMethod.Put,
                "me/player/repeat?state=" + next,
                token,
                cancellationToken)
            .ConfigureAwait(false);
        ConfirmRepeatCommand(next);
        return next;
    }

    private static async Task SeekAsync(
        VirtualDeckAction action,
        int direction,
        string token,
        CancellationToken cancellationToken)
    {
        int seconds = int.TryParse(action.GetSetting("seconds", "15"),
            out int parsed) ? Math.Clamp(parsed, 1, 600) : 15;
        JsonElement? player = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        if (player is not JsonElement state
            || !state.TryGetProperty("progress_ms", out JsonElement at)
            || at.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException(
                "Nothing is playing in Spotify, so there is nothing to seek.");
        }
        int progress = at.GetInt32();
        int target = Math.Max(0, progress + (direction * seconds * 1000));
        await SendAsync(
                HttpMethod.Put,
                "me/player/seek?position_ms=" + target,
                token,
                cancellationToken)
            .ConfigureAwait(false);
        ConfirmSeekCommand(state, target);
    }

    /// <summary>
    /// Jump to a place in the track, as a share of its length.
    /// </summary>
    /// <remarks>
    /// What a dragged progress bar asks for. The existing seek moves by a
    /// fixed number of seconds from wherever the track happens to be, which
    /// cannot express "two thirds of the way in"; this takes the position
    /// straight from the drag.
    ///
    /// The length has to be asked for, because a share means nothing without
    /// it, and the same call says whether anything is playing at all.
    /// </remarks>
    private static async Task SeekToAsync(
        VirtualDeckAction action,
        string token,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(
                action.GetSetting("level", action.GetSetting("value")),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out int percent))
        {
            return;
        }

        JsonElement? player = await CommandPlayerAsync(token, cancellationToken)
            .ConfigureAwait(false);
        if (player is not JsonElement state
            || !state.TryGetProperty("item", out JsonElement item)
            || !item.TryGetProperty("duration_ms", out JsonElement length)
            || length.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException(
                "Nothing is playing in Spotify, so there is nothing to seek.");
        }

        int duration = length.GetInt32();
        int target = (int)Math.Round(
            duration * (Math.Clamp(percent, 0, 100) / 100d));

        // Landing exactly on the end stops playback on some clients, so the
        // last moment of the track is left alone.
        target = Math.Clamp(target, 0, Math.Max(0, duration - 1000));
        await SendAsync(
                HttpMethod.Put,
                "me/player/seek?position_ms=" + target.ToString(
                    CultureInfo.InvariantCulture),
                token,
                cancellationToken)
            .ConfigureAwait(false);
        ConfirmSeekCommand(state, target);
    }

    /// <summary>The current track for a display key, polled by the session.</summary>
    internal static async Task<VirtualDeckState?> ReadStateAsync(
        CancellationToken cancellationToken)
    {
        if (!IsConnected)
        {
            return null;
        }
        string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
        return await NowPlayingAsync(token, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<int> VolumeAsync(
        VirtualDeckAction action,
        int direction,
        string token,
        CancellationToken cancellationToken)
    {
        int step = int.TryParse(action.GetSetting("step", "10"), out int parsed)
            ? Math.Clamp(Math.Abs(parsed), 1, 100) * direction
            : 10 * direction;
        int next;
        if (action.GetSetting("operation", action.Value).Equals("volume", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(action.GetSetting("level", action.GetSetting("value")), out int absolute))
        {
            next = Math.Clamp(absolute, 0, 100);
        }
        else
        {
            int current = PendingVolumeForLocalDevice ?? -1;
            if (current < 0)
            {
                JsonElement? player = await GetAsync("me/player", token, cancellationToken).ConfigureAwait(false);
                current = player is JsonElement state ? DeviceVolume(state) : -1;
            }
            if (current < 0)
                throw new InvalidOperationException("Spotify has not reported a controllable volume for this PC.");
            next = Math.Clamp(current + step, 0, 100);
        }
        if (_webPlayer is { } known && IsLocalPlayback(known) && !SupportsDeviceVolume(known))
            throw new InvalidOperationException("Spotify does not support volume control on this device.");
        await SendAsync(
                HttpMethod.Put,
                "me/player/volume?volume_percent=" + next,
                token,
                cancellationToken)
            .ConfigureAwait(false);
        RecordVolumeCommand(next);
        return next;
    }

    private static async Task<VirtualDeckState?> LikeAsync(
        string token,
        CancellationToken cancellationToken)
    {
        JsonElement? player = await CommandPlayerAsync(token, cancellationToken).ConfigureAwait(false);
        if (player is not JsonElement state
            || !state.TryGetProperty("item", out JsonElement item)
            || !item.TryGetProperty("id", out JsonElement id)
            || id.GetString() is not string track
            || track.Length == 0)
        {
            throw new InvalidOperationException(
                "Nothing is playing in Spotify, so there is no track to save.");
        }
        JsonElement? saved = await GetAsync(
                "me/library/contains?uris=" + Uri.EscapeDataString("spotify:track:" + track),
                token,
                cancellationToken)
            .ConfigureAwait(false);
        bool already = saved is JsonElement array
            && array.ValueKind == JsonValueKind.Array
            && array.GetArrayLength() > 0
            && array[0].ValueKind == JsonValueKind.True;
        await SendAsync(
                already ? HttpMethod.Delete : HttpMethod.Put,
                "me/library?uris=" + Uri.EscapeDataString("spotify:track:" + track),
                token,
                cancellationToken)
            .ConfigureAwait(false);
        return new VirtualDeckState { Enabled = true, Active = !already,
            StateKnown = false, Quality = "pending", Source = "spotify-web-api-command" };
    }

    /// <summary>Returns whether it is playing after the press.</summary>
    private static async Task<(bool Playing, string Context)> PlayContextAsync(
        string uri,
        string token,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            throw new InvalidOperationException(
                "Give this key a Spotify playlist, album or track link.");
        }
        string context = await NormaliseAsync(uri, cancellationToken)
            .ConfigureAwait(false);

        // Pressing the key for what is already playing should not throw the
        // listener back to the first track: pause it, and resume where they
        // were next time.
        // A confirmed different context is an explicit switch. Otherwise
        // preserve the current-playlist pause/resume behavior, but do not
        // join an unrelated, stalled background volume/metadata request.
        bool switchContext = _last is { ContextKnown: true, Quality: "confirmed" } observed
            && !string.Equals(observed.Context, context, StringComparison.OrdinalIgnoreCase)
            && _webPlayerObservedAt is { } received
            && DateTimeOffset.UtcNow - received < (observed.Source == "windows-media-session"
                ? MetadataReadMaxAge : BackgroundReadMaxAge);
        JsonElement? current = switchContext ? null
            : await CommandPlayerAsync(token, cancellationToken, prioritizeCommand: true).ConfigureAwait(false);
        if (current is JsonElement now
            && now.TryGetProperty("context", out JsonElement from)
            && from.ValueKind == JsonValueKind.Object
            && from.TryGetProperty("uri", out JsonElement playing)
            && string.Equals(
                playing.GetString(),
                context,
                StringComparison.OrdinalIgnoreCase))
        {
            bool running = now.TryGetProperty("is_playing", out JsonElement on)
                && on.ValueKind == JsonValueKind.True;
            await SendAsync(
                    HttpMethod.Put,
                    running ? "me/player/pause" : "me/player/play",
                    token,
                    cancellationToken)
                .ConfigureAwait(false);
            return (!running, context);
        }
        // A track or an episode is one item; everything else is a context to
        // play from.
        bool single = context.Contains(":track:", StringComparison.Ordinal)
            || context.Contains(":episode:", StringComparison.Ordinal);
        string body = single
            ? "{\"uris\":[\"" + context + "\"]}"
            : "{\"context_uri\":\"" + context + "\"}";
        await SendAsync(
                HttpMethod.Put,
                "me/player/play",
                token,
                body,
                cancellationToken)
            .ConfigureAwait(false);
        return (true, context);
    }

    /// <summary>
    /// Accepts what someone actually copies out of Spotify — a share link —
    /// as well as the spotify:… uri the API wants.
    /// </summary>
    /// <summary>What Spotify will play from: a context, or a single item.</summary>
    private static readonly string[] PlayableKinds =
        ["playlist", "album", "artist", "show", "track", "episode"];

    /// <summary>
    /// Accepts what someone actually copies: a share link, a localised share
    /// link, a spotify.link from the phone, or the spotify:... uri. Anything
    /// else is refused with a reason rather than sent to the API to fail.
    /// </summary>
    private static async Task<string> NormaliseAsync(
        string uri,
        CancellationToken cancellationToken)
    {
        string value = uri.Trim();
        if (Parse(value) is string direct)
        {
            return direct;
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed)
            && (parsed.Scheme == Uri.UriSchemeHttp
                || parsed.Scheme == Uri.UriSchemeHttps))
        {
            // The phone's share sheet hands out spotify.link shorteners,
            // which say nothing until they are followed.
            try
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    parsed);
                using HttpResponseMessage response = await Http
                    .SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (response.RequestMessage?.RequestUri is Uri landed
                    && Parse(landed.ToString()) is string followed)
                {
                    return followed;
                }
            }
            catch (Exception error) when (
                error is HttpRequestException or TaskCanceledException)
            {
                // Fall through to the same complaint as anything else.
            }
        }
        throw new InvalidOperationException(
            "That is not a Spotify link. In Spotify use Share, Copy link, "
            + "and paste it into this key.");
    }

    /// <summary>
    /// The spotify:... uri a key's link points at, or null when it is not a
    /// link Spotify can play. Used to light the key that started what is
    /// playing.
    /// </summary>
    internal static string? PlayableUri(string value)
    {
        return Parse(value.Trim());
    }

    private static string? Parse(string value)
    {
        if (value.StartsWith("spotify:", StringComparison.OrdinalIgnoreCase))
        {
            string[] fields = value.Split(':');
            return fields.Length >= 3
                && PlayableKinds.Contains(
                    fields[^2],
                    StringComparer.OrdinalIgnoreCase)
                && fields[^1].Length > 0
                    ? "spotify:" + fields[^2].ToLowerInvariant() + ":"
                        + fields[^1]
                    : null;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? parsed)
            || !parsed.Host.EndsWith(
                "spotify.com",
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        string[] parts = parsed.AbsolutePath.Trim('/').Split('/');
        return parts.Length >= 2
            && PlayableKinds.Contains(
                parts[^2],
                StringComparer.OrdinalIgnoreCase)
            && parts[^1].Length > 0
                ? "spotify:" + parts[^2].ToLowerInvariant() + ":" + parts[^1]
                : null;
    }

    internal static async Task<string> TokenAsync(
        CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SpotifySettings settings = SpotifyStore.Load();
            if (settings.RefreshToken.Length == 0)
            {
                throw new InvalidOperationException(
                    "Connect Spotify in the Virtual Deck editor first.");
            }
            string clientId = RequireUserClientId(settings.ClientId);
            if (settings.AccessToken.Length > 0
                && settings.ExpiresAt > DateTimeOffset.UtcNow)
            {
                return settings.AccessToken;
            }
            CheckApiAvailability();
            using var request = new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = settings.RefreshToken,
                    ["client_id"] = clientId,
                });
            using var usage = SpotifyUsage.Observe("auth:refresh");
            SpotifySettings refreshed = await ExchangeAsync(
                    request,
                    clientId,
                    settings.RefreshToken,
                    cancellationToken)
                .ConfigureAwait(false);
            refreshed.CacheNamespace = CredentialCacheNamespace(settings);
            SpotifyStore.Save(refreshed);
            return refreshed.AccessToken;
        }
        finally
        {
            _ = Gate.Release();
        }
    }

    private static async Task<SpotifySettings> ExchangeAsync(
        FormUrlEncodedContent request,
        string clientId,
        string fallbackRefresh,
        CancellationToken cancellationToken)
    {
        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = request };
        using HttpResponseMessage response = await SendSpotifyHttpAsync(tokenRequest, "oauth", cancellationToken, clientId)
            .ConfigureAwait(false);
        string said = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        RecordRateLimit(response, said);
        Ensure(response, said);
        using JsonDocument body = JsonDocument.Parse(said);
        JsonElement root = body.RootElement;
        return new SpotifySettings
        {
            ClientId = clientId,
            Scope = root.TryGetProperty("scope", out JsonElement granted)
                ? granted.GetString() ?? string.Empty
                : string.Empty,
            AccessToken = root.TryGetProperty("access_token", out JsonElement a)
                ? a.GetString() ?? string.Empty
                : string.Empty,
            // A refresh response may omit the refresh token, which means the
            // existing one stays valid.
            RefreshToken = root.TryGetProperty("refresh_token", out JsonElement r)
                ? r.GetString() ?? fallbackRefresh
                : fallbackRefresh,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(
                root.TryGetProperty("expires_in", out JsonElement e)
                    ? Math.Max(60, e.GetInt32() - 60)
                    : 3000),
        };
    }

    private static async Task<JsonElement?> GetAsync(
        string path,
        string token,
        CancellationToken cancellationToken,
        TimeSpan maxAge = default,
        string cacheContext = "",
        bool prioritizeCommand = false)
    {
        string localTrack = _metadataTrack;
        long revision = Interlocked.Read(ref _playbackCommandRevision);
        string context = path == "me/player" ? localTrack : cacheContext;
        string cacheKey = ApiCacheKey(path, context);
        if (path == "me/player" && PlayerStarting && maxAge > StalePlayerRetry)
            maxAge = StalePlayerRetry;
        // Only bounded seek/repeat confirmation windows use this cadence.
        // Native seek keeps its event-based path and sends no Web API reads.
        if (path == "me/player" && CloudConfirmationPending
            && maxAge > TimeSpan.FromSeconds(1)) maxAge = TimeSpan.FromSeconds(1);
        JsonElement? value = await ApiReads.ReadAsync(cacheKey, maxAge,
            ct => GetUncachedAsync(path, token, ct), cancellationToken,
            supersedePending: prioritizeCommand).ConfigureAwait(false);
        if (path != "me/player") return value;
        lock (LocalTrackGate)
        {
            // Cache generations already reject retired HTTP flights. Apply
            // the same ordering to shared metadata and Tracks: a late reply
            // must not erase a newer confirmed context or mark it remote.
            if (revision != Interlocked.Read(ref _playbackCommandRevision) || localTrack != _metadataTrack
                || !ApiReads.TryReadCurrent(cacheKey, out value, out DateTimeOffset observedAt))
                return _playerObservedElsewhere ? null : _webPlayer;
            _playerObservedElsewhere = value is JsonElement observation && !IsLocalPlayback(observation);
            _volumePlayerAvailable = value is JsonElement volumePlayer && IsLocalPlayback(volumePlayer);
            _volumeObservationScope = VolumeScope;
            if (value is JsonElement player)
            {
                if (!IsLocalPlayback(player))
                {
                    Volatile.Write(ref _playerStartupUntil, 0);
                    return null;
                }
                _webPlayer = player;
                _webPlayerObservedAt = observedAt;
                if (!NothingLoaded(player)) Volatile.Write(ref _playerStartupUntil, 0);
                if (player.TryGetProperty("device", out JsonElement device)
                    && String(device, "id") is { Length: > 0 } deviceId)
                {
                    _localDeviceId = deviceId;
                    _localDeviceApiBase = ApiBase;
                }
            }
            return value;
        }
    }

    private static string ApiCacheKey(string path, string context = "") =>
        ApiBase + "\n" + AccountCacheScope() + "\n" + path + "\n" + context;

    private static Task<JsonElement?> CommandPlayerAsync(string token, CancellationToken ct, bool prioritizeCommand = false) =>
        GetAsync("me/player", token, ct, BackgroundReadMaxAge, prioritizeCommand: prioritizeCommand);

    private static async Task<JsonElement?> GetUncachedAsync(
        string path, string token, CancellationToken cancellationToken)
    {
        CheckApiAvailability();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            ApiBase + path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await SendSpotifyHttpAsync(request, "webApi", cancellationToken)
            .ConfigureAwait(false);
        _lastApiHttpStatus = (int)response.StatusCode;
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }
        string text = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        RecordRateLimit(response, text);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            throw new HttpRequestException(Explain(response.StatusCode, text), null, response.StatusCode);
        Ensure(response, text);
        if (text.Length == 0)
        {
            return null;
        }
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static async Task SendAsync(
        HttpMethod method,
        string path,
        string token,
        CancellationToken cancellationToken)
    {
        await SendAsync(method, path, token, null, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task SendAsync(
        HttpMethod method,
        string path,
        string token,
        string? body,
        CancellationToken cancellationToken,
        bool retryOnNotFound = true)
    {
        bool playback = path.StartsWith("me/player/", StringComparison.Ordinal);
        if (playback)
            path = AimAtLocalDevice(path);
        (HttpStatusCode status, string said) = await TrySendAsync(
                method, path, token, body, cancellationToken)
            .ConfigureAwait(false);
        if (Accepted(status))
        {
            return;
        }
        if (status != HttpStatusCode.NotFound || !playback || !retryOnNotFound)
        {
            throw new InvalidOperationException(Explain(status, said));
        }

        _localDeviceId = string.Empty;
        ApiReads.Invalidate(key => CachedApiPath(key) == "me/player/devices");
        await EnsureLocalPlayerAsync(token, cancellationToken,
            willPlay: path.Split('?')[0] == "me/player/play" && body != null).ConfigureAwait(false);
        string aimed = AimAtLocalDevice(path);
        (status, said) = await TrySendAsync(
                method, aimed, token, body, cancellationToken)
            .ConfigureAwait(false);
        if (Accepted(status))
        {
            return;
        }
        throw new InvalidOperationException(
            status == HttpStatusCode.NotFound
                ? "Spotify is open on this PC but has nothing to resume. Choose a playlist or track to play."
                : Explain(status, said));
    }

    private static bool Accepted(HttpStatusCode status)
    {
        return status is HttpStatusCode.OK
            or HttpStatusCode.NoContent
            or HttpStatusCode.Accepted
            or HttpStatusCode.Created;
    }

    /// <summary>
    /// Spotify explains its refusals in the body. Repeating "403" at someone
    /// tells them nothing; "Premium required" tells them everything.
    /// </summary>
    private static string Explain(HttpStatusCode status, string body)
    {
        string said = string.Empty;
        string reason = string.Empty;
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty(
                    "error",
                    out JsonElement error)
                && error.ValueKind == JsonValueKind.Object)
            {
                said = error.TryGetProperty("message", out JsonElement message)
                    ? message.GetString() ?? string.Empty
                    : string.Empty;
                reason = error.TryGetProperty("reason", out JsonElement why)
                    ? why.GetString() ?? string.Empty
                    : string.Empty;
            }
        }
        catch (JsonException)
        {
            said = string.Empty;
        }
        if (status == HttpStatusCode.Forbidden)
        {
            if (reason.Equals("PREMIUM_REQUIRED", StringComparison.OrdinalIgnoreCase)
                || said.Contains("Premium", StringComparison.OrdinalIgnoreCase))
            {
                return "Spotify only lets apps control playback on a Premium "
                    + "account. The keys that read what is playing still "
                    + "work.";
            }
            if (said.Contains("scope", StringComparison.OrdinalIgnoreCase)
                || said.Length == 0)
            {
                return "Spotify refused this (403). Connect Spotify again "
                    + "from the editor to grant the newer permissions"
                    + (said.Length > 0 ? ": " + said : ".");
            }
            return "Spotify refused this: " + said;
        }
        if (status == HttpStatusCode.TooManyRequests)
        {
            return "Spotify is rate limiting ScreenBridge. Wait a moment.";
        }
        return said.Length > 0
            ? $"Spotify replied {(int)status}: {said}"
            : $"Spotify replied {(int)status}.";
    }

    private static async Task<(HttpStatusCode Status, string Body)> TrySendAsync(
        HttpMethod method,
        string path,
        string token,
        string? body,
        CancellationToken cancellationToken)
    {
        CheckApiAvailability();
        using var request = new HttpRequestMessage(
            method,
            ApiBase + path);
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        if (body != null)
        {
            // Built here rather than passed in: an HttpContent can only be
            // sent once, so the retry against a named device needs its own.
            request.Content = new StringContent(
                body,
                Encoding.UTF8,
                "application/json");
        }
        using HttpResponseMessage response = await SendSpotifyHttpAsync(request, "webApi", cancellationToken)
            .ConfigureAwait(false);
        string said = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        RecordRateLimit(response, said);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new SpotifyRateLimitException(RateLimitRemaining, ApiLimit);
        if (Accepted(response.StatusCode)) InvalidateChangedResource(path);
        return (
            response.StatusCode,
            said);
    }

    private static void Ensure(HttpResponseMessage response, string body)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new SpotifyRateLimitException(RateLimitRemaining, ApiLimit);
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException(Explain(response.StatusCode, body), null, response.StatusCode);
        throw new InvalidOperationException(
            response.StatusCode == HttpStatusCode.NotFound
                ? "Spotify has no active player. Start playing on a device "
                    + "first."
                : Explain(response.StatusCode, body));
    }

    private static bool IsTransientReadFailure(Exception error) => error is SpotifyRateLimitException
        || error is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError }
        || error is TaskCanceledException;

    private static async Task RespondAsync(
        HttpListenerContext context,
        bool ok)
    {
        byte[] page = Encoding.UTF8.GetBytes(
            "<!doctype html><meta charset=\"utf-8\"><body "
            + "style=\"font-family:system-ui;background:#12171C;color:#F0F3F5;"
            + "display:grid;place-items:center;height:100vh\"><p>"
            + (ok
                ? "ScreenBridge is connected to Spotify. You can close this "
                    + "tab."
                : "Spotify did not grant access.")
            + "</p>");
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = page.Length;
        await context.Response.OutputStream
            .WriteAsync(page)
            .ConfigureAwait(false);
        context.Response.Close();
    }

    private static void OpenBrowser(string url)
    {
        using System.Diagnostics.Process? browser =
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true,
                });
        _ = browser;
    }

    private static string RandomText(int length)
    {
        const string alphabet =
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._~";
        byte[] bytes = RandomNumberGenerator.GetBytes(length);
        var text = new StringBuilder(length);
        foreach (byte value in bytes)
        {
            _ = text.Append(alphabet[value % alphabet.Length]);
        }
        return text.ToString();
    }
}

/// <summary>
/// Stores Spotify tokens in Windows Credential Manager.
/// </summary>
internal static class SpotifyStore
{
    /// <summary>
    /// Overridden by integration tests to keep the user's account untouched.
    /// </summary>
    internal static string TargetName { get; set; } =
        "ScreenBridge/VirtualDeck/Spotify";
    private const uint GenericCredential = 1;
    private const uint PersistLocalMachine = 2;

    internal static SpotifySettings Load() => LoadAt<SpotifySettings>(TargetName) ?? new SpotifySettings();

    /// <summary>
    /// Another login's tokens, in a credential of their own.
    /// </summary>
    /// <remarks>
    /// The account connection and the client-protocol pairing are two
    /// different logins with two different lifetimes: reconnecting one must
    /// not throw the other away, which sharing a single blob would do.
    /// </remarks>
    internal static T? LoadAt<T>(string target) where T : class
    {
        if (!CredRead(target, GenericCredential, 0, out nint pointer)
            || pointer == 0)
        {
            return null;
        }
        try
        {
            Credential credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlob == 0
                || credential.CredentialBlobSize == 0)
            {
                return null;
            }
            byte[] data = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, data, 0, data.Length);
            return JsonSerializer.Deserialize<T>(data);
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            _ = CredFree(pointer);
        }
    }

    internal static void Save(SpotifySettings settings) => SaveAt(TargetName, settings);

    internal static void SaveAt<T>(string target, T value)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value);
        nint blob = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, blob, data.Length);
            var credential = new Credential
            {
                Type = GenericCredential,
                TargetName = target,
                CredentialBlobSize = checked((uint)data.Length),
                CredentialBlob = blob,
                Persist = PersistLocalMachine,
                UserName = Environment.UserName,
            };
            if (!CredWrite(ref credential, 0))
            {
                throw new IOException(
                    "The Spotify tokens could not be stored.");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    /// <summary>Forget the account, so nothing half-valid is left behind.</summary>
    internal static void Clear() => ClearAt(TargetName);

    internal static void ClearAt(string target)
    {
        _ = CredDelete(target, GenericCredential, 0);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(
        string target,
        uint type,
        uint flags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(
        string target,
        uint type,
        uint flags,
        out nint credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll")]
    private static extern bool CredFree(nint buffer);
}
