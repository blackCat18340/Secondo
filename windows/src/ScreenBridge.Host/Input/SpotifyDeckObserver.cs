using System.Collections.Concurrent;
using System.Text.Json;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    internal static async Task ObserveDeckAsync(IEnumerable<VirtualDeckButton> buttons,
        Func<VirtualDeckState, Task> publish, CancellationToken cancellationToken,
        Func<VirtualDeckButton, bool>? isVisible = null)
    {
        VirtualDeckButton[] keys = buttons.ToArray();
        if (keys.Length == 0) return;
        using var wake = new SemaphoreSlim(0, 1);
        using var publishGate = new SemaphoreSlim(1, 1);
        var states = new Dictionary<string, VirtualDeckState>();
        var sent = new Dictionary<string, string>();
        var sentRefresh = new Dictionary<string, int>();
        var playlistIds = keys.Where(VirtualDeckButtonSemantics.IsPlaylistKey).Select(key => key.Id).ToHashSet();
        var playlistConfirmedAt = new Dictionary<string, DateTimeOffset>();
        int refresh = 0;
        var loading = new ConcurrentDictionary<string, Task>();
        string track = "";
        string view = "";
        CancellationTokenSource? trackWork = null;
        static string Identity(SpotifySnapshot snapshot) =>
            string.Join('\n', snapshot.Title, snapshot.Artist, snapshot.ArtworkUrl);
        void Changed()
        {
            Interlocked.Increment(ref refresh);
            if (wake.CurrentCount == 0) try { wake.Release(); } catch (SemaphoreFullException) { }
        }
        async Task Send(VirtualDeckState state)
        {
            await publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (playlistIds.Contains(state.ButtonId))
                {
                    if (state.StateKnown && state.Quality == "confirmed")
                        playlistConfirmedAt[state.ButtonId] = DateTimeOffset.UtcNow;
                    else if (states.TryGetValue(state.ButtonId, out var lastPlaylist)
                        && playlistConfirmedAt.TryGetValue(state.ButtonId, out var confirmedAt)
                        && DateTimeOffset.UtcNow - confirmedAt < TimeSpan.FromSeconds(5))
                    {
                        state.Active = lastPlaylist.Active;
                        state.Quality = "stale";
                        state.ObservedAt = lastPlaylist.ObservedAt;
                    }
                }
                if (state.IconData.Length == 0 && states.TryGetValue(state.ButtonId, out var prior)
                    && prior.Title == state.Title && prior.Subtitle == state.Subtitle) state.IconData = prior.IconData;
                states[state.ButtonId] = state;
                string json = JsonSerializer.Serialize(state);
                int version = Volatile.Read(ref refresh);
                if (sent.GetValueOrDefault(state.ButtonId) == json && sentRefresh.GetValueOrDefault(state.ButtonId, -1) == version) return;
                await publish(state).ConfigureAwait(false);
                sent[state.ButtonId] = json;
                sentRefresh[state.ButtonId] = version;
            }
            finally { publishGate.Release(); }
        }
        async Task Artwork(VirtualDeckButton key, string expectedTrack, long revision, Func<Task<string>> read)
        {
            try
            {
                string art = await read().ConfigureAwait(false);
                if (art.Length == 0) return;
                await publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (revision != PlaybackRevision || expectedTrack.Length > 0 && expectedTrack != track) return;
                    // A playlist cover can arrive before the key has any
                    // state at all -- nothing is playing, so no snapshot was
                    // ever read -- and the cover is the playlist's either way.
                    if (!states.TryGetValue(key.Id, out var state))
                        states[key.Id] = state = new VirtualDeckState { ButtonId = key.Id, Enabled = true };
                    if (state.IconData == art) return;
                    state.IconData = art;
                    await publish(state).ConfigureAwait(false);
                    sent[key.Id] = JsonSerializer.Serialize(state);
                }
                finally { publishGate.Release(); }
            }
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        async Task Tracks(VirtualDeckButton key, long revision, CancellationToken ct)
        {
            try
            {
                // A read takes about a second, and the things that happen in
                // that second -- the command that prompted it, the song that
                // command started -- each move the revision. Throwing the
                // result away then left the list showing the press before
                // last, until some read happened to land in a quiet moment.
                // Read again instead of discarding and waiting.
                // A command still running will change what the list should
                // say, exactly like a revision that moved underneath it.
                // Giving up on either meant the press that caused it never
                // reached the screen, and the list only arrived when the
                // next press happened to land in a quiet moment -- which is
                // why a playlist key had to be pressed twice.
                _ = revision;
                for (int attempt = 0; attempt < 2 && !ct.IsCancellationRequested; attempt++)
                {
                    long before = PlaybackRevision;
                    var state = await ReadTrackListAsync(key, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return;
                    if (!PlaybackCommandInFlight && PlaybackRevision == before)
                    {
                        await Send(state).ConfigureAwait(false);
                        return;
                    }
                    // Reading again straight away only races the command
                    // that is still running, and each read is a request and
                    // about a second of waiting. Let it finish first.
                    for (int wait = 0; wait < 20 && PlaybackCommandInFlight
                        && !ct.IsCancellationRequested; wait++)
                        await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        async Task Metadata(VirtualDeckButton[] activeKeys, string expectedTrack, long revision, CancellationToken ct)
        {
            try
            {
                var snapshot = await ReadSnapshotAsync(ct, includeArtwork: false, requireApiMetadata: true,
                    requireVolume: activeKeys.Any(IsVolumeButton)).ConfigureAwait(false);
                if (snapshot == null || expectedTrack != Identity(snapshot)) return;
                foreach (VirtualDeckButton key in activeKeys.Where(key => ButtonOperation(key) == "play" || IsVolumeButton(key)))
                {
                    if (ct.IsCancellationRequested || expectedTrack != track || revision != PlaybackRevision || PlaybackCommandInFlight) return;
                    await Send(StateForButton(key, snapshot, false)).ConfigureAwait(false);
                }
                bool liked = false;
                bool savedKnown = false;
                if (activeKeys.Any(key => ButtonOperation(key) == "like") && snapshot.TrackId.Length > 0)
                {
                    try { liked = await IsSavedAsync(snapshot.TrackId, ct).ConfigureAwait(false); savedKnown = true; }
                    catch (Exception error) when (error is not OperationCanceledException) { }
                }
                foreach (VirtualDeckButton key in activeKeys.Where(key => key.Control != VirtualDeckButton.TrackListControl
                    && ButtonOperation(key) == "like"))
                {
                    if (ct.IsCancellationRequested || expectedTrack != track || revision != PlaybackRevision || PlaybackCommandInFlight) return;
                    VirtualDeckState state = StateForButton(key, snapshot, liked);
                    state.Source = "spotify-web-api";
                    state.StateKnown &= savedKnown;
                    await Send(state).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        PlaybackChanged += Changed;
        using var localObservation = SpotifyBroker.UseRemote ? null : ObserveLocalChanges();
        try
        {
            do
            {
                long revision = PlaybackRevision;
                try
                {
                    VirtualDeckButton[] activeKeys = keys.Where(key => isVisible?.Invoke(key) != false).ToArray();
                    string activeView = string.Join('\n', activeKeys.Select(key => key.Id));
                    bool changedView = view != activeView;
                    view = activeView;
                    if (activeKeys.Length == 0)
                    {
                        trackWork?.Cancel();
                        continue;
                    }
                    // Local transport feedback is independent of playlist,
                    // library and track-list network reads.
                    SpotifySnapshot? snapshot = await ReadSnapshotAsync(cancellationToken, includeArtwork: false).ConfigureAwait(false);
                    bool changedTrack = snapshot != null && track != Identity(snapshot);
                    if (trackWork == null || changedTrack || changedView || trackWork.IsCancellationRequested)
                    {
                        trackWork?.Cancel(); trackWork?.Dispose();
                        trackWork = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        if (snapshot != null) track = Identity(snapshot);
                    }
                    // Reading the snapshot takes about a second, and
                    // anything that happens in that second moves the
                    // revision: the press itself, the song it starts. The
                    // iteration then sends nothing at all -- not even the
                    // track list -- and waited out a whole poll before
                    // trying again, which is why a playlist key looked like
                    // it needed pressing twice. Go round again at once
                    // instead of sitting out the interval.
                    if (snapshot != null && revision != PlaybackRevision && !PlaybackCommandInFlight
                        && wake.CurrentCount == 0)
                        try { wake.Release(); } catch (SemaphoreFullException) { }
                    // A playlist key's cover belongs to the playlist, not to
                    // the player. It used to be read inside the branch that
                    // needs a snapshot, so with Spotify idle -- no snapshot
                    // at all -- every playlist key sat there as a grey list
                    // glyph until something started playing.
                    foreach (VirtualDeckButton key in activeKeys.Where(key => ButtonOperation(key) == "play"))
                    {
                        if (key.Actions.FirstOrDefault(action => action.Type.Equals("spotify",
                            StringComparison.OrdinalIgnoreCase)) is not { } play) continue;
                        if (loading.TryGetValue(key.Id, out Task? cover) && !cover.IsCompleted) continue;
                        loading[key.Id] = Artwork(key, "", PlaybackRevision,
                            () => CoverAsync(play.GetSetting("uri"), cancellationToken));
                    }
                    if (snapshot != null && revision == PlaybackRevision && !PlaybackCommandInFlight)
                    {
                        foreach (VirtualDeckButton key in activeKeys.Where(key => key.Control != VirtualDeckButton.TrackListControl))
                        {
                            if (revision != PlaybackRevision || PlaybackCommandInFlight) break;
                            string operation = ButtonOperation(key);
                            if (operation != "like") await Send(StateForButton(key, snapshot, false)).ConfigureAwait(false);
                            string artKey = key.Id + snapshot.ArtworkUrl;
                            if (operation == "nowplaying" && snapshot.Art.Length == 0 && snapshot.ArtworkUrl.Length > 0
                                && (!loading.TryGetValue(artKey, out var pending) || pending.IsCompleted))
                                loading[artKey] = Artwork(key, track, revision,
                                    () => ReadArtworkAsync(snapshot.ArtworkUrl, cancellationToken));
                        }
                        if (activeKeys.Any(key => ButtonOperation(key) is "play" or "like" || IsVolumeButton(key))
                            && (changedTrack || changedView || !loading.TryGetValue(":metadata", out var metadata) || metadata.IsCompleted))
                            loading[":metadata"] = Metadata(activeKeys, track, revision, trackWork.Token);
                    }
                    if (revision == PlaybackRevision && !PlaybackCommandInFlight)
                    {
                        foreach (VirtualDeckButton key in activeKeys.Where(key => key.Control == VirtualDeckButton.TrackListControl))
                        {
                            string listKey = key.Id + ":tracks";
                            if (changedTrack || changedView || !loading.TryGetValue(listKey, out var pending) || pending.IsCompleted)
                                loading[listKey] = Tracks(key, revision, trackWork.Token);
                        }
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException) { }
            }
            while (await wake.WaitAsync(PollInterval, cancellationToken)
                .ConfigureAwait(false) || !cancellationToken.IsCancellationRequested);
        }
        finally
        {
            PlaybackChanged -= Changed;
            trackWork?.Cancel(); trackWork?.Dispose();
            try { await Task.WhenAll(loading.Values).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        }
    }
}
