using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static int _queueReadFailure;
    private static bool _regenerateQueueOnContextPlay;
    private static string? _trackPageBody;

    private static async Task TrackListRegressionChecksAsync()
    {
        Console.WriteLine("-- playlist content retention and queue selection regression --");
        var oldMedia = SpotifyClient.LocalMedia;
        TimeSpan oldPlaylistAge = SpotifyClient.PlaylistReadMaxAge;
        TimeSpan oldPlayerAge = SpotifyClient.BackgroundReadMaxAge;
        TimeSpan oldRetryDelay = SpotifyClient.TransientReadRetryDelay;
        try
        {
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            SpotifyClient.TransientReadRetryDelay = TimeSpan.Zero;
            foreach (bool fromButton in new[] { true, false })
            {
                string origin = fromButton ? "deck button" : "Spotify app";
                int deniedStatus = fromButton ? 403 : 404;
                _playing = true; _paused = false; _phoneActive = false; _localActive = true; _anyDevice = true;
                _trackPageFailure = 0; _queueReadFailure = 0; _selectionQueue = null;
                _trackCurrentId = "track2"; _trackPlaybackContext = OtherTrackPlaylist;
                SpotifyClient.PlaylistReadMaxAge = oldPlaylistAge;
                await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
                if (fromButton)
                    await SpotifyClient.ExecuteAsync(Action("play", TrackPlaylist), default);
                else
                    _trackPlaybackContext = TrackPlaylist;

                var key = ListKey(); key.Id = "retention-" + origin;
                await SpotifyClient.ReadTrackListAsync(key, default);
                var initial = await SpotifyClient.ReadTrackListAsync(key, default, loadMore: true);
                string[] expectedRows = initial.TrackList!.Rows.Select(row => row.Id).ToArray();
                string selected = initial.TrackList.Rows.First(row => row.Uri == "spotify:track:track3").Id;
                Seen.Clear();
                await SpotifyClient.SelectTrackAsync(key, selected, default);
                var afterSelection = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": selecting a playlist song retains every loaded row and the selected highlight",
                    afterSelection.TrackList!.Rows.Select(row => row.Id).SequenceEqual(expectedRows)
                    && afterSelection.TrackList.Rows.Single(row => row.Current).Uri == "spotify:track:track3");

                SpotifyClient.PlaylistReadMaxAge = TimeSpan.Zero;
                _trackPageBody = "{\"items\":null}";
                var malformed = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": malformed success response cannot empty the playlist",
                    !malformed.StateKnown && malformed.TrackList!.Rows.Select(row => row.Id).SequenceEqual(expectedRows));
                _trackPageBody = null;
                _trackPageFailure = deniedStatus; _queueReadFailure = 503;
                Seen.Clear();
                var denied = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": denied refresh cannot erase a previously loaded playlist",
                    !denied.StateKnown && denied.Quality == "stale"
                    && denied.TrackList!.Rows.Select(row => row.Id).SequenceEqual(expectedRows));
                for (int i = 0; i < 4; i++) await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": denied refresh neither retries every poll nor turns known playlist rows into a queue",
                    Seen.Count(path => path.Contains("/items?", StringComparison.Ordinal)) == 1
                    && !Seen.Contains("GET /v1/me/player/queue"));

                // A failed switch retains the last displayed content as stale,
                // but must not let an old row restart the previous playlist.
                _trackPageFailure = 503; _queueReadFailure = 0;
                _trackPlaybackContext = OtherTrackPlaylist;
                var pending = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": failed new-context read retains old rows without claiming they are the new playlist",
                    !pending.StateKnown && pending.TrackList!.ContextId == initial.TrackList.ContextId
                    && pending.TrackList.Rows.Select(row => row.Id).SequenceEqual(expectedRows)
                    && pending.TrackList.Rows.All(row => !row.Enabled && !row.Current && !row.Playing));
                Seen.Clear();
                bool refused = false;
                try { await SpotifyClient.SelectTrackAsync(key, selected, default); }
                catch (InvalidOperationException) { refused = true; }
                Check(origin + ": retained old-context rows cannot change playback",
                    refused && !Seen.Any(path => path.StartsWith("PUT", StringComparison.Ordinal)));
                _trackPageFailure = 0; _trackCurrentId = "track2";
                var recovered = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": a valid new playlist replaces stale content immediately",
                    recovered.StateKnown && recovered.TrackList is { Rows.Count: 1 }
                    && recovered.TrackList.ContextId != initial.TrackList.ContextId
                    && recovered.TrackList.Rows[0].Uri == "spotify:track:track2");
                _trackPageBody = "{\"items\":[],\"next\":null}";
                var empty = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": an explicitly empty playlist does not keep removed songs",
                    empty.StateKnown && empty.TrackList is { Rows.Count: 0, Message: "empty" });
                _trackPageBody = null;

                // Cold denied playlist: these rows came from the queue, not
                // playlist items, even though player.context has a playlist URI.
                await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
                var priorQueueView = await SpotifyClient.ReadTrackListAsync(key, default);
                _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track2";
                _trackPageFailure = deniedStatus; _selectionQueue = ["track3", "track4"];
                _queueReadFailure = 503;
                var delayedQueue = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": a failed first queue read keeps the prior view visibly stale",
                    !delayedQueue.StateKnown && delayedQueue.TrackList!.ContextId == priorQueueView.TrackList!.ContextId
                    && delayedQueue.TrackList.Rows.Select(row => row.Id).SequenceEqual(priorQueueView.TrackList.Rows.Select(row => row.Id))
                    && delayedQueue.TrackList.Rows.All(row => !row.Enabled && !row.Playing));
                _queueReadFailure = 0;
                _regenerateQueueOnContextPlay = true;
                var queue = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": queue recovery publishes only the verified new context",
                    queue.StateKnown && queue.TrackList is { Rows.Count: 3 }
                    && queue.TrackList.ContextId != priorQueueView.TrackList!.ContextId);
                string[] queueRows = queue.TrackList!.Rows.Select(row => row.Id).ToArray();
                Seen.Clear(); _body = string.Empty; string? selectFailed = null;
                try { await SpotifyClient.SelectTrackAsync(key, queue.TrackList.Rows[1].Id, default); }
                catch (InvalidOperationException error) { selectFailed = error.Message; }
                Check(origin + ": a song in an unlistable playlist is started inside that playlist",
                    selectFailed == null
                    && _body.Contains("\"context_uri\":\"" + TrackPlaylist + "\"", StringComparison.Ordinal)
                    && _body.Contains("\"uri\":\"spotify:track:", StringComparison.Ordinal),
                    selectFailed ?? _body);
                Check(origin + ": selecting it sends no skip and no replacement queue",
                    !_body.Contains("\"uris\"", StringComparison.Ordinal)
                    && !Seen.Any(path => path.Contains("/me/player/next", StringComparison.Ordinal))
                    && !Seen.Any(path => path.Contains("/me/player/previous", StringComparison.Ordinal)), _body);
                _regenerateQueueOnContextPlay = false;
            }
        }
        finally
        {
            _queueReadFailure = 0; _regenerateQueueOnContextPlay = false; _trackPageBody = null;
            _trackPageFailure = 0; _selectionQueue = null;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            _playing = true; _paused = false; _phoneActive = false; _localActive = true;
            SpotifyClient.LocalMedia = oldMedia;
            SpotifyClient.PlaylistReadMaxAge = oldPlaylistAge;
            SpotifyClient.BackgroundReadMaxAge = oldPlayerAge;
            SpotifyClient.TransientReadRetryDelay = oldRetryDelay;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
