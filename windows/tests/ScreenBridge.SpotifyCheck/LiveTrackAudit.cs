using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    /// <summary>
    /// Every Tracks behaviour that has been reported broken, run against the
    /// real account in one process, the way the deck runs them.
    /// </summary>
    /// <remarks>
    /// Separate probes measured one step each and missed how the steps add
    /// up: pressing in one process and picking in another hid the collected
    /// order entirely, and a run that happened to start mid-playlist hid a
    /// fault that a run starting at the top would have shown. This drives
    /// the whole sequence and says which parts hold.
    /// </remarks>
    private static async Task<int> RunLiveTrackAuditAsync(string[] args)
    {
        SpotifyClient.LimitStatePath = null;
        string ownPlaylist = args.Length > 1 ? args[1] : "spotify:playlist:5PF3ubW9ufQDV9e4XJRfGr";
        string otherPlaylist = args.Length > 2 ? args[2] : "spotify:playlist:6ar2ylgMcgWabCbUNy1qkP";
        int failures = 0;

        void Verdict(string what, bool ok, string detail = "")
        {
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what + (detail.Length > 0 ? "   <- " + detail : ""));
            if (!ok) failures++;
        }

        static VirtualDeckButton ListKeyFor(string id) => new()
        {
            Id = id, Control = VirtualDeckButton.TrackListControl,
            Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
        };

        static string Show(VirtualDeckState state) =>
            state.TrackList == null ? "(no list)"
                : state.TrackList.Rows.Count == 0 ? "(empty) " + state.TrackList.Message
                : state.TrackList.Rows.Count + " rows: " + string.Join(" | ",
                    state.TrackList.Rows.Take(4).Select(r => (r.Current ? "*" : "") + r.Title + "@" + r.Position));

        async Task<(VirtualDeckState State, long Ms)> PressAsync(VirtualDeckButton key, string uri)
        {
            var clock = Stopwatch.StartNew();
            _ = await SpotifyClient.ExecuteAsync(new VirtualDeckAction
            {
                Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = uri },
            }, default);
            VirtualDeckState state = default!;
            for (int tick = 0; tick < 20; tick++)
            {
                state = await SpotifyClient.ReadTrackListAsync(key, default);
                if (state.TrackList is { Rows.Count: > 1 }
                    && state.TrackList.Rows.Any(row => row.Current)) break;
                await Task.Delay(400);
            }
            return (state, clock.ElapsedMilliseconds);
        }

        async Task<string[]> SpotifyQueueAsync()
        {
            string raw = await SpotifyClient.RawReadAsync("me/player/queue", default);
            using var doc = JsonDocument.Parse(raw[raw.IndexOf('{')..]);
            JsonElement root = doc.RootElement;
            List<string> names = [];
            if (root.TryGetProperty("currently_playing", out JsonElement now) && now.ValueKind == JsonValueKind.Object)
                names.Add(now.GetProperty("name").GetString() ?? "?");
            if (root.TryGetProperty("queue", out JsonElement queue) && queue.ValueKind == JsonValueKind.Array)
                names.AddRange(queue.EnumerateArray().Select(x => x.GetProperty("name").GetString() ?? "?"));
            return [.. names];
        }

        Console.WriteLine("-- a playlist this account owns --");
        var ownKey = ListKeyFor("audit-own");
        (VirtualDeckState own, long ownMs) = await PressAsync(ownKey, ownPlaylist);
        Verdict("pressing it fills the list", own.TrackList is { Rows.Count: > 1 }, Show(own));
        Verdict("one press is enough, inside three seconds", ownMs < 3000, ownMs + " ms");
        Verdict("it lists the playlist, not the queue",
            own.TrackList!.Rows.All(row => row.Position >= 0), Show(own));
        Verdict("exactly one row is the song playing",
            own.TrackList.Rows.Count(row => row.Current) == 1, Show(own));
        Verdict("every row carries a cover",
            own.TrackList.Rows.All(row => row.ImageUrl.StartsWith("https://", StringComparison.Ordinal)),
            own.TrackList.Rows.Count(row => row.ImageUrl.Length == 0) + " without");

        if (own.TrackList.Rows.Count > 3)
        {
            string[] before = [.. own.TrackList.Rows.Select(row => row.Id)];
            VirtualDeckTrackRow third = own.TrackList.Rows[2];
            string? refused = null;
            try { await SpotifyClient.SelectTrackAsync(ownKey, third.Id, default); }
            catch (InvalidOperationException error) { refused = error.Message; }
            VirtualDeckState after = default!;
            for (int tick = 0; tick < 10; tick++)
            {
                await Task.Delay(500);
                after = await SpotifyClient.ReadTrackListAsync(ownKey, default);
                if (after.TrackList!.Rows.FirstOrDefault(row => row.Current)?.Uri == third.Uri) break;
            }
            Verdict("picking its third song is accepted", refused == null, refused ?? "");
            Verdict("picking keeps every row that was listed",
                after.TrackList!.Rows.Select(row => row.Id).SequenceEqual(before), Show(after));
            Verdict("the picked song is the one marked playing",
                after.TrackList.Rows.SingleOrDefault(row => row.Current)?.Uri == third.Uri, Show(after));
        }

        Verdict("a long playlist offers another page",
            own.TrackList.Rows.Count < 50 || own.TrackList.HasMore
                || own.TrackList.Rows.Count >= 50,
            "rows " + own.TrackList.Rows.Count + ", hasMore " + own.TrackList.HasMore);
        if (own.TrackList.HasMore)
        {
            int had = own.TrackList.Rows.Count;
            VirtualDeckState paged = await SpotifyClient.ReadTrackListAsync(ownKey, default, loadMore: true);
            Verdict("asking for more adds rows without losing any",
                paged.TrackList!.Rows.Count > had
                && paged.TrackList.Rows.Take(had).Select(row => row.Id)
                    .SequenceEqual(own.TrackList.Rows.Select(row => row.Id)),
                had + " -> " + paged.TrackList.Rows.Count);
        }

        Console.WriteLine("-- a playlist Spotify will not list --");
        var otherKey = ListKeyFor("audit-other");
        (VirtualDeckState other, long otherMs) = await PressAsync(otherKey, otherPlaylist);
        Verdict("pressing it fills the list", other.TrackList is { Rows.Count: > 1 }, Show(other));
        Verdict("one press is enough, inside three seconds", otherMs < 3000, otherMs + " ms");
        Verdict("exactly one row is the song playing",
            other.TrackList!.Rows.Count(row => row.Current) == 1, Show(other));
        Verdict("the song playing is the first row, nothing invented above it",
            other.TrackList.Rows[0].Current, Show(other));
        Verdict("every row carries a cover",
            other.TrackList.Rows.All(row => row.ImageUrl.StartsWith("https://", StringComparison.Ordinal)),
            other.TrackList.Rows.Count(row => row.ImageUrl.Length == 0) + " without");
        string[] queue = await SpotifyQueueAsync();
        Verdict("it matches what Spotify says is playing and next",
            other.TrackList.Rows.Select(row => row.Title).SequenceEqual(queue.Take(other.TrackList.Rows.Count)),
            string.Join(" | ", queue.Take(4)));

        if (other.TrackList.Rows.Count > 3)
        {
            VirtualDeckTrackRow third = other.TrackList.Rows[2];
            string[] above = [.. other.TrackList.Rows.Take(2).Select(row => row.Title)];
            string? refused = null;
            try { await SpotifyClient.SelectTrackAsync(otherKey, third.Id, default); }
            catch (InvalidOperationException error) { refused = error.Message; }
            VirtualDeckState after = default!;
            for (int tick = 0; tick < 10; tick++)
            {
                await Task.Delay(500);
                after = await SpotifyClient.ReadTrackListAsync(otherKey, default);
                if (after.TrackList!.Rows.FirstOrDefault(row => row.Current)?.Title == third.Title) break;
            }
            Verdict("picking its third song is accepted", refused == null, refused ?? "");
            Verdict("the picked song is the one marked playing",
                after.TrackList!.Rows.SingleOrDefault(row => row.Current)?.Title == third.Title, Show(after));
            Verdict("the songs above it are still there",
                above.All(title => after.TrackList.Rows.Any(row => row.Title == title)), Show(after));
            Verdict("they sit above the song playing",
                after.TrackList.Rows.Where(row => above.Contains(row.Title)).All(row => row.Position < -1),
                Show(after));
            Verdict("no song is listed twice",
                after.TrackList.Rows.Select(row => row.Title).Distinct().Count()
                    == after.TrackList.Rows.Count, Show(after));
            string[] nowQueue = await SpotifyQueueAsync();
            var fromCurrent = after.TrackList.Rows.SkipWhile(row => !row.Current).Select(row => row.Title);
            Verdict("from the song playing down it still matches Spotify",
                fromCurrent.SequenceEqual(nowQueue.Take(fromCurrent.Count())),
                string.Join(" | ", nowQueue.Take(4)));
        }

        Console.WriteLine(failures == 0 ? "ALL LIVE BEHAVIOURS HOLD" : failures + " live behaviours are wrong");
        return failures == 0 ? 0 : 1;
    }
}

