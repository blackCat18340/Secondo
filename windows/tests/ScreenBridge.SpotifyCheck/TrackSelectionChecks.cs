using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static List<string>? _selectionQueue;
    private static string? _selectionQueueCurrentId;
    private static int _selectionNullReads;
    private static bool _selectionNoOp;
    private static int _selectionNullAfterWrite;
    private static TimeSpan? _selectionReadDelayAfterWrite;
    private static bool _syncNativeFixture;

    private static void ApplyTrackSelectionWrite(string method, string path)
    {
        if (method != "PUT" || !path.StartsWith("/v1/me/player/play", StringComparison.Ordinal)) return;
        _selectionNullReads = _selectionNullAfterWrite;
        if (_selectionReadDelayAfterWrite is TimeSpan delay) _readDelay = delay;
        if (_selectionNoOp) return;
        _localActive = true;
        _phoneActive = false;
        if (_body.Length == 0) { _paused = false; return; }
        using var data = JsonDocument.Parse(_body);
        JsonElement root = data.RootElement;
        _playing = true;
        if (!root.TryGetProperty("offset", out JsonElement offset))
        {
            _paused = false;
            if (root.TryGetProperty("context_uri", out JsonElement context))
            {
                _trackPlaybackContext = context.GetString()!;
                _trackCurrentKind = "track";
                if (_syncNativeFixture) _trackCurrentId = "track2";
                SynchronizeNativeFixture();
            }
            else if (root.TryGetProperty("uris", out JsonElement uris))
            {
                string[] selectedUri = uris[0].GetString()!.Split(':');
                _trackCurrentKind = selectedUri[1]; _trackCurrentId = selectedUri[2]; _trackPlaybackContext = "";
            }
            return;
        }
        _trackPlaybackContext = root.GetProperty("context_uri").GetString()!;
        // Restarting a context may produce a new recommendation/shuffle queue.
        // A fake server that always preserves it cannot catch this regression.
        if (_regenerateQueueOnContextPlay) _selectionQueue = ["regenerated1", "regenerated2"];
        _trackCurrentId = offset.TryGetProperty("uri", out JsonElement uri) ? uri.GetString()!.Split(':')[2]
            : _trackPlaybackContext == TrackPlaylist && offset.GetProperty("position").GetInt32() == 2 ? "track3" : "track2";
        _paused = false;
        SynchronizeNativeFixture();
    }

    private static void SynchronizeNativeFixture()
    {
        if (!_syncNativeFixture || SpotifyClient.LocalMedia is not FakeLocalMedia { Reading: not null } local) return;
        _trackTitle = "Song " + _trackCurrentId;
        local.Reading = local.Reading with { Title = _trackTitle, Artist = "Daft Punk", Playing = true,
            ArtworkKey = "local:workload:" + _trackPlaybackContext + ":" + _trackCurrentId };
    }

    private static async Task TrackSelectionChecksAsync()
    {
        Console.WriteLine("-- direct track selection: no skipping, no queue replacement --");
        var previousMedia = SpotifyClient.LocalMedia;
        TimeSpan previousTimeout = SpotifyClient.TrackSelectionTimeout;
        try
        {
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
            SpotifyClient.LocalMedia = new FakeLocalMedia();
            SpotifyClient.BackgroundReadMaxAge = TimeSpan.Zero;
            _playing = true; _paused = false; _phoneActive = false; _localActive = true; _anyDevice = true;
            _trackPlaybackContext = ""; _trackCurrentId = "track1";
            _selectionQueue = ["track2", "track3", "track4"];
            var key = ListKey(); key.Id = "selection-recommendations";
            var list = await SpotifyClient.ReadTrackListAsync(key, default);
            string[] originalRows = list.TrackList!.Rows.Select(row => row.Id).ToArray();
            // An ad-hoc queue is not a context, so there is nothing to
            // offset into -- except the song's own album, which it carries
            // whatever the player is doing. The bare URI list the API offers
            // instead replaces the queue and stops playback at its end.
            VirtualDeckTrackRow queued = list.TrackList.Rows[1];
            Seen.Clear(); _body = string.Empty;
            string? failed = null;
            try { await SpotifyClient.SelectTrackAsync(key, queued.Id, default); }
            catch (InvalidOperationException error) { failed = error.Message; }
            Check("an ad-hoc queue song is started inside its own album",
                failed == null
                && _body.Contains("\"context_uri\":\"spotify:album:", StringComparison.Ordinal)
                && _body.Contains("\"uri\":\"" + queued.Uri + "\"", StringComparison.Ordinal),
                failed ?? _body);
            Check("starting it sends no bare track list and no skip",
                !_body.Contains("\"uris\"", StringComparison.Ordinal)
                && !Seen.Any(path => path.Contains("/me/player/next", StringComparison.Ordinal)), _body);

            // A song with no album of its own is the one case left with
            // nothing to start it inside, and it says so.
            // The selection above left the player inside an album, which is
            // a context of its own now, so put it back to an ad-hoc queue.
            // A different current song so the queue is actually re-read,
            // and one entry that carries no album of its own.
            _selectionQueue = ["track3-noalbum"]; _trackCurrentId = "track9";
            _selectionQueueCurrentId = "track9"; _trackPlaybackContext = "";
            var orphan = ListKey(); orphan.Id = "selection-no-album";
            var orphanList = await SpotifyClient.ReadTrackListAsync(orphan, default);
            VirtualDeckTrackRow? noAlbum = orphanList.TrackList!.Rows.LastOrDefault(row => row.AlbumUri.Length == 0);
            if (noAlbum == null)
            {
                Check("a song with no album of its own says so instead of guessing", false,
                    "no album-less row in: " + string.Join(", ", orphanList.TrackList.Rows.Select(
                        row => row.Uri[^6..] + (row.AlbumUri.Length > 0 ? "+album" : "-album"))));
                Check("and sends nothing at all", false, "skipped");
            }
            else
            {
            Seen.Clear(); _body = string.Empty; failed = null;
            try { await SpotifyClient.SelectTrackAsync(orphan, noAlbum.Id, default); }
            catch (InvalidOperationException error) { failed = error.Message; }
            Check("a song with no album of its own says so instead of guessing",
                failed != null && failed.Contains("no album", StringComparison.Ordinal), failed ?? _body);
            Check("and sends nothing at all", Seen.Count == 0 && _body.Length == 0, string.Join(", ", Seen));
            }
            _selectionQueueCurrentId = null;

            _selectionQueue = ["track2", "track3", "track4"];
            _trackCurrentId = "track1";
            var again = ListKey(); again.Id = "selection-overwrite";
            var baseline = await SpotifyClient.ReadTrackListAsync(again, default);
            string[] baselineRows = baseline.TrackList!.Rows.Select(row => row.Id).ToArray();
            _trackCurrentId = "track8";
            _selectionQueueCurrentId = "track1";
            list = await SpotifyClient.ReadTrackListAsync(again, default);
            Check("a queue response for another song cannot overwrite the existing list", !list.StateKnown
                && list.TrackList!.Rows.Select(row => row.Id).SequenceEqual(baselineRows));
            _selectionQueueCurrentId = null;
            _selectionQueue = null; _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track2";
            key = ListKey(); key.Id = "selection-playlist";
            list = await SpotifyClient.ReadTrackListAsync(key, default);
            string selected = list.TrackList!.Rows[1].Id;
            var fake = new FakeLocalMedia { Reading = new(false, "", "", "local:empty", 0, 0, false, "off") };
            SpotifyClient.LocalMedia = fake;
            _localActive = false;
            _selectionNullAfterWrite = 2;
            Seen.Clear();
            await SpotifyClient.SelectTrackAsync(key, selected, default);
            var snapshot = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("playlist selection sends one direct command, without skips or a playback transfer",
                Seen.Count(path => path.StartsWith("PUT /v1/me/player/play?", StringComparison.Ordinal)) == 1
                && !Seen.Any(path => path.StartsWith("POST", StringComparison.Ordinal)) && !Seen.Contains("PUT /v1/me/player"));
            using (var body = JsonDocument.Parse(_body))
                Check("the direct command keeps the playlist and selected song URI", body.RootElement.GetProperty("context_uri").GetString() == TrackPlaylist
                    && body.RootElement.GetProperty("offset").GetProperty("uri").GetString() == "spotify:track:track3"
                    && !body.RootElement.TryGetProperty("uris", out _));
            Check("an empty Windows media reading cannot erase the verified new song", snapshot is
                { Playing: true, TrackId: "track3", Title: "Around the World", Context: TrackPlaylist });
            Check("selection waits through transient empty API replies", _selectionNullReads == 0
                && Seen.Count(path => path == "GET /v1/me/player") == 4);
            _selectionNullAfterWrite = 0;
            var playKey = new VirtualDeckButton { Actions = [Action("play", TrackPlaylist)] };
            Check("selecting a playlist song keeps its playlist button ON", SpotifyClient.StateForButton(playKey, snapshot!, false).Active);
            playKey.Actions[0].Settings["uri"] = "  " + TrackPlaylist + "  ";
            Check("whitespace around a playlist URI does not turn its button OFF", SpotifyClient.StateForButton(playKey, snapshot!, false).Active);
            _selectionNullReads = 1;
            SpotifyClient.NotifyPlaybackChanged();
            var transient = await SpotifyClient.ReadTrackListAsync(key, default);
            Check("a transient unloaded player preserves playlist rows", transient.TrackList!.Rows.Count > 0 && !transient.StateKnown);
            fake.Reading = new(true, "Around the World", "Daft Punk", "local:confirmed", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            _ = await SpotifyClient.ReadSnapshotAsync(default, false);
            fake.Reading = fake.Reading with { Playing = false };
            snapshot = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("native pause leaves the current playlist indicated", snapshot is { Playing: false }
                && SpotifyClient.StateForButton(playKey, snapshot!, false).Active,
                $"playing={snapshot?.Playing}, context={snapshot?.Context}, known={snapshot?.ContextKnown}, quality={snapshot?.Quality}");

            fake.Reading = null;
            _trackCurrentId = "track2"; _paused = false; _selectionNoOp = true;
            SpotifyClient.TrackSelectionTimeout = TimeSpan.FromMilliseconds(80);
            Seen.Clear(); bool rejected = false;
            try { await SpotifyClient.SelectTrackAsync(key, selected, default); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains("has not started"); }
            Check("204 without a track change is not reported as successful playback", rejected && _trackCurrentId == "track2");
            Check("failed confirmation never sends another playback command",
                Seen.Count(path => path.StartsWith("PUT", StringComparison.Ordinal)) == 1
                && !Seen.Any(path => path.StartsWith("POST", StringComparison.Ordinal)));
            Check("failed confirmation has a bounded request budget", Seen.Count(path => path == "GET /v1/me/player") <= 3);
            _selectionReadDelayAfterWrite = TimeSpan.FromSeconds(10);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            rejected = false;
            try { await SpotifyClient.SelectTrackAsync(key, selected, default); }
            catch (InvalidOperationException error) { rejected = error.Message.Contains("has not started"); }
            Check("confirmation deadline also cancels a slow HTTP read", rejected && elapsed.Elapsed < TimeSpan.FromMilliseconds(500));
            _readDelay = TimeSpan.Zero;
            Seen.Clear();
            using (var canceled = new CancellationTokenSource(TimeSpan.FromMilliseconds(40)))
            {
                bool canceledSelection = false;
                try { await SpotifyClient.SelectTrackAsync(key, selected, canceled.Token); }
                catch (OperationCanceledException) { canceledSelection = true; }
                Check("canceling a direct selection never sends a fallback command", canceledSelection
                    && Seen.Count(path => path.StartsWith("PUT", StringComparison.Ordinal)) == 1
                    && !Seen.Any(path => path.StartsWith("POST", StringComparison.Ordinal)));
            }
            // The other way round: the session has the song while Spotify's
            // player is still thinking. The two are asked at the same time,
            // so the answer comes from whichever is ready -- here the
            // session, well before the cloud read returns, and without
            // spending the second and third read waiting for it.
            _selectionNoOp = false; _readDelay = TimeSpan.Zero;
            _selectionReadDelayAfterWrite = TimeSpan.FromMilliseconds(900);
            fake.Reading = new(true, "Song track3", "Artist", "local:selected", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            Seen.Clear();
            var raced = System.Diagnostics.Stopwatch.StartNew();
            await SpotifyClient.SelectTrackAsync(key, selected, default);
            raced.Stop();
            // Two reads: the one before the command, which names the context
            // the row belongs to, and one confirmation. Not three.
            Check("a selection the Windows session confirms does not wait for the cloud read",
                raced.ElapsedMilliseconds < 600
                && Seen.Count(path => path == "GET /v1/me/player") <= 2,
                $"{raced.ElapsedMilliseconds} ms, "
                    + $"{Seen.Count(path => path == "GET /v1/me/player")} player reads");
            IntegrationMeasurements["SessionRacedSelection"] = new {
                ElapsedMs = raced.Elapsed.TotalMilliseconds,
                PlayerReads = Seen.Count(path => path == "GET /v1/me/player"),
                CloudReadDelayMs = 900, RealAccount = false };

            _selectionReadDelayAfterWrite = null; _readDelay = TimeSpan.Zero; _selectionNoOp = false;
            fake.Reading = new(true, "A different song", "Another artist", "local:other", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            Seen.Clear();
            var nativeLag = System.Diagnostics.Stopwatch.StartNew();
            await SpotifyClient.SelectTrackAsync(key, selected, default);
            nativeLag.Stop();
            snapshot = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("verified Spotify playback does not wait for a lagging Windows track", nativeLag.ElapsedMilliseconds < 200
                && snapshot is { Playing: true, TrackId: "track3", Context: TrackPlaylist }
                && Seen.Count(path => path.StartsWith("PUT", StringComparison.Ordinal)) == 1);
            IntegrationMeasurements["LaggingNativeSelection"] = new { ElapsedMs = nativeLag.Elapsed.TotalMilliseconds,
                WindowsStillHasPreviousTrack = fake.Reading.Title == "A different song", RealAccount = false };
            int confirmedReads = Seen.Count(path => path == "GET /v1/me/player");
            fake.Reading = null;
            for (int observer = 0; observer < 24; observer++)
                snapshot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
            Check("empty native handoff reuses confirmed playback across every observer", snapshot is
                { Playing: true, TrackId: "track3", Context: TrackPlaylist }
                && Seen.Count(path => path == "GET /v1/me/player") == confirmedReads);
            fake.Reading = new(true, "A different song", "Another artist", "local:late-old-cover", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            snapshot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
            Check("a late artwork event for the previous track cannot overwrite confirmed playback", snapshot is
                { TrackId: "track3", Title: "Around the World", Context: TrackPlaylist }
                && Seen.Count(path => path == "GET /v1/me/player") == confirmedReads);
            fake.Reading = new(true, "Around the World", "Daft Punk", "local:matching", 0,
                TimeSpan.FromSeconds(20).Ticks, false, "off");
            snapshot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
            Check("native catch-up reuses the verification response instead of fetching it again", snapshot is
                { TrackId: "track3", Context: TrackPlaylist }
                && Seen.Count(path => path == "GET /v1/me/player") == confirmedReads);
            await SpotifyClient.SelectTrackAsync(key, selected, default);
            Check("matching API and Windows playback confirms the selected track", _trackCurrentId == "track3");

            fake.Reading = fake.Reading with { Title = "Previous song", ArtworkKey = "local:before-event" };
            Seen.Clear();
            var eventLatency = System.Diagnostics.Stopwatch.StartNew();
            Task localAcknowledgement = Task.Run(async () =>
            {
                await Task.Delay(60);
                fake.Reading = fake.Reading with { Title = "Around the World", ArtworkKey = "local:event-confirmed" };
                fake.ReportChange();
            });
            await SpotifyClient.SelectTrackAsync(key, selected, default);
            eventLatency.Stop();
            Check("selection completes before delayed native acknowledgement", !localAcknowledgement.IsCompleted);
            await localAcknowledgement;
            Check("native reconciliation adds no confirmation delay", eventLatency.ElapsedMilliseconds < 200);
            IntegrationMeasurements["FakeSelectionAcknowledgement"] = new { ElapsedMs = eventLatency.Elapsed.TotalMilliseconds,
                PlayerReads = Seen.Count(path => path == "GET /v1/me/player"),
                PlaybackWrites = Seen.Count(path => path.StartsWith("PUT /v1/me/player/play", StringComparison.Ordinal)) };

            _refusalStatus = 404; _refusal = "{\"error\":{\"message\":\"Not available\"}}";
            Seen.Clear(); rejected = false;
            try { await SpotifyClient.SelectTrackAsync(key, selected, default); }
            catch (InvalidOperationException) { rejected = true; }
            Check("404 never triggers a transfer, retry, skip or URI-list fallback", rejected
                && Seen.Count(path => path.StartsWith("PUT", StringComparison.Ordinal)) == 1
                && !Seen.Any(path => path.StartsWith("POST", StringComparison.Ordinal)) && !Seen.Contains("PUT /v1/me/player"));
        }
        finally
        {
            _selectionQueue = null; _selectionQueueCurrentId = null;
            _selectionNullReads = 0; _selectionNoOp = false; _selectionNullAfterWrite = 0;
            _selectionReadDelayAfterWrite = null; _readDelay = TimeSpan.Zero;
            _refusal = ""; _refusalStatus = 403;
            _localActive = true; _phoneActive = false; _paused = false;
            _trackPlaybackContext = TrackPlaylist; _trackCurrentId = "track1";
            SpotifyClient.TrackSelectionTimeout = previousTimeout;
            SpotifyClient.LocalMedia = previousMedia;
            await SpotifyClient.SaveUserConnectionAsync(SpotifyStore.Load(), default);
        }
    }
}
