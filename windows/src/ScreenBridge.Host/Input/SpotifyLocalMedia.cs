using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal sealed record SpotifyLocalReading(bool Playing, string Title, string Artist, string ArtworkKey,
    long PositionTicks, long DurationTicks, bool? Shuffle, string? RepeatMode,
    bool CanSeek = true, bool CanNext = true, bool CanPrevious = true, bool CanPlay = true,
    bool CanPause = true, bool CanShuffle = true, bool CanRepeat = true, string Source = "Spotify.exe")
{
    public DateTimeOffset ObservedAt { get; init; } = DateTimeOffset.UtcNow;
}

internal interface ISpotifyLocalMedia
{
    Task<SpotifyLocalReading?> ReadAsync(CancellationToken cancellationToken);
    Task<bool> ExecuteAsync(int operation, long argument, CancellationToken cancellationToken);
    Task<string> ArtworkAsync(string key, CancellationToken cancellationToken);

    /// <summary>Throws away the last reading, so the next read is a real one.</summary>
    void Invalidate();

    // Implementations without notifications keep the existing local backstop.
    Task WaitForChangeAsync(CancellationToken cancellationToken) =>
        Task.Delay(Timeout.Infinite, cancellationToken);
}

/// <summary>SDK-backed GSMTC bridge, targeting Spotify only; never sends global media keys.</summary>
internal sealed class SpotifyLocalMedia : ISpotifyLocalMedia
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _artToken = "", _nativeArtKey = "", _art = "";
    private bool _unavailable, _unwatched;
    private SpotifyLocalReading? _cached;
    private long _readAt;
    private ulong _revision;
    private ulong _eventRevision;

    /// <summary>
    /// How many times the Windows media session has actually been read, as
    /// opposed to answered from the last reading. Reported so the saving can
    /// be measured rather than asserted.
    /// </summary>
    internal static long NativeReads;

    /// <summary>
    /// How long to trust the session's own change reporting before reading it
    /// anyway. The handlers cover every field that matters, so this is only a
    /// backstop against one going quiet.
    /// </summary>
    private static readonly TimeSpan WatchedFloor = TimeSpan.FromSeconds(10);

    public async Task<SpotifyLocalReading?> ReadAsync(CancellationToken ct)
    {
        if (_unavailable) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Reusable() is { } reused) return reused;
            // Read the counter before the session, so a change that lands
            // during the read is not mistaken for one already accounted for.
            ulong revision = Revision();
            _cached = await Task.Run(() =>
            {
                Interlocked.Increment(ref NativeReads);
                int result = ScreenBridgeSpotifyRead(out NativeReading data);
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                if (result != 0) return null;
                string token = "local:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ArtworkKey)));
                if (token != _artToken) { _artToken = token; _nativeArtKey = data.ArtworkKey; _art = ""; }
                return new SpotifyLocalReading(data.Playing != 0, data.Title, data.Artist, token,
                    data.PositionTicks, data.DurationTicks,
                    data.ShuffleKnown != 0 ? data.Shuffle != 0 : null,
                    data.RepeatKnown != 0 ? data.RepeatMode switch { 1 => "context", 2 => "track", _ => "off" } : null,
                    data.CanSeek != 0, data.CanNext != 0, data.CanPrevious != 0, data.CanPlay != 0, data.CanPause != 0,
                    data.CanShuffle != 0, data.CanRepeat != 0, data.Source);
            }, ct).ConfigureAwait(false);
            _readAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _revision = revision;
            return _cached;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or COMException)
        {
            _unavailable = error is DllNotFoundException or EntryPointNotFoundException;
            DiagnosticLog.Warning("SpotifyLocalMediaUnavailable", $"Windows Spotify media session unavailable: 0x{error.HResult:X8} ({error.GetType().Name}).");
            return null;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// The last reading, with its position moved on, when the session has
    /// reported nothing since it was taken. Null asks for a real read.
    /// </summary>
    /// <remarks>
    /// Reading the session is two WinRT round trips and a COM apartment, once
    /// a second, for an answer that only changes when a track ends or someone
    /// presses something. The session reports both, so the usual answer is
    /// the one already in hand with the clock applied to the position.
    /// </remarks>
    private SpotifyLocalReading? Reusable()
    {
        if (_cached is not { } reading || _readAt == 0) return null;
        TimeSpan age = System.Diagnostics.Stopwatch.GetElapsedTime(_readAt);
        if (age >= TimeSpan.FromMilliseconds(100))
        {
            if (age >= WatchedFloor) return null;
            ulong revision = Revision();
            if (revision == 0 || revision != _revision) return null;
        }
        return Advance(reading, age);
    }

    /// <summary>
    /// A reading as it stands <paramref name="age"/> later. Null once the
    /// position would run past the end, because by then the track has changed
    /// and the report has not arrived yet.
    /// </summary>
    internal static SpotifyLocalReading? Advance(SpotifyLocalReading reading, TimeSpan age)
    {
        if (!reading.Playing || reading.DurationTicks <= 0) return reading;
        long position = reading.PositionTicks + age.Ticks;
        return position >= reading.DurationTicks ? null : reading with { PositionTicks = position };
    }

    private ulong Revision()
    {
        if (_unwatched) return 0;
        try
        {
            if (ScreenBridgeSpotifyRevision(out ulong value) == 0) return value;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            _unwatched = true;
        }
        return 0;
    }

    public async Task WaitForChangeAsync(CancellationToken ct)
    {
        if (_unwatched) { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); return; }
        try
        {
            await Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    int result = ScreenBridgeSpotifyWaitForChange(_eventRevision, out ulong current);
                    if (result < 0) Marshal.ThrowExceptionForHR(result);
                    if (current != _eventRevision)
                    { _eventRevision = current; ct.ThrowIfCancellationRequested(); return; }
                }
                ct.ThrowIfCancellationRequested();
            }, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            _unwatched = true;
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Forgets the last reading. The session reports what it notices by
    /// itself, but a command ScreenBridge sent through the Web API -- play
    /// this playlist, play this row -- changes the track without the report
    /// having arrived yet, and until it does the reading in hand describes
    /// the previous track. Everything derived from it is then wrong about
    /// the thing the person just pressed.
    /// </summary>
    public void Invalidate() => _readAt = 0;

    /// <summary>The media session's change counter, for the probes.</summary>
    internal static ulong CurrentRevision()
    {
        try { return ScreenBridgeSpotifyRevision(out ulong value) == 0 ? value : 0; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    public async Task<bool> ExecuteAsync(int operation, long argument, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _readAt = 0;
            int result = await Task.Run(() => ScreenBridgeSpotifyExecute(operation, argument), ct).ConfigureAwait(false);
            if (result < 0) Marshal.ThrowExceptionForHR(result);
            return result == 0;
        }
        finally { _gate.Release(); }
    }

    public async Task<string> ArtworkAsync(string key, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (key != _artToken) return "";
            if (_art.Length > 0) return _art;
            return _art = await Task.Run(() =>
            {
                int result = ScreenBridgeSpotifyArtwork(_nativeArtKey, out nint bytes, out int length);
                try
                {
                    if (result != 0 || bytes == 0 || length <= 0 || length > 2 * 1024 * 1024) return "";
                    var buffer = new byte[length]; Marshal.Copy(bytes, buffer, 0, length);
                    return Convert.ToBase64String(buffer);
                }
                finally { if (bytes != 0) Marshal.FreeCoTaskMem(bytes); }
            }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeReading
    {
        public int Playing, ShuffleKnown, Shuffle, RepeatKnown, RepeatMode;
        public int CanSeek, CanNext, CanPrevious, CanPlay, CanPause, CanShuffle, CanRepeat;
        public long PositionTicks, DurationTicks;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Title;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Artist;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1100)] public string ArtworkKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Source;
    }

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyRead(out NativeReading reading);
    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyExecute(int operation, long argument);
    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyRevision(out ulong revision);
    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyWaitForChange(ulong previous, out ulong revision);
    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ScreenBridgeSpotifyArtwork(string key, out nint bytes, out int length);
}

