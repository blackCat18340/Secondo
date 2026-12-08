using Secondo.Host.Input;
using Secondo.Protocol;

namespace Secondo.SpotifyCheck;

internal static partial class Program
{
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
                _trackPageFailure = fromButton ? 403 : 404;
                _trackPlaybackContext = fromButton ? TrackPlaylist : OtherTrackPlaylist;
                _trackCurrentId = "track1"; _selectionQueueCurrentId = "track1";
                _selectionQueue = ["track2", "track3"];
                SpotifyClient.NotifyPlaybackChanged();

                var key = ListKey(); key.Id = "history-" + origin;
                Seen.Clear();
                var first = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": an unlistable playlist shows no list rather than its queue",
                    first.TrackList is { Rows.Count: 0 }, Describe(first));
                Check(origin + ": and nothing asks for that queue",
                    !Seen.Any(path => path.Contains("/me/player/queue", StringComparison.Ordinal)),
                    string.Join(", ", Seen));

                _trackCurrentId = "track2"; _selectionQueueCurrentId = "track2";
                _selectionQueue = ["track3"];
                SpotifyClient.NotifyPlaybackChanged();
                var advanced = await SpotifyClient.ReadTrackListAsync(key, default);
                Check(origin + ": it stays empty as playback moves through the playlist",
                    advanced.TrackList is { Rows.Count: 0 }, Describe(advanced));
            }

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

            lagMedia.Reading = lagMedia.Reading! with { Title = "A newer song", ArtworkKey = "local:lag2" };
            SpotifyClient.NotifyPlaybackChanged();
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);

            await Task.Delay(700);
            Seen.Clear();
            _ = await SpotifyClient.ReadTrackListAsync(lagKey, default);
            Check("a player behind the session is re-read instead of held for the window",
                Seen.Count(path => path == "GET /v1/me/player") == 1,
                string.Join(", ", Seen));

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

    private static void EmbedPageChecks()
    {
        Console.WriteLine("-- a cover from the published oEmbed answer --");
        Check("a song's album cover is taken from its oEmbed answer",
            SpotifyClient.ParseOembedCover(
                """{"title":"Tangerine","thumbnail_url":"https://image-cdn-ak.spotifycdn.com/image/ab67616d","thumbnail_width":300}""")
                == "https://image-cdn-ak.spotifycdn.com/image/ab67616d");
        Check("an answer with no cover in it is no cover, not a broken link",
            SpotifyClient.ParseOembedCover("""{"title":"Tangerine"}""").Length == 0
            && SpotifyClient.ParseOembedCover("""{"thumbnail_url":"javascript:alert(1)"}""").Length == 0
            && SpotifyClient.ParseOembedCover("not json at all").Length == 0);
        Check("the published name and cover are read from the same answer",
            SpotifyClient.ParseOembedMetadata("""{"title":"  夜晚 · Focus  ","thumbnail_url":"https://i.scdn.co/image/cover"}""")
                is { Title: "夜晚 · Focus", Cover: "https://i.scdn.co/image/cover" });
        Check("a missing or malformed name never becomes a Spotify URI",
            SpotifyClient.ParseOembedMetadata("""{"title":null}""") is { Title.Length: 0 }
            && SpotifyClient.ParseOembedMetadata("""{"title":123}""") is { Title.Length: 0 }
            && SpotifyClient.ParseOembedMetadata("not json at all") == null);
    }

    private static string Describe(VirtualDeckState state) =>
        state.TrackList == null ? "(no list)"
            : state.TrackList.Rows.Count == 0 ? "(empty) " + state.TrackList.Message
            : string.Join(", ", state.TrackList.Rows.Select(row =>
                (row.Current ? "*" : "") + (row.Next ? ">" : "") + row.Uri[^6..] + "@" + row.Position));
}
