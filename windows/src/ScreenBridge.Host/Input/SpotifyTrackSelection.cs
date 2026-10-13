using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    private sealed record SelectedPlayback(SpotifySnapshot Snapshot, JsonElement Player, string PreviousTrack, long Expires);
    private static SelectedPlayback? _selectedPlayback;
    internal static TimeSpan TrackSelectionTimeout { get; set; } = TimeSpan.FromSeconds(3);

    private static async Task<SpotifySnapshot> ConfirmPlaybackAsync(string? expectedUri, string token,
        CancellationToken cancellationToken, string? expectedContext, bool expectedPlaying, string previousTrack,
        string expectedLocalTrack = "")
    {
        using var usage = SpotifyUsage.Observe("confirmation");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TrackSelectionTimeout);
        CancellationToken confirmationToken = deadline.Token;
        long started = Stopwatch.GetTimestamp();
        string observed = "no active track";
        using var localObservation = ObserveLocalChanges();
        // Three reads at 250 ms then 750 ms gave up after about a second,
        // so the three-second deadline was never reached. Measured on a
        // real account, Spotify needs up to about 1.2 s to report a song it
        // has already started -- the command succeeds and the confirmation
        // called it a failure, telling the listener to refresh a list that
        // was already right. Spread the reads across the deadline instead.
        // Back to three: the Windows session confirms the song far faster
        // than Spotify reports it, and it is checked when these run out, so
        // spending a further two reads and two seconds on every selection
        // bought nothing but the wait.
        int readBudget = TrackSelectionTimeout <= TimeSpan.FromMilliseconds(250) ? 1 : 3;
        int reads = 0;
        // The Windows session and Spotify's player are asked at the same
        // time and whichever answers first wins. The session is quicker --
        // measured about 0.3 s against a second a cloud read takes -- and it
        // costs no request, so a selection usually stops after one read
        // instead of three. Racing rather than ordering them means a session
        // that lags, or names a song nobody asked for, never delays the
        // answer the player is about to give.
        //
        // Only when the song asked for is known: a playlist press has to be
        // verified against the player, which is the only thing that names
        // the context it started.
        Task<bool>? session = expectedLocalTrack.Length > 0
            ? WaitForSelectionReadingAsync(previousTrack, expectedLocalTrack,
                TrackSelectionTimeout, true, confirmationToken)
            : null;
        try
        {
            do
            {
                reads++;
                JsonElement? player = await GetAsync("me/player", token, confirmationToken,
                    prioritizeCommand: reads == 1).ConfigureAwait(false);
                if (player is JsonElement state && state.TryGetProperty("item", out JsonElement item)
                    && item.ValueKind == JsonValueKind.Object)
                {
                    bool playing = state.TryGetProperty("is_playing", out JsonElement on) && on.ValueKind == JsonValueKind.True;
                    string actualUri = String(item, "uri");
                    observed = actualUri + (playing ? " (playing)" : " (paused)") + "; context=" + PlaybackContext(state);
                    // Spotify relinks tracks per market, so the same song
                    // can carry a different id inside a playlist than the
                    // one the row was built from. linked_from covers some of
                    // it; the rest is the same song by name and artist, and
                    // refusing those reported a failure for a song Spotify
                    // had already started.
                    bool matches = expectedUri == null || actualUri == expectedUri
                        || (item.TryGetProperty("linked_from", out JsonElement original)
                            && String(original, "uri") == expectedUri)
                        || (expectedLocalTrack.Length > 0
                            && Track(item) + "\n" + Artist(item) == expectedLocalTrack);
                    if (matches && playing == expectedPlaying
                        && (expectedContext == null || PlaybackContext(state) == expectedContext))
                    {
                        DateTimeOffset observedAt = DateTimeOffset.UtcNow;
                        lock (LocalTrackGate)
                        {
                            _webPlayer = state;
                            _webPlayerObservedAt = observedAt;
                            ApiReads.Store(ApiCacheKey("me/player", _metadataTrack), state, observedAt);
                        }
                        SpotifySnapshot snapshot = await SnapshotFromPlayerAsync(state, false, confirmationToken).ConfigureAwait(false);
                        _last = snapshot;
                        _localConfirmation = null;
                        Volatile.Write(ref _selectedPlayback, new(snapshot, state, previousTrack,
                            Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency));
                        LocalMedia.Invalidate();
                        DiagnosticLog.Debug(expectedUri == null ? "SpotifyContextConfirmed" : "SpotifyTrackSelectionConfirmed",
                            $"Spotify confirmed playback in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms ({reads} reads).");
                        return snapshot;
                    }
                }
                if (session is { IsCompletedSuccessfully: true, Result: true }) break;
                if (Stopwatch.GetElapsedTime(started) >= TrackSelectionTimeout) break;
                TimeSpan remaining = TrackSelectionTimeout - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) break;
                if (reads >= readBudget) break;
                // Three immediate reads can all observe the old song, so
                // they are spread out -- and cut short the moment the
                // session says the song is playing.
                TimeSpan pause = TimeSpan.FromMilliseconds(reads switch { 1 => 250, 2 => 500, _ => 750 });
                Task delay = Task.Delay(pause < remaining ? pause : remaining, confirmationToken);
                if (session == null) await delay.ConfigureAwait(false);
                else await Task.WhenAny(session, delay).ConfigureAwait(false);
            }
            while (Stopwatch.GetElapsedTime(started) < TrackSelectionTimeout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        // Spotify's player lags the song it has already started, and inside
        // a playlist it will not let us list the id it reports can be a
        // relinked copy that never matches the row. The Windows session has
        // no such lag: if it is playing the song that was asked for, the
        // command worked, and saying otherwise put an error in front of
        // someone whose song was playing. Nothing is assumed when the
        // session disagrees — that is still a failure.
        // Asking the session once, the instant the cloud reads run out, is
        // asking too early: the desktop publishes the song a moment after it
        // starts it. Measured on a real account with another machine
        // Spotify called the active device, the cloud never agreed at all
        // and the session agreed a few hundred milliseconds late -- so a
        // selection that was playing was reported as a failure. Give the
        // session the rest of a second before saying it did not work.
        // Nothing has read a snapshot yet in a process that has only shown
        // the list, and requiring one meant this never ran: the song was
        // playing, the session said so, and the answer was still an error.
        if (expectedLocalTrack.Length > 0)
        {
            // Never longer than the deadline it is already past.
            TimeSpan step = TimeSpan.FromMilliseconds(
                Math.Min(200, TrackSelectionTimeout.TotalMilliseconds / 5));
            for (int wait = 0; wait < 6; wait++)
            {
                if (await LocalMedia.ReadAsync(cancellationToken).ConfigureAwait(false) is { } reading
                    && SameSong(expectedLocalTrack, reading.Title + "\n" + reading.Artist))
                {
                    DiagnosticLog.Debug("SpotifyTrackSelectionConfirmedLocally",
                        $"The Windows session is playing the selected song after {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
                    return _last ?? LocalSnapshot(reading);
                }
                if (wait == 5) break;
                await Task.Delay(step, cancellationToken).ConfigureAwait(false);
                LocalMedia.Invalidate();
            }
        }
        DiagnosticLog.Warning("SpotifyPlaybackUnconfirmed",
            "Requested " + (expectedUri ?? expectedContext) + "; observed " + observed + ".");
        throw new InvalidOperationException(expectedUri != null
            ? "Spotify accepted the command but has not started the selected song. Refresh the track list and try again."
            : "Spotify accepted the command but has not confirmed the selected playlist. Try again.");
    }

    /// <summary>
    /// Whether the Windows session is reporting this song. The session names
    /// the leading performer where Spotify names all of them, so
    /// "Title\nTryhardninja" is the same song as
    /// "Title\nTryhardninja, Jordan LaCore".
    /// </summary>
    internal static bool SameSong(string song, string session) =>
        song == session
        || session.Length > 0 && song.StartsWith(session + ", ", StringComparison.Ordinal);

    private static async Task<bool> WaitForSelectionReadingAsync(string previousTrack, string expectedTrack,
        TimeSpan delay, bool allowNativeAcknowledgement, CancellationToken ct)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(delay);
        try
        {
            while (true)
            {
                long revision = PlaybackRevision;
                if (allowNativeAcknowledgement
                    && await LocalMedia.ReadAsync(wait.Token).ConfigureAwait(false) is { Title.Length: > 0 } reading)
                {
                    string identity = string.Join('\n', reading.Title, reading.Artist);
                    if (identity != previousTrack
                        && (expectedTrack.Length == 0 || SameSong(expectedTrack, identity)))
                        return true;
                }
                await WaitForPlaybackChangeAsync(revision, wait.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    private static SpotifySnapshot? ReconcileSelectedPlayback(SpotifyLocalReading? reading)
    {
        SelectedPlayback? pending = Volatile.Read(ref _selectedPlayback);
        if (pending == null) return null;
        bool matches = reading != null && reading.Title == pending.Snapshot.Title
            && (reading.Artist == pending.Snapshot.Artist || pending.Snapshot.Artist.StartsWith(reading.Artist + ", ", StringComparison.Ordinal));
        bool differentTrack = reading is { Title.Length: > 0 } && !matches
            && string.Join('\n', reading.Title, reading.Artist) != pending.PreviousTrack;
        if (Stopwatch.GetTimestamp() >= pending.Expires || differentTrack)
        {
            Interlocked.CompareExchange(ref _selectedPlayback, null, pending);
            return null;
        }
        // Native identity changes invalidate the metadata cache. Rebind the
        // already verified response instead of fetching it again per observer.
        RebindSelectedPlayback(reading);
        if (matches && reading!.Playing == pending.Snapshot.Playing)
        {
            Interlocked.CompareExchange(ref _selectedPlayback, null, pending);
            return null;
        }
        // The Web API has confirmed the actual new track. A lagging or
        // temporarily empty Windows media session must not restore the old
        // song, erase the cover or flash every playback control OFF.
        return pending.Snapshot with { Art = _last is { } last && last.TrackId == pending.Snapshot.TrackId
            ? last.Art : pending.Snapshot.Art };
    }

    private static void RebindSelectedPlayback(SpotifyLocalReading? reading)
    {
        SelectedPlayback? selected = Volatile.Read(ref _selectedPlayback);
        if (selected == null || Stopwatch.GetTimestamp() >= selected.Expires) return;
        if (reading is { Title.Length: > 0 } && reading.Title != selected.Snapshot.Title
            && string.Join('\n', reading.Title, reading.Artist) != selected.PreviousTrack) return;
        string key = ApiCacheKey("me/player", _metadataTrack);
        if (!ApiReads.TryRead(key, MetadataReadMaxAge, out JsonElement? cached)
            || cached == null || cached.Value.GetRawText() != selected.Player.GetRawText())
            ApiReads.Store(key, selected.Player, selected.Snapshot.ObservedAt ?? DateTimeOffset.UtcNow);
    }
}
