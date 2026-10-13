using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    /// <summary>
    /// What Tracks shows for a context Spotify will not list.
    /// </summary>
    /// <remarks>
    /// Spotify refuses to list its own editorial and algorithmic playlists
    /// over the Web API, so Tracks follows the playback queue instead. That
    /// queue is "now and next" and carries no history, and nothing in the
    /// API returns one: recently-played is a different, capped, lagging
    /// list, and the clients that do show a history are the player
    /// themselves, holding the queue locally.
    ///
    /// Keeping the songs already displayed and appending the ones still to
    /// come looked like a way around that, and it listed a looping song
    /// twice. The list says what the queue says. Played songs stay on
    /// screen the honest way instead: a playlist or album that Spotify will
    /// list is listed in full, played songs included.
    /// </remarks>
    private static async Task QueueHistoryChecksAsync()
    {
        Console.WriteLine("-- what Tracks shows for a context Spotify will not list --");
        var oldMedia = SpotifyClient.LocalMedia;
        TimeSpan oldPlayerAge = SpotifyClient.BackgroundReadMaxAge;
        try
        {
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            SpotifyClient.ApplyApiLimit(null);
            _playing = true; _paused = false; _phoneActive = false;
            _localActive = true; _anyDevice = true; _trackListError = false;
            _trackPageBody = null; _queueReadFailure = 0;

            foreach (bool fromButton in new[] { true, false })
            {
                string origin = fromButton ? "deck button" : "Spotify app";
                // A playlist Spotify will not enumerate: 403 when it is
                // someone else's, 404 when it is one of Spotify's own.
                _trackPageFailure = fromButton ? 403 : 404;
                _trackPlaybackContext = fromButton ? TrackPlaylist : OtherTrackPlaylist;
                _trackCurrentId = "track1"; _selectionQueueCurrentId = "track1";
                _selectionQueue = ["track2", "track3"];
                SpotifyClient.NotifyPlaybackChanged();

                var key = ListKey(); key.Id = "history-" + origin;
                var first = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": an unlistable playlist still shows its queue",
                    first.TrackList is { Rows.Count: 3 } && first.TrackList.Rows[0].Current,
                    Describe(first));

                _trackCurrentId = "track2"; _selectionQueueCurrentId = "track2";
                _selectionQueue = ["track3"];
                SpotifyClient.NotifyPlaybackChanged();
                var advanced = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": a song that scrolled past stays above the one playing",
                    advanced.TrackList!.Rows.Select(row => row.Uri).SequenceEqual(
                        ["spotify:track:track1", "spotify:track:track2", "spotify:track:track3"]),
                    Describe(advanced));
                Check(origin + ": the song that scrolled past is numbered below the one playing",
                    advanced.TrackList.Rows[0].Position < -1
                    && !advanced.TrackList.Rows[0].Current && !advanced.TrackList.Rows[0].Next,
                    Describe(advanced));
                Check(origin + ": exactly one row is current and it is the song playing",
                    advanced.TrackList.Rows.Count(row => row.Current) == 1
                    && advanced.TrackList.Rows.Single(row => row.Current).Uri == "spotify:track:track2",
                    Describe(advanced));

                // Still selectable: the offset names the track's URI, so the
                // playlist does not have to be listable for Spotify to find
                // the song inside it.
                _body = string.Empty; Seen.Clear();
                string? failed = null;
                try { await SpotifyClient.SelectTrackAsync(key, advanced.TrackList.Rows[^1].Id, default); }
                catch (InvalidOperationException error) { failed = error.Message; }
                Check(origin + ": a song in an unlistable playlist is started inside that playlist",
                    failed == null
                    && _body.Contains("\"context_uri\":\"" + _trackPlaybackContext + "\"", StringComparison.Ordinal)
                    && _body.Contains("\"uri\":\"spotify:track:track3\"", StringComparison.Ordinal),
                    failed ?? _body);
                Check(origin + ": starting it sends no bare track list and no skip",
                    !_body.Contains("\"uris\"", StringComparison.Ordinal)
                    && !Seen.Any(path => path.Contains("/me/player/next", StringComparison.Ordinal)), _body);
            }

            // Spotify's player lags the media session. The read taken the
            // moment the session changes still describes the previous
            // context, and holding that for the whole metadata window left
            // the list a context behind until something else forced a
            // correction.
            _trackPageFailure = 0; _selectionQueue = null; _selectionQueueCurrentId = null;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            _trackTitle = "Around the World";
            var lagMedia = new FakeLocalMedia
            {
                Reading = new(true, "Around the World", "Daft Punk", "local:lag",
                    0, TimeSpan.FromSeconds(200).Ticks, false, "off"),
            };
            SpotifyClient.LocalMedia = lagMedia;
            SpotifyClient.NotifyPlaybackChanged();
            var lagKey = ListKey(); lagKey.Id = "player-lag";
            var settled = await SpotifyClient.ReadTrackListAsync(lagKey, default);

            // The session has moved on; Spotify has not caught up yet.
            lagMedia.Reading = lagMedia.Reading! with { Title = "A newer song", ArtworkKey = "local:lag2" };
            SpotifyClient.NotifyPlaybackChanged();
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);

            // While they disagree the read is provisional, so the next poll
            // asks again instead of reusing it for the whole window.
            // Past the short window the disagreement is given, so the next
            // poll asks again rather than reusing it.
            await Task.Delay(700);
            Seen.Clear();
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);
            Check("a player behind the session is re-read instead of held for the window",
                Seen.Count(path => path == "GET /v1/me/player") == 1,
                string.Join(", ", Seen));

            // Once they agree the shared read is shared again.
            _trackTitle = "A newer song"; _trackCurrentId = "track2";
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);
            Seen.Clear();
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);
            Check("once they agree the context read is not repeated",
                !Seen.Any(path => path == "GET /v1/me/player"), string.Join(", ", Seen));
            _ = settled;
            _trackTitle = "Around the World";
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            SpotifyClient.NotifyPlaybackChanged();

            // A song can be behind the current one and still ahead of it:
            // short contexts loop, and Spotify re-queues.
            _trackPageFailure = 404; _trackPlaybackContext = TrackPlaylist;
            _trackCurrentId = "track1"; _selectionQueueCurrentId = "track1";
            _selectionQueue = ["track2"];
            SpotifyClient.NotifyPlaybackChanged();
            var loopKey = ListKey(); loopKey.Id = "looping-queue";
            await SpotifyClient.ReadTrackListAsync(loopKey, default);
            _trackCurrentId = "track2"; _selectionQueueCurrentId = "track2";
            _selectionQueue = ["track1"];
            SpotifyClient.NotifyPlaybackChanged();
            var looped = await SpotifyClient.ReadTrackListAsync(loopKey, default);
            // A short context comes round again, so the song just heard is
            // also the one coming next. Both are true, and each row says
            // which it is: only one can be the song playing, and a row that
            // has gone past is numbered below it.
            Check("a looping queue separates the play that happened from the one coming",
                looped.TrackList!.Rows.Count(row => row.Current) == 1
                && looped.TrackList.Rows.Count(row => row.Position < -1) >= 1
                && looped.TrackList.Rows.Select(row => row.Position).Distinct().Count()
                    == looped.TrackList.Rows.Count,
                Describe(looped));

            // An album is a context in exactly the way a playlist is, and its
            // songs are still readable — the 2024 restriction was on
            // Spotify's own playlists. Treating one as "no context" sent
            // Tracks to the playback queue, which after picking a single song
            // is one row that never changes.
            _trackPageFailure = 0; _selectionQueue = null; _selectionQueueCurrentId = null;
            _trackPlaybackContext = TrackAlbum; _trackCurrentId = "track3";
            SpotifyClient.NotifyPlaybackChanged();
            var albumKey = ListKey(); albumKey.Id = "album-context";
            Seen.Clear();
            var album = await SpotifyClient.ReadTrackListAsync(albumKey, default);
            Check("an album lists its own songs rather than collapsing to the queue",
                album.TrackList is { Rows.Count: > 1 }
                && Seen.Any(path => path.Contains("/albums/", StringComparison.Ordinal))
                && !Seen.Any(path => path.Contains("/me/player/queue", StringComparison.Ordinal)),
                Describe(album) + " | " + string.Join(", ", Seen));
            Check("an album's songs keep their position in the album",
                album.TrackList!.Rows[1].Position == 1, Describe(album));

            // This is how a song that has already played stays on screen and
            // stays clickable: a context Spotify will list is listed whole.
            _body = string.Empty;
            string? replayFailed = null;
            try { await SpotifyClient.SelectTrackAsync(albumKey, album.TrackList.Rows[0].Id, default); }
            catch (InvalidOperationException error) { replayFailed = error.Message; }
            Check("a song earlier in a listed context can be played again",
                replayFailed == null
                && _body.Contains("\"context_uri\":\"" + TrackAlbum + "\"", StringComparison.Ordinal)
                && !_body.Contains("\"uris\"", StringComparison.Ordinal),
                replayFailed ?? _body);
        }
        finally
        {
            _trackPageFailure = 0; _selectionQueue = null; _selectionQueueCurrentId = null;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            SpotifyClient.LocalMedia = oldMedia;
            SpotifyClient.BackgroundReadMaxAge = oldPlayerAge;
            SpotifyClient.NotifyPlaybackChanged();
        }
        EmbedPageChecks();
    }

    /// <summary>
    /// Reading a playlist off the page Spotify publishes for embedding it.
    /// </summary>
    /// <remarks>
    /// The page itself is checked live, against the account's own playlists
    /// Spotify refuses over the API. What is checked here is the part that
    /// has to be right whatever the page says: the whole list, in the
    /// playlist's order, numbered from the top, with the unplayable songs
    /// marked and anything that is not a song left out.
    /// </remarks>
    private static void EmbedPageChecks()
    {
        Console.WriteLine("-- a playlist read from its public page --");
        const string page = """
            <!DOCTYPE html><html><head><title>x</title></head><body>
            <script id="__NEXT_DATA__" type="application/json">
            {"props":{"pageProps":{"state":{"data":{"entity":{"name":"Someone else's list",
            "coverArt":{"sources":[{"url":"https://image-cdn.spotifycdn.com/image/small"},{"url":"https://image-cdn.spotifycdn.com/image/large"}]},
            "trackList":[
              {"uri":"spotify:track:aaa","uid":"1","title":"Tangerine","subtitle":"Glass Animals","duration":215000,"isPlayable":true},
              {"uri":"spotify:track:bbb","uid":"2","title":"Gooey","subtitle":"Glass Animals","duration":291000,"isPlayable":true},
              {"uri":"spotify:track:ccc","uid":"3","title":"Not here","subtitle":"Nobody","duration":0,"isPlayable":false},
              {"uri":"spotify:local:x","uid":"4","title":"A local file","subtitle":"","duration":1000},
              {"uri":"spotify:episode:ddd","uid":"5","title":"An episode","subtitle":"A show","duration":60000},
              {"uri":"spotify:track:eee","uid":"6","title":"Daddy's Little Monsters","subtitle":"Tryhardninja, Jordan LaCore","duration":200000}
            ]}}}}},"page":"/embed/playlist/[id]"}
            </script></body></html>
            """;
        var rows = SpotifyClient.ParseEmbedPage(page, "spotify:playlist:abc");
        Check("a published playlist gives every song it lists",
            rows is { Count: 5 }, rows == null ? "(nothing)" : rows.Count.ToString());
        if (rows is not { Count: 5 }) return;
        Check("the songs keep the playlist's order and are numbered from the top",
            rows.Select(row => row.Position).SequenceEqual([0, 1, 2, 3, 4])
            && rows[0].Title == "Tangerine" && rows[1].Title == "Gooey",
            string.Join(", ", rows.Select(row => row.Position + ":" + row.Title)));
        Check("a song's artist comes across with it",
            rows[0].Artist == "Glass Animals", rows[0].Artist);
        Check("a song Spotify will not play here is marked, not dropped",
            !rows[2].Enabled && rows[0].Enabled && rows[3].Enabled,
            string.Join(", ", rows.Select(row => row.Title + "=" + row.Enabled)));
        Check("what is not a song is left out, and an episode is one",
            rows.All(row => !row.Uri.StartsWith("spotify:local:", StringComparison.Ordinal))
            && rows[3].Uri == "spotify:episode:ddd",
            string.Join(", ", rows.Select(row => row.Uri)));
        Check("each row has an id of its own",
            rows.Select(row => row.Id).Distinct().Count() == 5 && rows.All(row => row.Id.Length > 0),
            string.Join(", ", rows.Select(row => row.Id)));
        // The page joins performers with a non-breaking space. The song
        // playing is matched by name and artist, so a row carrying a
        // different space is a row the green marker never lands on.
        Check("several performers are written the way the rest of Spotify writes them",
            rows[4].Artist == "Tryhardninja, Jordan LaCore", rows[4].Artist);
        // And the Windows session names only the first of them.
        Check("the song playing is recognised when the session names one performer",
            SpotifyClient.SameSong(rows[4].Artist, "Tryhardninja")
            && SpotifyClient.SameSong(rows[0].Artist, "Glass Animals")
            && !SpotifyClient.SameSong(rows[4].Artist, "Jordan LaCore"),
            rows[4].Artist);
        // The page has no cover for any song -- not even a wrong one -- so
        // the rows arrive bare and each song's own album cover is read
        // behind them. A row showing the playlist's picture instead would be
        // the wrong picture on every row.
        Check("the page itself carries no cover for any song",
            rows.All(row => row.ImageUrl.Length == 0),
            string.Join(", ", rows.Select(row => row.ImageUrl)));
        // Each song's own album cover comes from Spotify's public oEmbed
        // answer for that song: a few hundred bytes, no token, and no API
        // quota -- reading the same covers from /v1/tracks/{id} exhausted
        // the account's daily quota and produced none. The request is live;
        // what it answers is checked here.
        Check("a song's album cover is taken from its oEmbed answer",
            SpotifyClient.ParseOembedCover(
                """{"title":"Tangerine","thumbnail_url":"https://image-cdn-ak.spotifycdn.com/image/ab67616d","thumbnail_width":300}""")
                == "https://image-cdn-ak.spotifycdn.com/image/ab67616d");
        Check("an answer with no cover in it is no cover, not a broken link",
            SpotifyClient.ParseOembedCover("""{"title":"Tangerine"}""").Length == 0
            && SpotifyClient.ParseOembedCover("""{"thumbnail_url":"javascript:alert(1)"}""").Length == 0
            && SpotifyClient.ParseOembedCover("not json at all").Length == 0);
        Check("a page without the payload is no list at all, not an empty one",
            SpotifyClient.ParseEmbedPage("<html><body>nope</body></html>", "spotify:playlist:abc") == null,
            "parsed something");
    }

    private static string Describe(VirtualDeckState state) =>
        state.TrackList == null ? "(no list)"
            : state.TrackList.Rows.Count == 0 ? "(empty) " + state.TrackList.Message
            : string.Join(", ", state.TrackList.Rows.Select(row =>
                (row.Current ? "*" : "") + (row.Next ? ">" : "") + row.Uri[^6..] + "@" + row.Position));
}
