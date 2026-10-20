using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;
using System.Text.Json;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task CapabilityPersistenceChecksAsync()
    {
        string? previousPath = SpotifyClient.LimitStatePath;
        SpotifyApiLimit? previousLimit = SpotifyClient.ApiLimit;
        string path = Path.Combine(AppContext.BaseDirectory, "capability-limit-" + Guid.NewGuid().ToString("N") + ".json");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var limit = new SpotifyApiLimit("quotaExceeded", "GET", "/v1/me/player", "QUOTA_EXCEEDED",
            "Too many requests", now, now.AddMinutes(30), 1800, 1);
        try
        {
            SpotifyClient.LimitStatePath = path;
            File.WriteAllText(path, JsonSerializer.Serialize(new { ClientId = UserClientId, Limit = limit }));
            SpotifyClient.ApplyApiLimit(null);
            Seen.Clear(); TokenRequests.Clear(); CoverRequests.Clear();
            var report = await SpotifyClient.CapabilitiesAsync(default);
            Check("standalone capabilities restore this personal client's recorded cooldown", report.CloudCoolingDown
                && !report.Features.Single(feature => feature.Id == "tracks").Available);
            Check("capability inspection sends no playback, token, or artwork requests",
                Seen.Count == 0 && TokenRequests.Count == 0 && CoverRequests.Count == 0);

            File.WriteAllText(path, JsonSerializer.Serialize(new { ClientId = "abcdef0123456789abcdef0123456789", Limit = limit }));
            SpotifyClient.ApplyApiLimit(null);
            var other = await SpotifyClient.CapabilitiesAsync(default);
            Check("another client's recorded cooldown does not disable this personal application", !other.CloudCoolingDown);
        }
        finally
        {
            SpotifyClient.LimitStatePath = previousPath;
            SpotifyClient.ApplyApiLimit(previousLimit);
            File.Delete(path);
        }
    }

    private static void StateContractChecks()
    {
        Console.WriteLine("-- State and capability contracts (offline) --");
        var flow = new VirtualDeckStateFlow();
        var oldRead = flow.BeginRead("key");
        using (var command = flow.BeginCommand("key"))
        {
            Check("pre-command reading cannot overwrite a command", !flow.Stamp(new() { ButtonId = "key" }, oldRead, "obs"));
            var during = flow.BeginRead("key");
            Check("in-flight command is not a confirmed observation", !flow.Stamp(new() { ButtonId = "key" }, during, "obs"));
        }
        var first = flow.BeginRead("key");
        var second = flow.BeginRead("key");
        var state = new VirtualDeckState { ButtonId = "key", Active = true };
        Check("new observation is accepted", flow.Stamp(state, second, "obs"));
        Check("late old observation is rejected", !flow.Stamp(new() { ButtonId = "key" }, first, "obs"));
        Check("observation carries provenance", state.Source == "obs" && state.Sequence > 0
            && state.ObservedAt != null && state.StateSession.Length > 0);
        var copy = JsonSerializer.Deserialize<VirtualDeckState>(JsonSerializer.Serialize(state))!;
        var order = new VirtualDeckStateOrder();
        Check("wire format preserves the state contract", copy.StateSession == state.StateSession && order.Accept(copy));
        Check("duplicate wire observation is rejected", !order.Accept(copy));
        copy.Sequence--;
        Check("old wire observation is rejected", !order.Accept(copy));
        copy.Sequence += 10; copy.StateSession = "previous-connection";
        Check("another connection cannot replace this connection's state", !order.Accept(copy));
        Check("legacy state cannot overwrite versioned state", !order.Accept(new() { ButtonId = "key" }));
        Check("a new connection accepts its own epoch", new VirtualDeckStateOrder().Accept(copy));
        var unavailable = new VirtualDeckState { ButtonId = "other", Enabled = false };
        flow.Stamp(unavailable, flow.BeginRead("other"), "obs");
        Check("failed reads are unavailable, never confirmed OFF", !unavailable.StateKnown && unavailable.Quality == "unavailable");
        var pendingState = new VirtualDeckState { ButtonId = "pending", Active = true, Quality = "pending" };
        flow.Stamp(pendingState, flow.BeginRead("pending"), "command");
        Check("pending intent is not sent as confirmed state", !pendingState.StateKnown && pendingState.Quality == "pending");
        var staleState = new VirtualDeckState { ButtonId = "stale", Quality = "stale" };
        flow.Stamp(staleState, flow.BeginRead("stale"), "cache");
        Check("cached stale state is not sent as confirmed OFF", !staleState.StateKnown && staleState.Quality == "stale");
        var snapshot = new SpotifyClient.SpotifySnapshot(true, "Song", "Artist", "", .2, false, false, "track",
            Context: "spotify:playlist:abc", ContextKnown: false);
        var playKey = new VirtualDeckButton { Id = "playlist", Actions = [Action("play", "spotify:playlist:abc")] };
        var pauseKey = new VirtualDeckButton { Id = "pause", Actions = [Action("playpause", null)] };
        Check("unobserved playlist context is not OFF", !SpotifyClient.StateForButton(playKey, snapshot, false).StateKnown);
        // A playlist key is not a switch: it lights for its own playlist and
        // is an ordinary key for anybody else's.
        Check("a playlist key has no OFF state to draw", VirtualDeckButtonSemantics.LightsWhenActive(playKey)
            && !VirtualDeckButtonSemantics.LightsWhenActive(pauseKey));
        Check("a playlist key lights for its own playlist only",
            SpotifyClient.StateForButton(playKey, snapshot with { ContextKnown = true }, false).Active
            && !SpotifyClient.StateForButton(playKey,
                snapshot with { ContextKnown = true, Context = "spotify:playlist:other" }, false).Active);
        Check("stale playback is not confirmed", !SpotifyClient.StateForButton(pauseKey, snapshot with { Quality = "stale" }, false).StateKnown);
        var local = new SpotifyLocalReading(true, "Song", "Artist", "art", 1, 100, false, "off");
        var limited = SpotifyClient.DescribeCapabilities(local, true, true, 50);
        Check("cooldown preserves native controls", limited.Features.Single(feature => feature.Id == "playpause") is { Available: true, ControlPath: "local" });
        Check("cooldown does not promise live Tracks", limited.Features.Single(feature => feature.Id == "tracks") is { Available: false, Reason: "cloud-cooldown" });
        Check("no unsupported recommendation queue promise", !limited.Features.Single(feature => feature.Id == "recommendation-queue-direct-selection").Available);
        Check("same-song context is not advertised as realtime", !limited.Features.Single(feature => feature.Id == "context-only-realtime").Available);
        var noAccount = SpotifyClient.DescribeCapabilities(null, false, false, -1);
        Check("cloud controls declare account dependency", noAccount.Features.Single(feature => feature.Id == "playpause") is { Available: false, Reason: "personal-account-required" });
    }
}