internal static partial class SpotifyClient
{
    internal static ISpotifyLocalMedia LocalMedia { get; set; } = new SpotifyLocalMedia();
    private static System.Text.Json.JsonElement? _webPlayer;
    private static DateTimeOffset? _webPlayerObservedAt;
    private sealed record LocalConfirmation(string ArtworkKey, DateTimeOffset Until,
        bool? Playing = null, double? Progress = null, bool? Shuffle = null, string? Repeat = null);
    private static LocalConfirmation? _localConfirmation;
    private static readonly object LocalTrackGate = new();
    private static bool _metadataPlaying;
    private static long _playerStartupUntil;
    private static bool PlayerStarting => Stopwatch.GetTimestamp() < Volatile.Read(ref _playerStartupUntil);

    private static void ObserveLocalTrack(SpotifyLocalReading? reading)
    {
        if (reading == null || string.IsNullOrWhiteSpace(reading.Title))
        {
            lock (LocalTrackGate) _metadataPlaying = false;
            return;
        }
        // Songs can share a cover; use the track's text as well as its artwork.
        string identity = string.Join('\n', reading.Title, reading.Artist, reading.ArtworkKey);
        lock (LocalTrackGate)
        {
            bool changedTrack = _metadataTrack != identity;
            // The native session can start before Spotify's player endpoint
            // catches up. Retry its provisional empty answer briefly, rather
            // than holding it for the normal 30-second idle cache window.
            if (reading.Playing && (!_metadataPlaying || changedTrack))
                Volatile.Write(ref _playerStartupUntil, Stopwatch.GetTimestamp() + 8 * Stopwatch.Frequency);
            else if (!reading.Playing) Volatile.Write(ref _playerStartupUntil, 0);
            _metadataPlaying = reading.Playing;
            if (!changedTrack) return;
            _metadataTrack = identity;
            InvalidatePlaybackReads(includeQueue: true);
            RebindSelectedPlayback(reading);
        }
    }