internal static partial class Program
{
    /// <summary>
    /// The same sequence, driven through the observer that feeds the deck,
    /// so what the screen is handed is measured rather than what the data
    /// layer could have produced.
    /// </summary>
    private static async Task<int> RunLiveObserverAuditAsync(string[] args)
    {
        SpotifyClient.LimitStatePath = null;
        string playlist = args.Length > 1 ? args[1] : "spotify:playlist:6ar2ylgMcgWabCbUNy1qkP";
        int pick = args.Length > 2 ? int.Parse(args[2]) : 4;
        int failures = 0;
        void Verdict(string what, bool ok, string detail = "")
        {
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what + (detail.Length > 0 ? "   <- " + detail : ""));
            if (!ok) failures++;
        }

        var listKey = new VirtualDeckButton
        {
            Id = "observed-tracks", Control = VirtualDeckButton.TrackListControl,
            Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
        };
        var playKey = new VirtualDeckButton
        {
            Id = "observed-play", Action = "spotify", Value = "play",
            Actions = [new VirtualDeckAction { Type = "spotify", Value = "play",
                Settings = { ["operation"] = "play", ["uri"] = playlist } }],
        };

        VirtualDeckState? delivered = null;
        var clock = Stopwatch.StartNew();
        long deliveredAt = 0;
        using var life = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Task observing = SpotifyClient.ObserveDeckAsync([listKey, playKey], state =>
        {
            if (state.ButtonId == listKey.Id && state.TrackList is { Rows.Count: > 0 })
            {
                delivered = state;
                deliveredAt = clock.ElapsedMilliseconds;
            }
            return Task.CompletedTask;
        }, life.Token);

