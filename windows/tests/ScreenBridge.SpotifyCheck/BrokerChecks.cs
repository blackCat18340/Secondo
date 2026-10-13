using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task<int> RunBrokerClientAsync(string[] args)
    {
        if (args[0] == "--connect-probe")
            return await RunConnectProtocolProbeAsync(args.Length > 1 ? args[1] : "artifacts/spotify-connect/probe.json");
        // Registers a non-player observer so the Connect cluster will hand
        // over the live queue, then deactivates it again. Still sends no
        // playback command.
        if (args[0] == "--connect-state")
            return await RunConnectProtocolProbeAsync(
                args.Length > 1 ? args[1] : "artifacts/spotify-connect/state.json", inspectState: true);
        if (args[0] == "--connect-state-probe")
            return await RunConnectProtocolProbeAsync(args.Length > 1 ? args[1] : "artifacts/spotify-connect/state.json",
                inspectState: true);
        if (args[0] == "--connect-contracts")
        {
            ConnectProbeContractChecks();
            return _failures == 0 ? 0 : 1;
        }
        if (args[0] == "--live-probe")
            return await RunLiveProbeAsync(args.Length > 1 ? args[1] : "artifacts/spotify/live-probe.json");
        if (args[0] == "--live-local")
            return await RunLiveLocalAsync(args.Length > 1 ? args[1] : "artifacts/spotify/live-local.json");
        if (args[0] == "--compare-api")
        {
            try { return await CompareApiCallsAsync(); }
            catch (Exception error) { Console.WriteLine("Comparison unavailable: " + error.Message); return 1; }
        }
        if (args[0] == "--inspect-api-baseline") { InspectApiBaseline(); return 0; }
        if (args[0] == "--diagnose-production")
        {
            SpotifyClient.LimitStatePath = null;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var report = await SpotifyClient.DiagnoseAsync(timeout.Token);
                Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            catch (Exception error) { Console.WriteLine(error.GetType().Name + ": " + error.Message); return 1; }
        }
        if (args[0] == "--dump-list")
        {
            // Exactly what the deck's track-list key computes, so "the list
            // is wrong" can be settled against what Spotify actually says
            // rather than against a screenshot. Read-only; two requests.
            SpotifyClient.LimitStatePath = null;
            var key = new VirtualDeckButton
            {
                Id = "dump",
                Control = VirtualDeckButton.TrackListControl,
                Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
            };
            VirtualDeckState state = await SpotifyClient.ReadTrackListAsync(key, default);
            var shot = await SpotifyClient.ReadSnapshotAsync(default, false, requireApiMetadata: true);
            Console.WriteLine("playing: " + shot?.Title + " — " + shot?.Artist);
            Console.WriteLine("context: " + (shot?.Context.Length > 0 ? shot.Context : "(none)"));
            Console.WriteLine("contextId: " + (state.TrackList?.ContextId ?? "(none)")
                + "   message: " + (state.TrackList?.Message ?? "")
                + "   error: " + (state.TrackList?.Error ?? ""));
            foreach (VirtualDeckTrackRow row in state.TrackList?.Rows ?? [])
            {
                Console.WriteLine($"  {(row.Current ? "*" : " ")}{(row.Next ? ">" : " ")} "
                    + $"{row.Position,3}  {row.Title} — {row.Artist}");
            }
            return 0;
        }
        if (args[0] == "--watch-local")
        {
            // Does the media session actually report a change? The deck
            // reuses its last reading until this counter moves, and every
            // cloud read hangs off that reading, so a counter that does not
            // move is a deck that does not update.
            var truth = new SpotifyLocalMedia();
            ulong first = SpotifyLocalMedia.CurrentRevision();
            Console.WriteLine($"start revision={first}");
            if (args.Length > 1 && args[1] == "--skip")
            {
                await truth.ExecuteAsync(3, 0, default);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss.f}  sent next");
            }
            string last = "";
            for (int tick = 0; tick < 40; tick++)
            {
                ulong revision = SpotifyLocalMedia.CurrentRevision();
                truth.Invalidate();
                var raw = await truth.ReadAsync(default);
                string line = $"revision={revision,-4} session=\"{raw?.Title ?? "<none>"}\"";
                if (line != last) { Console.WriteLine($"{DateTime.Now:HH:mm:ss.f}  {line}"); last = line; }
                await Task.Delay(250);
            }
            Console.WriteLine($"end revision={SpotifyLocalMedia.CurrentRevision()} (moved {SpotifyLocalMedia.CurrentRevision() - first})");
            return 0;
        }
        if (args[0] == "--scopes")
        {
            SpotifySettings stored = SpotifyStore.Load();
            string[] granted = stored.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Console.WriteLine("granted: " + string.Join(" ", granted.OrderBy(s => s)));
            Console.WriteLine("missing: " + string.Join(" ", SpotifyClient.RequiredScopes
                .Where(want => !granted.Contains(want, StringComparer.OrdinalIgnoreCase))));
            Console.WriteLine("needsReconnect: " + SpotifyClient.NeedsReconnect);
            return 0;
        }
        if (args[0] == "--probe-press")
        {
            // The deck's own playlist action, then the list every half
            // second, so "it needs two presses" is measured here instead of
            // reported from the other side of the screen.
            SpotifyClient.LimitStatePath = null;
            var key = new VirtualDeckButton
            {
                Id = "press", Control = VirtualDeckButton.TrackListControl,
                Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
            };
            var press = new VirtualDeckAction
            {
                Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = args[1] },
            };
            var clock = Stopwatch.StartNew();
            _ = await SpotifyClient.ExecuteAsync(press, default);
            Console.WriteLine($"{clock.ElapsedMilliseconds,5} ms  pressed {args[1]}");
            string last = "";
            for (int tick = 0; tick < 24; tick++)
            {
                VirtualDeckState state = await SpotifyClient.ReadTrackListAsync(key, default);
                string line = (state.TrackList?.ContextId ?? "-") + "  "
                    + (state.TrackList?.Rows.Count ?? 0) + " rows  "
                    + (state.TrackList?.Rows.FirstOrDefault(row => row.Current)?.Title ?? "-")
                    + "  msg=" + (state.TrackList?.Message ?? "");
                if (line != last) { Console.WriteLine($"{clock.ElapsedMilliseconds,5} ms  {line}"); last = line; }
                await Task.Delay(500);
            }
            return 0;
        }
        if (args[0] == "--live-tracks") return await RunLiveTrackAuditAsync(args);
        if (args[0] == "--live-deck") return await RunLiveObserverAuditAsync(args);
        if (args[0] == "--live-external") return await RunExternalChangeAuditAsync(args);
        if (args[0] == "--probe-flow")
        {
            // Press the playlist and pick a row in one process, the way the
            // deck does it, so what the list keeps above the picked song is
            // measured instead of inferred from two separate runs.
            SpotifyClient.LimitStatePath = null;
            var flowKey = new VirtualDeckButton
            {
                Id = "flow", Control = VirtualDeckButton.TrackListControl,
                Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
            };
            _ = await SpotifyClient.ExecuteAsync(new VirtualDeckAction
            {
                Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = args[1] },
            }, default);
            VirtualDeckState shown = default!;
            for (int tick = 0; tick < 8; tick++)
            {
                await Task.Delay(600);
                shown = await SpotifyClient.ReadTrackListAsync(flowKey, default);
                if (shown.TrackList is { Rows.Count: > 1 }) break;
            }
            void Print(string label, VirtualDeckState s) => Console.WriteLine(label + " "
                + (s.TrackList?.Rows.Count ?? 0) + " rows | "
                + string.Join(" | ", (s.TrackList?.Rows ?? []).Take(5).Select(r =>
                    (r.Current ? "*" : "") + r.Title + "@" + r.Position)));
            Print("pressed:", shown);
            int at = int.Parse(args[2]);
            VirtualDeckTrackRow pick = shown.TrackList!.Rows[at];
            Console.WriteLine($"picking [{at}] {pick.Title}");
            try { await SpotifyClient.SelectTrackAsync(flowKey, pick.Id, default); }
            catch (InvalidOperationException error) { Console.WriteLine("refused: " + error.Message); }
            for (int tick = 0; tick < 5; tick++)
            {
                await Task.Delay(800);
                Print("  after:", await SpotifyClient.ReadTrackListAsync(flowKey, default));
            }
            // What Spotify itself says, for the same moment, so the deck's
            // list can be checked against it rather than against a memory.
            string raw = await SpotifyClient.RawReadAsync("me/player/queue", default);
            using (var doc = JsonDocument.Parse(raw[raw.IndexOf('{')..]))
            {
                JsonElement root = doc.RootElement;
                string now = root.TryGetProperty("currently_playing", out JsonElement c)
                    && c.ValueKind == JsonValueKind.Object ? c.GetProperty("name").GetString() ?? "?" : "<none>";
                var next = root.TryGetProperty("queue", out JsonElement q) && q.ValueKind == JsonValueKind.Array
                    ? q.EnumerateArray().Take(4).Select(x => x.GetProperty("name").GetString() ?? "?") : [];
                Console.WriteLine("spotify: *" + now + " | " + string.Join(" | ", next));
            }
            return 0;
        }
        if (args[0] == "--probe-pick")
        {
            // Picking a row the way the deck picks it, then the list, so
            // "the songs above it vanished" is measured rather than relayed.
            SpotifyClient.LimitStatePath = null;
            var pickKey = new VirtualDeckButton
            {
                Id = "pick", Control = VirtualDeckButton.TrackListControl,
                Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
            };
            VirtualDeckState before = await SpotifyClient.ReadTrackListAsync(pickKey, default);
            int index = int.Parse(args[1]);
            VirtualDeckTrackRow target = before.TrackList!.Rows[index];
            Console.WriteLine($"before: {before.TrackList.Rows.Count} rows, picking [{index}] {target.Title}");
            string? failed = null;
            try { await SpotifyClient.SelectTrackAsync(pickKey, target.Id, default); }
            catch (InvalidOperationException error) { failed = error.Message; }
            if (failed != null) { Console.WriteLine("refused: " + failed); return 1; }
            for (int tick = 0; tick < 6; tick++)
            {
                await Task.Delay(700);
                VirtualDeckState after = await SpotifyClient.ReadTrackListAsync(pickKey, default);
                Console.WriteLine($"  after: {after.TrackList!.Rows.Count} rows | "
                    + string.Join(" | ", after.TrackList.Rows.Take(5).Select(row =>
                        (row.Current ? "*" : "") + row.Title + "@" + row.Position)));
            }
            return 0;
        }
        if (args[0] == "--probe-put")
        {
            SpotifyClient.LimitStatePath = null;
            Console.WriteLine("sent: " + await SpotifyClient.RawWriteAsync(args[1], args[2], default));
            for (int tick = 0; tick < 4; tick++)
            {
                await Task.Delay(1200);
                string now = await SpotifyClient.RawReadAsync("me/player", default);
                int brace = now.IndexOf('{');
                using var doc = JsonDocument.Parse(now[brace..]);
                JsonElement root = doc.RootElement;
                string name = root.TryGetProperty("item", out JsonElement it)
                    && it.ValueKind == JsonValueKind.Object
                        ? it.GetProperty("name").GetString() ?? "?" : "<none>";
                string ctx = root.TryGetProperty("context", out JsonElement c)
                    && c.ValueKind == JsonValueKind.Object
                        ? c.GetProperty("uri").GetString() ?? "?" : "<null>";
                Console.WriteLine($"  now: {name}   context: {ctx}");
            }
            return 0;
        }
        if (args[0] == "--probe-get")
        {
            SpotifyClient.LimitStatePath = null;
            string reply = await SpotifyClient.RawReadAsync(args[1], default);
            Console.WriteLine(reply);
            return 0;
        }
        if (args[0] == "--probe-playlist")
        {
            // One read-only request, so "Spotify refuses this playlist" can
            // be read from Spotify's own reason instead of inferred from a
            // status code.
            SpotifyClient.LimitStatePath = null;
            foreach (string id in args.Skip(1))
            {
                string reply = await SpotifyClient.RawReadAsync(
                    $"playlists/{id}/items?limit=1", default);
                Console.WriteLine(id + "  ->  " + reply[..Math.Min(reply.Length, 300)]);
            }
            return 0;
        }
        if (args[0] == "--probe-refresh")
        {
            // A playlist Spotify refuses is refused again on every refresh.
            // This is what the list looks like after one: the same songs, or
            // a list gone stale.
            SpotifyClient.LimitStatePath = null;
            var refreshKey = new VirtualDeckButton
            {
                Id = "refresh", Control = VirtualDeckButton.TrackListControl,
                Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
            };
            VirtualDeckState first = await SpotifyClient.ReadTrackListAsync(refreshKey, default);
            Console.WriteLine($"first:   {first.TrackList?.Rows.Count} rows  known={first.StateKnown}"
                + $"  quality={first.Quality}  error='{first.TrackList?.Error}'");
            SpotifyClient.PlaylistReadMaxAge = TimeSpan.Zero;
            VirtualDeckState again = await SpotifyClient.ReadTrackListAsync(refreshKey, default);
            Console.WriteLine($"refresh: {again.TrackList?.Rows.Count} rows  known={again.StateKnown}"
                + $"  quality={again.Quality}  error='{again.TrackList?.Error}'");
            return first.TrackList?.Rows.Count == again.TrackList?.Rows.Count && again.StateKnown ? 0 : 1;
        }
        if (args[0] == "--probe-embed")
        {
            // Every playlist on the account: what the API gives, and what the
            // playlist's own public page gives. The playlists Spotify refuses
            // are the whole point, so the two numbers sit side by side.
            SpotifyClient.LimitStatePath = null;
            // One named playlist needs no account read, which is how this
            // still reports when the API is rate limited: neither the page
            // nor the covers go through the API.
            if (args.Length > 1)
            {
                string only = "spotify:playlist:" + args[1];
                var page = await SpotifyClient.ReadEmbedPlaylistAsync(only, only, default);
                if (page is not { Count: > 0 }) { Console.WriteLine("no published list"); return 1; }
                var clock = Stopwatch.StartNew();
                SpotifyClient.StartEmbedCoverFill(only, page);
                await SpotifyClient.EmbedCoverFill(only);
                Console.WriteLine($"{page.Count} songs, "
                    + $"covers={page.Count(row => row.ImageUrl.Length > 0)}/{page.Count}"
                    + $" in {clock.ElapsedMilliseconds} ms");
                foreach (var row in page.Take(3))
                    Console.WriteLine($"  {row.Position,3}  {row.Title} — {row.Artist}  {row.ImageUrl}");
                return 0;
            }
            string listing = await SpotifyClient.RawReadAsync("me/playlists?limit=50", default);
            // RawReadAsync answers "<status> <body>".
            using JsonDocument document = JsonDocument.Parse(listing[(listing.IndexOf(' ') + 1)..]);
            foreach (JsonElement playlist in document.RootElement.GetProperty("items").EnumerateArray())
            {
                if (playlist.ValueKind != JsonValueKind.Object) continue;
                string id = playlist.GetProperty("id").GetString() ?? "";
                string name = playlist.GetProperty("name").GetString() ?? "";
                string owner = playlist.GetProperty("owner").GetProperty("display_name").GetString() ?? "";
                int total = playlist.TryGetProperty("items", out JsonElement items)
                    || playlist.TryGetProperty("tracks", out items)
                    ? items.TryGetProperty("total", out JsonElement count) ? count.GetInt32() : -1 : -1;
                string reply = await SpotifyClient.RawReadAsync($"playlists/{id}/items?limit=1", default);
                string api = reply.StartsWith("200 ", StringComparison.Ordinal)
                    ? "ok" : reply[..Math.Min(reply.Length, 3)];
                string uri = "spotify:playlist:" + id;
                var rows = await SpotifyClient.ReadEmbedPlaylistAsync(uri, uri, default);
                Console.WriteLine($"{name,-34} {owner,-18} total={total,-5} api={api,-10} page={rows?.Count.ToString() ?? "-"}");
                if (rows is { Count: > 0 } && api != "ok")
                {
                    // The covers are read behind the list, so this waits for
                    // what the deck would simply receive a moment later.
                    var clock = Stopwatch.StartNew();
                    SpotifyClient.StartEmbedCoverFill(uri, rows);
                    await SpotifyClient.EmbedCoverFill(uri);
                    Console.WriteLine($"      1. {rows[0].Title} — {rows[0].Artist}"
                        + $"   covers={rows.Count(row => row.ImageUrl.Length > 0)}/{rows.Count}"
                        + $" in {clock.ElapsedMilliseconds} ms");
                }
            }
            return 0;
        }
        if (args[0] == "--probe-cover")
        {
            // What a playlist key costs to put a cover on it. The published
            // route spends no API quota, so this still reports while the
            // account is rate limited.
            SpotifyClient.LimitStatePath = null;
            foreach (string uri in args.Skip(1))
            {
                var clock = Stopwatch.StartNew();
                string art = await SpotifyClient.CoverAsync(uri, default);
                Console.WriteLine($"{uri}  {(art.Length > 0 ? art.Length + " base64 bytes" : "no cover")}"
                    + $"  in {clock.ElapsedMilliseconds} ms");
            }
            return 0;
        }
        if (args[0] == "--probe-local")
        {
            var shot = await SpotifyClient.LocalMedia.ReadAsync(default);
            Console.WriteLine(JsonSerializer.Serialize(new { Available = shot != null, shot?.Source,
                shot?.Title, shot?.Artist, HasTitle = shot?.Title.Length > 0, DurationSeconds = shot?.DurationTicks / (double)TimeSpan.TicksPerSecond,
                shot?.CanSeek, shot?.CanPlay, shot?.CanPause, shot?.CanRepeat, shot?.CanShuffle }));
            return 0;
        }
        if (args[0] == "--measure-local")
        {
            // What the deck actually does: ask once a second for as long as
            // someone is looking at it. Counts how many of those asks reach
            // the Windows media session rather than the last reading.
            int seconds = args.Length > 1 && int.TryParse(args[1], out int asked) ? Math.Clamp(asked, 1, 600) : 30;
            long before = SpotifyLocalMedia.NativeReads;
            var seen = new List<double>();
            for (int tick = 0; tick < seconds; tick++)
            {
                var shot = await SpotifyClient.LocalMedia.ReadAsync(default);
                if (shot != null) seen.Add(shot.PositionTicks / (double)TimeSpan.TicksPerSecond);
                await Task.Delay(1000);
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Seconds = seconds,
                Asks = seconds,
                SessionReads = SpotifyLocalMedia.NativeReads - before,
                PositionAdvanced = seen.Count > 1 ? Math.Round(seen[^1] - seen[0], 2) : 0,
                DistinctPositions = seen.Distinct().Count(),
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        SpotifyStore.TargetName = args[3];
        SpotifyDiskCache.DirectoryPath = null;
        SpotifyClient.LimitStatePath = null;
        SpotifyClient.Http = new HttpClient(new ForbiddenClientHandler());
        SpotifyBroker.PipeName = args[1];
        SpotifyBroker.Enable();
        try
        {
            if (args[2] == "snapshot")
            {
                var shot = await SpotifyClient.ReadSnapshotAsync(default, false);
                Console.WriteLine(JsonSerializer.Serialize(new { shot?.Title, shot?.Playing, Revision = SpotifyClient.PlaybackRevision,
                    Limit = SpotifyClient.ApiLimit?.Kind }));
            }
            else
            {
                var state = await SpotifyClient.ExecuteAsync(Action(args[2], null), default);
                Console.WriteLine(JsonSerializer.Serialize(new { state?.Active, state?.Icon, Revision = SpotifyClient.PlaybackRevision }));
            }
            return 0;
        }
        catch (SpotifyRateLimitException error) { Console.WriteLine("LIMIT " + error.Limit?.Kind + " " + error.Limit?.Reason); return 0; }
        catch (Exception error) { Console.WriteLine(error.ToString()); return 1; }
        finally { SpotifyBroker.Stop(); }
    }

    private static string Body(string reply) => reply[reply.IndexOf('{')..];

    private static string Upcoming(string reply)
    {
        int brace = reply.IndexOf('{');
        if (brace < 0) return reply;
        using var doc = JsonDocument.Parse(reply[brace..]);
        var names = new List<string>();
        if (doc.RootElement.TryGetProperty("queue", out var queue) && queue.ValueKind == JsonValueKind.Array)
            foreach (var item in queue.EnumerateArray().Take(6))
                names.Add(item.TryGetProperty("name", out var n) ? n.GetString() ?? "?" : "?");
        return string.Join(" | ", names);
    }

    private sealed class ForbiddenClientHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("A broker client must never contact Spotify directly.");
    }

    private static async Task<(int ExitCode, string Output)> ChildAsync(string operation)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--broker-client"); start.ArgumentList.Add(SpotifyBroker.PipeName); start.ArgumentList.Add(operation);
        start.ArgumentList.Add(SpotifyStore.TargetName);
        using var child = Process.Start(start)!;
        Task<string> output = child.StandardOutput.ReadToEndAsync();
        Task<string> error = child.StandardError.ReadToEndAsync();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        return (child.ExitCode, await output + await error);
    }

    private static async Task BrokerChecksAsync()
    {
        Console.WriteLine("-- cross-process Spotify service --");
        var now = DateTimeOffset.UtcNow;
        var limit = new SpotifyApiLimit("rateLimited", "GET", "/v1/me/player", "", "", now, now.AddMinutes(1), 60, 1);
        SpotifyBroker.ReceiveObservation("fixture-owner", 2, 20, true, limit);
        SpotifyBroker.ReceiveObservation("fixture-owner", 1, 10, false, null);
        Check("an older broker reply cannot erase a newer playback revision or cooldown",
            SpotifyBroker.Revision == 20 && SpotifyBroker.Limit == limit);
        SpotifyBroker.ReceiveObservation("fixture-restarted-owner", 1, 1, false, limit);
        SpotifyBroker.ReceiveObservation("fixture-owner", 3, 30, false, null);
        Check("a restarted owner can reset its revision without accepting replies from the retired owner",
            SpotifyBroker.Revision == 1 && SpotifyBroker.Limit == limit);
        _applyPlaybackWrites = true;
        SpotifyClient.ApplyApiLimit(null);
        SpotifyClient.BackgroundReadMaxAge = TimeSpan.FromSeconds(5);
        SpotifyClient.NotifyPlaybackChanged();
        _playerFailure = 0; _paused = false; _playing = true; _localActive = true; _phoneActive = false;
        SpotifyBroker.PipeName = "ScreenBridge.Spotify.Check." + Guid.NewGuid().ToString("N");
        SpotifyBroker.Enable();
        Seen.Clear(); _readDelay = TimeSpan.FromMilliseconds(50);
        var initial = await SpotifyClient.ReadSnapshotAsync(default, false);
        var remote = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ChildAsync("snapshot")));
        if (remote.Any(result => result.Output.Contains("UnauthorizedAccessException")))
        {
            Check("the broker owner shares concurrent reads through one command/cache service",
                initial?.Title == "Around the World" && Seen.Count(path => path == "GET /v1/me/player") == 1);
            _blockedChecks++;
            Console.WriteLine("  BLOCKED  cross-process named-pipe access denied by this execution environment.");
            _readDelay = TimeSpan.Zero;
            var paused = await SpotifyClient.ExecuteAsync(Action("playpause", null), default);
            var shared = await SpotifyClient.ReadSnapshotAsync(default, false);
            Check("the owner's RPC path uses the shared command queue and publishes its confirmed state", paused is { Active: false }
                && shared is { Playing: false } && SpotifyClient.PlaybackRevision > 0);
            return;
        }
        Check("four other processes share one cached player read and never use their HTTP client",
            initial?.Title == "Around the World" && remote.All(result => result.ExitCode == 0 && result.Output.Contains("Around the World"))
            && Seen.Count(path => path == "GET /v1/me/player") == 1, string.Join(" | ", remote.Select(result => result.Output)));
        _readDelay = TimeSpan.Zero;
        var pressed = await ChildAsync("playpause");
        await SpotifyBroker.CallAsync<bool>("status", null, default);
        Check("a press in another process updates the shared playback revision", pressed.ExitCode == 0
            && pressed.Output.Contains("\"Active\":false") && SpotifyClient.PlaybackRevision > 0, pressed.Output);
        var refreshed = await SpotifyClient.ReadSnapshotAsync(default, false);
        Check("the desktop and receiver observe the same confirmed playback state", refreshed is { Playing: false });
        SpotifyClient.NotifyPlaybackChanged();
        _playerFailure = 429; _retryAfter = TimeSpan.FromSeconds(2);
        Seen.Clear();
        _ = await SpotifyClient.DiagnoseAsync(default);
        var limited = await ChildAsync("next");
        Check("another process obeys the same 429 deadline without sending another request", limited.Output.Contains("LIMIT rateLimited")
            && Seen.Count == 1, limited.Output);
        _playerFailure = 0; _retryAfter = TimeSpan.Zero;
    }
}