    private static SpotifySnapshot LocalSnapshot(SpotifyLocalReading reading)
    {
        // Spotify answers with a null item, not a missing one, whenever the
        // active device has nothing loaded on it. Reading a name out of that
        // throws, and the throw came up through the whole read -- taking
        // down whatever action was running, sometimes before its play
        // command had been sent.
        bool match = _webPlayer is { } web && web.TryGetProperty("item", out var item)
            && item.ValueKind == System.Text.Json.JsonValueKind.Object
            && Track(item) == reading.Title && Artist(item) == reading.Artist;
        var prior = _last;
        bool same = prior?.ArtworkUrl == reading.ArtworkKey;
        bool sameSong = prior != null && SameSong(prior.Title + "\n" + prior.Artist,
            reading.Title + "\n" + reading.Artist);
        string context = _webPlayer is { } contextPlayer && !NothingLoaded(contextPlayer)
            ? PlaybackContext(contextPlayer) : same || sameSong ? prior!.Context : "";
        bool webFresh = match && RateLimitRemaining == TimeSpan.Zero && _webPlayerObservedAt is { } received
            && DateTimeOffset.UtcNow - received <= MetadataReadMaxAge;
        double progress = reading.DurationTicks > 0
            ? Math.Clamp(reading.PositionTicks / (double)reading.DurationTicks, 0, 1) : -1;
        string repeat = ReconcileRepeat(reading.RepeatMode ?? (webFresh ? String(_webPlayer!.Value, "repeat_state")
            : same ? prior!.RepeatMode : "off"));
        bool shuffleKnown = reading.Shuffle.HasValue || webFresh
            && _webPlayer!.Value.TryGetProperty("shuffle_state", out var cloudShuffle)
            && cloudShuffle.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False;
        bool shuffle = reading.Shuffle ?? (webFresh && _webPlayer!.Value.TryGetProperty("shuffle_state", out var cloudShuffleValue)
            ? cloudShuffleValue.ValueKind == System.Text.Json.JsonValueKind.True : same && prior!.Shuffle);
        var snapshot = new SpotifySnapshot(reading.Playing, reading.Title, reading.Artist, same ? prior!.Art : "", progress,
            shuffle, repeat != "off",
            match ? String(_webPlayer!.Value.GetProperty("item"), "id") : reading.ArtworkKey,
            // Which playlist is running belongs to the player, not to the
            // track, so it does not stop being true because the media
            // session has not caught up with the title yet. Requiring a
            // title match left a freshly pressed playlist key reading as
            // "not this playlist" for as long as the two disagreed -- which
            // is the one moment someone is watching it -- and left the track
            // list falling back to the queue, where picking a row plays a
            // bare list of URIs and clears the context for real.
            context, repeat,
            -1, reading.ArtworkKey,
            shuffleKnown, reading.RepeatMode != null || webFresh && String(_webPlayer!.Value, "repeat_state").Length > 0,
            Source: "windows-media-session", ObservedAt: reading.ObservedAt,
            Quality: CloudConfirmationPending ? "pending" : "confirmed", ContextKnown: webFresh);
        if (_localConfirmation is { } pending && pending.ArtworkKey == reading.ArtworkKey && pending.Until > DateTimeOffset.UtcNow)
        {
            // Once Windows acknowledges a field, stop overriding it: a
            // subsequent external action must not wait for the grace period.
            if (pending.Playing == reading.Playing) pending = pending with { Playing = null };
            if (pending.Shuffle == reading.Shuffle) pending = pending with { Shuffle = null };
            if (pending.Repeat == reading.RepeatMode) pending = pending with { Repeat = null };
            if (pending.Progress is { } target && Math.Abs(progress - target) <= .015) pending = pending with { Progress = null };
            _localConfirmation = pending.Playing == null && pending.Shuffle == null && pending.Repeat == null && pending.Progress == null
                ? null : pending;
            if (_localConfirmation != null) snapshot = snapshot with { Quality = "pending" };
            if (pending.Playing is { } playing) snapshot = snapshot with { Playing = playing };
            if (pending.Progress is { } position && Math.Abs(progress - position) > .015) snapshot = snapshot with { Progress = position };
            if (pending.Shuffle is { } shuffled) snapshot = snapshot with { Shuffle = shuffled };
            if (pending.Repeat is { } mode) snapshot = snapshot with { RepeatMode = mode, Repeat = mode != "off" };
        }
        return ReconcileVolume(ReconcileSeek(snapshot));
    }