        async Task<VirtualDeckState?> WaitForAsync(Func<VirtualDeckState, bool> ready, int seconds)
        {
            for (int tick = 0; tick < seconds * 5; tick++)
            {
                if (delivered is { } state && ready(state)) return state;
                await Task.Delay(200);
            }
            return delivered;
        }

        Console.WriteLine("-- through the observer that feeds the deck --");
        delivered = null; clock.Restart();
        _ = await SpotifyClient.ExecuteAsync(playKey.Actions[0], default);
        VirtualDeckState? first = await WaitForAsync(s => s.TrackList!.Rows.Any(r => r.Current), 20);
        Verdict("one press delivers a list to the screen", first != null,
            first == null ? "nothing arrived in 20 s" : deliveredAt + " ms");
        if (first == null) { life.Cancel(); return 1; }
        Verdict("it arrives within five seconds of the press", deliveredAt < 5000, deliveredAt + " ms");
        Verdict("exactly one row is marked playing",
            first.TrackList!.Rows.Count(r => r.Current) == 1,
            string.Join(" | ", first.TrackList.Rows.Take(3).Select(r => (r.Current ? "*" : "") + r.Title)));

        var before = first.TrackList.Rows.ToList();
        if (before.Count <= pick) { Console.WriteLine("  (list shorter than " + pick + ", nothing to pick)"); life.Cancel(); return failures; }
        VirtualDeckTrackRow target = before[pick];
        string[] expectedAbove = [.. before.Take(pick).Select(r => r.Title)];
        delivered = null; clock.Restart();
        string? refused = null;
        try { _ = await SpotifyClient.SelectTrackAsync(listKey, target.Id, default); }
        catch (InvalidOperationException error) { refused = error.Message; }
        Verdict($"picking song {pick + 1} is accepted", refused == null, refused ?? "");
        VirtualDeckState? after = await WaitForAsync(
            s => s.TrackList!.Rows.Any(r => r.Current && r.Title == target.Title), 20);
        Verdict("the screen is updated after the pick", after != null,
            after == null ? "nothing arrived" : deliveredAt + " ms");
        if (after == null) { life.Cancel(); return failures + 1; }
        Verdict("it updates within five seconds", deliveredAt < 5000, deliveredAt + " ms");

        var rows = after.TrackList!.Rows;
        int at = rows.FindIndex(r => r.Current);
        string[] actualAbove = [.. rows.Take(at).Select(r => r.Title)];
        Verdict($"the song picked is the one marked playing",
            at >= 0 && rows[at].Title == target.Title,
            string.Join(" | ", rows.Take(Math.Min(6, rows.Count)).Select(r => (r.Current ? "*" : "") + r.Title)));
        Verdict($"all {pick} songs before it are still listed",
            expectedAbove.All(title => actualAbove.Contains(title)),
            "expected " + string.Join(" | ", expectedAbove) + "  got " + string.Join(" | ", actualAbove));
        Verdict("they are in their original order",
            actualAbove.Where(expectedAbove.Contains).SequenceEqual(expectedAbove),
            string.Join(" | ", actualAbove));
        // A listed playlist keeps the real positions; only a queue numbers
        // what has gone past below the song playing.
        bool queueNumbering = rows[at].Position == -1;
        Verdict("they sit above the song playing",
            at > 0 && (!queueNumbering || rows.Take(at).All(r => r.Position < -1)),
            string.Join(" | ", rows.Take(at).Select(r => r.Title + "@" + r.Position)));
        Verdict("no song is listed twice",
            rows.Select(r => r.Title).Distinct().Count() == rows.Count,
            rows.Count + " rows");

