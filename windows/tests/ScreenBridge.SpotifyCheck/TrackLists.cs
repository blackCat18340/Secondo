using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static bool _trackListChanged;
    private static bool _trackListError;
    private const string TrackPlaylist = "spotify:playlist:37i9dQZF1DX0XUsuxWHRQd";
    private const string OtherTrackPlaylist = "spotify:playlist:37i9dQZF1DWZeKCadgRdKQ";
    private const string TrackAlbum = "spotify:album:1kCHru7uhxBUdzkm4gzRQc";
    private static string _trackPlaybackContext = TrackPlaylist;
    private static string _trackCurrentId = "track1";
    private static string _trackCurrentKind = "track";
    private static string _trackTitle = "Around the World";

    /// <summary>
    /// Spotify answers with a null item, not a missing one, when the active
    /// device has nothing loaded on it.
    /// </summary>
    private static bool _playerItemNull;

    private static string Track(string id, bool playable = true, bool owned = true) => JsonSerializer.Serialize(new
    { uri = "spotify:track:" + id, name = "Song " + id, artists = new[] { new { name = "Artist" } },
        is_playable = playable, album = new { uri = owned ? "spotify:album:" + id + "-album" : null,
            images = new[] { new { url = "https://i.scdn.co/image/test", width = 64 } } } });

    /// <summary>A simplified album track: no wrapper, no album, no cover.</summary>
    private static string Bare(string id) => JsonSerializer.Serialize(new
    { uri = "spotify:track:" + id, name = "Song " + id, artists = new[] { new { name = "Artist" } } });

    private static (int, string)? TrackListAnswer(string path)
    {
        if (_trackPageBody != null && path.StartsWith("/v1/playlists/", StringComparison.Ordinal)
            && path.Contains("/items?", StringComparison.Ordinal)) return (200, _trackPageBody);
        if (_duplicatePlaylistFixture && path.Contains("/playlists/", StringComparison.Ordinal) && path.Contains("/items?", StringComparison.Ordinal))
            return path.Contains("limit=1&", StringComparison.Ordinal)
                ? (200, "{\"items\":[{\"item\":" + Track(_trackListChanged ? "changed" : "track3") + "}],\"next\":null}")
                : (200, "{\"items\":[{\"item\":" + Track("track2") + "},{\"item\":" + Track("track3")
                    + "},{\"item\":" + Track("track3") + "}],\"next\":null}");
        if (_trackPageFailure != 0 && path.StartsWith("/v1/playlists/", StringComparison.Ordinal) && path.Contains("/items?", StringComparison.Ordinal))
            return (_trackPageFailure, "{\"error\":{\"message\":\"temporary page failure\"}}");
        if (path == "/v1/me/player/queue")
        {
            if (_queueReadFailure != 0)
                return (_queueReadFailure, "{\"error\":{\"message\":\"queue read failed\"}}");
            if (_selectionQueue != null)
                return (200, "{\"currently_playing\":" + Track(_selectionQueueCurrentId ?? _trackCurrentId) + ",\"queue\":["
                    + string.Join(',', _selectionQueue.Select(id => id.EndsWith("-noalbum", StringComparison.Ordinal)
                        ? Track(id[..^8], owned: false) : Track(id))) + "]}");
            return _trackListError ? (429, "{\"error\":{\"message\":\"rate limited\"}}")
                : (200, "{\"currently_playing\":" + Track("track1") + ",\"queue\":["
                    + Track("track2") + "," + Track("track2") + "," + Track("track3", owned: false) + "]}");
        }
        // An album's songs come back as the entries themselves, with no
        // wrapper and no album on them, so no cover either.
        if (path.StartsWith("/v1/albums/1kCHru7uhxBUdzkm4gzRQc/tracks?", StringComparison.Ordinal))
        {
            if (path.Contains("limit=1&", StringComparison.Ordinal))
                return (200, "{\"items\":[" + Bare("track3") + "],\"next\":null}");
            return (200, "{\"items\":[" + Bare("track2") + "," + Bare("track3") + "],\"next\":null}");
        }
        if (path.StartsWith("/v1/playlists/37i9dQZF1DWZeKCadgRdKQ/items?"))
            return (200, "{\"items\":[{\"item\":" + Track("track2") + "}],\"next\":null}");
        if (!path.StartsWith("/v1/playlists/37i9dQZF1DX0XUsuxWHRQd/items?")) return null;
        if (path.Contains("limit=1&")) return (200, "{\"items\":[{\"item\":" + Track(_trackListChanged ? "changed" : "track3") + "}],\"next\":null}");
        if (path.Contains("offset=0"))
            return (200, "{\"items\":[{\"item\":" + Track("track2") + "},{\"item\":null},{\"item\":" + Track("track3") + "}],\"next\":\"page2\"}");
        return (200, "{\"items\":[{\"item\":" + Track("track4", false) + "}],\"next\":null}");
    }

    private static VirtualDeckButton ListKey() => new()
    { Control = VirtualDeckButton.TrackListControl, Actions = [new() { Type = "spotify", Value = "trackList" }] };

    private static async Task TrackListChecksAsync()
    {
        Console.WriteLine("-- track lists --");
        _playing = true; _paused = false; _phoneActive = false; _localActive = true; _anyDevice = true;
        _trackPlaybackContext = "";
        VirtualDeckButton key = ListKey();
        Seen.Clear();
        VirtualDeckState list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("queue contains current and upcoming songs", list.TrackList?.Rows.Count == 4);
        Check("queue marks the actual current song", list.TrackList!.Rows[0] is { Current: true, Playing: true });
        Check("queue marks next song", list.TrackList.Rows[1].Next && !list.TrackList.Rows[2].Next);
        Check("duplicate songs have distinct row IDs", list.TrackList.Rows[1].Id != list.TrackList.Rows[2].Id);
        Check("cover address is supplied without an artwork network request", list.TrackList.Rows[0].ImageUrl == "https://i.scdn.co/image/test"
            && !Seen.Any(path => path.EndsWith("/image/test", StringComparison.Ordinal)));
        // A phone on USB alone cannot fetch the cover itself and asks the PC
        // for it, row by row: the answer carries it on every row that shares
        // it, for one download at most and no Web API call.
        Seen.Clear();
        VirtualDeckState covered = await SpotifyClient.SelectTrackAsync(key, "cover:" + list.TrackList.Rows[0].Id, default);
        Check("a cover a phone asks for comes back on every row that shares it",
            covered.TrackList!.Rows.Count == 4
            && covered.TrackList.Rows.Where(row => row.ImageUrl.Length > 0).All(row => row.ImageData.Length > 0)
            && Seen.Count(path => path.EndsWith("/image/test", StringComparison.Ordinal)) <= 1
            && !Seen.Any(path => path.Contains("/v1/", StringComparison.Ordinal)));
        Seen.Clear();
        bool rejected = false;
        try { await SpotifyClient.SelectTrackAsync(key, "spotify:track:arbitrary", default); }
        catch (InvalidOperationException) { rejected = true; }
        Check("unlisted track cannot be played", rejected && !Seen.Any(path => path.Contains("/me/player/play")));

        _trackPlaybackContext = TrackPlaylist;
        VirtualDeckButton playlist = ListKey();
        list = await SpotifyClient.ReadTrackListAsync(playlist, default);
        Check("playlist omits removed tracks without shifting offsets", list.TrackList!.Rows.Count == 2 && list.TrackList.Rows[1].Position == 2);
        Check("playlist exposes next page", list.TrackList.HasMore);
        Check("playlist does not mislabel ordered rows as shuffled next song", list.TrackList.Rows.All(row => !row.Next));
        string selected = list.TrackList.Rows[1].Id;
        list = await SpotifyClient.SelectTrackAsync(playlist, "more", default);
        Check("more appends rows instead of replacing previous page", list.TrackList!.Rows.Count == 3 && !list.TrackList.HasMore);
        Check("unavailable song is disabled", !list.TrackList.Rows[2].Enabled);
        _phoneActive = true; _localActive = false; Desktop.Running = false;
        Seen.Clear();
        await SpotifyClient.SelectTrackAsync(playlist, selected, default);
        using (JsonDocument sent = JsonDocument.Parse(_body))
        {
            Check("playlist keeps context", sent.RootElement.GetProperty("context_uri").GetString() == TrackPlaylist);
            Check("playlist selects its exact song independently of index changes", sent.RootElement.GetProperty("offset").GetProperty("uri").GetString() == "spotify:track:track3");
        }
        Check("playlist starts desktop Spotify when closed", Desktop.Running);
        Check("playlist directly targets PC without a destructive transfer", !Seen.Contains("PUT /v1/me/player") && Seen.Contains("PUT /v1/me/player/play?device_id=device-1"));
        _trackListChanged = true; Seen.Clear(); rejected = false;
        try { await SpotifyClient.SelectTrackAsync(playlist, selected, default); }
        catch (InvalidOperationException) { rejected = true; }
        Check("a changed playlist position cannot substitute a different song", !rejected && _trackCurrentId == "track3"
            && JsonDocument.Parse(_body).RootElement.GetProperty("offset").GetProperty("uri").GetString() == "spotify:track:track3");
        _trackListChanged = false;
        _trackPlaybackContext = TrackPlaylist;
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("another control follows the playing playlist including already loaded pages", list.TrackList is { Rows.Count: 3, HasMore: false });
        string oldRow = list.TrackList!.Rows[0].Id;
        string oldContext = list.TrackList.ContextId;
        _trackPlaybackContext = OtherTrackPlaylist;
        Seen.Clear(); rejected = false;
        try { await SpotifyClient.SelectTrackAsync(key, oldRow, default); }
        catch (InvalidOperationException) { rejected = true; }
        Check("a context change rejects a stale click before playback", rejected && !Seen.Any(path => path.Contains("/me/player/play")));
        Seen.Clear(); _trackCurrentId = "track2";
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("switching playlists loads the new playlist immediately", list.TrackList is { Rows.Count: 1, HasMore: false }
            && Seen.Contains("GET /v1/playlists/37i9dQZF1DWZeKCadgRdKQ/items?limit=50&offset=0"));
        Check("different contexts have distinct context and row IDs", list.TrackList!.ContextId != oldContext && list.TrackList.Rows[0].Id != oldRow);
        Check("automatic playlist marks current playback", list.TrackList.Rows[0] is { Current: true, Playing: true });
        key.Actions[0].Settings["source"] = "playlist";
        key.Actions[0].Settings["uri"] = TrackPlaylist;
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("old manual selection does not override current playback", list.TrackList is { Rows.Count: 1 });
        _playing = false;
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("an empty player observation preserves rows without claiming live playback", !list.StateKnown && list.TrackList is { Rows.Count: 1 });
        _playing = true; _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("returning to a playlist reuses its loaded pages", list.TrackList is { Rows.Count: 3, HasMore: false });
        _trackPlaybackContext = "";
        list = await SpotifyClient.ReadTrackListAsync(key, default);
        Check("playing without a playlist automatically shows the queue", list.TrackList is { Rows.Count: 4, HasMore: false });
        _phoneActive = true;
        list = await SpotifyClient.ReadTrackListAsync(ListKey(), default);
        Check("phone playback is not exposed as PC queue", list.TrackList is { Message: "idle", Rows.Count: 0 });
        _phoneActive = false; _trackListError = true;
        await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        list = await SpotifyClient.ReadTrackListAsync(ListKey(), default);
        Check("API rate limiting yields visible retry state instead of stopping session", list.TrackList is { Message: "rateLimited" } && list.TrackList.Error.Length > 0);
        _trackListError = false;
        Check("new options survive JSON round-trip", JsonSerializer.Deserialize<VirtualDeckButton>(JsonSerializer.Serialize(playlist))!.Control == VirtualDeckButton.TrackListControl);
        string wire = JsonSerializer.Serialize(list);
        Check("track list is an optional protocol field", wire.Contains("\"trackList\""));
        Check("internal playback URI is not sent in rows", !JsonSerializer.Serialize(new VirtualDeckTrackRow { Uri = "private-uri" }).Contains("private-uri"));
    }
}
