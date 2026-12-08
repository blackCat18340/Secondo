using System.Diagnostics;
using System.Text.Json;
using Secondo.Windows.Diagnostics;

namespace Secondo.Host.Input;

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
        int readBudget = TrackSelectionTimeout <= TimeSpan.FromMilliseconds(250) ? 1 : 3;
        int reads = 0;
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
                TimeSpan pause = TimeSpan.FromMilliseconds(reads switch { 1 => 250, 2 => 500, _ => 750 });
                Task delay = Task.Delay(pause < remaining ? pause : remaining, confirmationToken);
                if (session == null) await delay.ConfigureAwait(false);
                else await Task.WhenAny(session, delay).ConfigureAwait(false);
            }
            while (Stopwatch.GetElapsedTime(started) < TrackSelectionTimeout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }

        if (expectedLocalTrack.Length > 0)
        {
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
        RebindSelectedPlayback(reading);
        if (matches && reading!.Playing == pending.Snapshot.Playing)
        {
            Interlocked.CompareExchange(ref _selectedPlayback, null, pending);
            return null;
        }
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