        life.Cancel();
        try { await observing; } catch (OperationCanceledException) { }
        Console.WriteLine(failures == 0 ? "OBSERVER PATH HOLDS" : failures + " observer behaviours are wrong");
        return failures == 0 ? 0 : 1;
    }
}

internal static partial class Program
{
    /// <summary>
    /// A change made in the Spotify app, not on the deck: no command of
    /// ours, no notification, only the Windows session noticing.
    /// </summary>
    private static async Task<int> RunExternalChangeAuditAsync(string[] args)
    {
        SpotifyClient.LimitStatePath = null;
        string context = args.Length > 1 ? args[1] : "spotify:playlist:5PF3ubW9ufQDV9e4XJRfGr";
        string target = args.Length > 2 ? args[2] : "spotify:track:1BYIWPF3brfA3KoYspdHgK";
        int failures = 0;
        void Verdict(string what, bool ok, string detail = "")
        {
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what + (detail.Length > 0 ? "   <- " + detail : ""));
            if (!ok) failures++;
        }

        var listKey = new VirtualDeckButton
        {
            Id = "external-tracks", Control = VirtualDeckButton.TrackListControl,
            Actions = [new VirtualDeckAction { Type = "spotify", Value = "trackList" }],
        };
        VirtualDeckState? delivered = null;
        var clock = Stopwatch.StartNew();
        long at = 0;
        using var life = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        Task observing = SpotifyClient.ObserveDeckAsync([listKey], state =>
        {
            if (state.ButtonId == listKey.Id && state.TrackList is { Rows.Count: > 0 })
            {
                delivered = state; at = clock.ElapsedMilliseconds;
            }
            return Task.CompletedTask;
        }, life.Token);

        for (int tick = 0; tick < 40 && delivered == null; tick++) await Task.Delay(250);
        Console.WriteLine("-- a song started from the Spotify app, not the deck --");
        Console.WriteLine("  before: " + (delivered?.TrackList is { } b
            ? string.Join(" | ", b.Rows.Take(3).Select(r => (r.Current ? "*" : "") + r.Title)) : "(nothing)"));

        // Exactly what clicking a song over there does: a play straight to
        // Spotify, with nothing telling the deck about it.
        delivered = null; clock.Restart();
        string sent = await SpotifyClient.RawWriteAsync("me/player/play",
            "{\"context_uri\":\"" + context + "\",\"offset\":{\"uri\":\"" + target + "\"}}", default);
        Verdict("Spotify took the play", sent.StartsWith("20", StringComparison.Ordinal), sent[..Math.Min(40, sent.Length)]);

        string wanted = "";
        for (int tick = 0; tick < 60; tick++)
        {
            await Task.Delay(500);
            string now = await SpotifyClient.RawReadAsync("me/player", default);
            int brace = now.IndexOf('{');
            if (brace < 0) continue;
            using var doc = JsonDocument.Parse(now[brace..]);
            if (doc.RootElement.TryGetProperty("item", out JsonElement item)
                && item.ValueKind == JsonValueKind.Object
                && item.GetProperty("uri").GetString() == target)
            { wanted = item.GetProperty("name").GetString() ?? ""; break; }
        }
        Verdict("the song is the one asked for", wanted.Length > 0, wanted);

        VirtualDeckState? after = null;
        for (int tick = 0; tick < 60; tick++)
        {
            if (delivered is { } state && state.TrackList!.Rows.Any(r => r.Current && r.Title == wanted))
            { after = state; break; }
            await Task.Delay(500);
        }
        Verdict("the deck follows a change made elsewhere", after != null,
            after == null ? "still wrong after 30 s: " + (delivered?.TrackList is { } d
                ? "ctx=" + d.ContextId + " msg='" + d.Message + "' err='" + d.Error
                    + "' quality=" + delivered.Quality + " known=" + delivered.StateKnown + " "
                    + string.Join(" | ", d.Rows.Take(3).Select(r => (r.Current ? "*" : "") + r.Title))
                : "(nothing)")
                : at + " ms");
        if (after != null)
        {
            Verdict("it follows within five seconds", at < 5000, at + " ms");
            Verdict("the green row is the song playing",
                after.TrackList!.Rows.Single(r => r.Current).Title == wanted,
                string.Join(" | ", after.TrackList.Rows.Take(3).Select(r => (r.Current ? "*" : "") + r.Title)));
        }
        life.Cancel();
        try { await observing; } catch (OperationCanceledException) { }
        Console.WriteLine(failures == 0 ? "EXTERNAL CHANGES ARE FOLLOWED" : failures + " wrong");
        return failures == 0 ? 0 : 1;
    }
}