    private static async Task<SpotifySnapshot?> ReadLocalSnapshotAsync(CancellationToken ct)
    {
        var reading = await LocalMedia.ReadAsync(ct).ConfigureAwait(false);
        ObserveLocalTrack(reading);
        // An empty reading is a native handoff only if the command actually
        // had a Windows track. A cloud-only player must still honor an
        // explicitly invalidated API read instead of rebinding its old cache.
        if ((reading != null || Volatile.Read(ref _selectedPlayback)?.PreviousTrack.Length > 0)
            && ReconcileSelectedPlayback(reading) is { } confirmed) return ReconcileVolume(confirmed);
        return reading == null || string.IsNullOrWhiteSpace(reading.Title) ? null : LocalSnapshot(reading);
    }

    private static async Task<VirtualDeckState?> TryExecuteLocalAsync(VirtualDeckAction action, CancellationToken ct)
    {
        string operation = action.GetSetting("operation", action.Value).Trim().ToLowerInvariant();
        if (operation is not ("playpause" or "nowplaying" or "next" or "previous" or "seek" or "seekforward" or "seekback" or "shuffle" or "repeat" or "")) return null;
        if (!DesktopApp.IsRunning)
        {
            StartLocalPlayer();
            DateTimeOffset until = DateTimeOffset.UtcNow + StartupTimeout;
            while (DateTimeOffset.UtcNow < until)
            {
                if (await LocalMedia.ReadAsync(ct).ConfigureAwait(false) != null) break;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
        var reading = await LocalMedia.ReadAsync(ct).ConfigureAwait(false);
        if (reading == null) return null;
        SpotifySnapshot before = LocalSnapshot(reading), after = before;
        int command;
        long argument = 0;
        bool? playing = null, shuffle = null;
        double? progress = null;
        string? repeat = null;
        switch (operation)
        {
            case "next": if (!reading.CanNext) return null; command = 3; break;
            case "previous":
                if (reading.PositionTicks > TimeSpan.FromSeconds(3).Ticks && reading.CanSeek)
                { command = 5; progress = 0; after = after with { Progress = 0 }; }
                else { if (!reading.CanPrevious) return null; command = 4; }
                break;
            case "shuffle":
                if (!reading.CanShuffle || reading.Shuffle == null) return null;
                command = 6; shuffle = !before.Shuffle; argument = shuffle.Value ? 1 : 0;
                after = after with { Shuffle = shuffle.Value }; break;
            case "repeat":
                if (!reading.CanRepeat || reading.RepeatMode == null) return null;
                command = 7; repeat = before.RepeatMode switch { "context" => "track", "track" => "off", _ => "context" };
                argument = repeat switch { "context" => 1, "track" => 2, _ => 0 };
                after = after with { Repeat = repeat != "off", RepeatMode = repeat }; break;
            case "seek": case "seekforward": case "seekback":
                if (!reading.CanSeek || reading.DurationTicks <= 0) return null;
                command = 5;
                if (operation == "seek")
                {
                    if (!double.TryParse(action.GetSetting("level", action.GetSetting("value")), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out double percent)) return null;
                    argument = (long)(reading.DurationTicks * Math.Clamp(percent / 100d, 0, 1));
                }
                else
                {
                    int seconds = int.TryParse(action.GetSetting("seconds", "15"), out int step) ? Math.Clamp(step, 1, 600) : 15;
                    argument = reading.PositionTicks + TimeSpan.FromSeconds(operation == "seekback" ? -seconds : seconds).Ticks;
                }
                argument = Math.Clamp(argument, 0, Math.Max(0, reading.DurationTicks - TimeSpan.FromSeconds(1).Ticks));
                progress = argument / (double)reading.DurationTicks;
                after = after with { Progress = progress.Value }; break;
            default:
                playing = !before.Playing;
                if (playing.Value ? !reading.CanPlay : !reading.CanPause) return null;
                command = playing.Value ? 1 : 2; after = after with { Playing = playing.Value }; break;
        }
        if (!await LocalMedia.ExecuteAsync(command, argument, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The Spotify desktop app did not accept the local media command.");
        _localConfirmation = new(reading.ArtworkKey, DateTimeOffset.UtcNow.AddSeconds(2), playing, progress, shuffle, repeat);
        Interlocked.Exchange(ref _selectedPlayback, null);
        if (playing != null || progress != null || shuffle != null || repeat != null)
            after = after with { Quality = "pending" };
        _last = after;
        var state = StateForButton(new VirtualDeckButton { Action = "spotify", Value = operation, Actions = [action] }, after, false);
        if (progress.HasValue) state.Progress = progress.Value;
        return state;
    }
}
