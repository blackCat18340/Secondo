namespace ScreenBridge.Host.Input;

internal sealed record SpotifyFeatureCapability(string Id, bool Available, string StateSource,
    string Updates, string ControlPath, string Reason, bool Verified = false);

internal sealed record SpotifyCapabilityReport(DateTimeOffset ObservedAt, bool LocalSession,
    bool PersonalAccountConnected, bool CloudCoolingDown, IReadOnlyList<SpotifyFeatureCapability> Features);

internal static partial class SpotifyClient
{
    // Capability inspection must never fetch player, playlists, queue, or tokens.
    internal static async Task<SpotifyCapabilityReport> CapabilitiesAsync(CancellationToken ct)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<SpotifyCapabilityReport>("capabilities", new { }, ct).ConfigureAwait(false);
        // Standalone inspection does not elect a broker, so load the recorded
        // cooldown explicitly. This is a disk read, never a Web API probe.
        if (ApiLimit == null) RestoreApiLimit();
        SpotifyLocalReading? local = await LocalMedia.ReadAsync(ct).ConfigureAwait(false);
        int volume = ReconcileVolume(new SpotifySnapshot(false, "", "", "", -1, false, false, "")).Volume;
        return DescribeCapabilities(local, IsConnected, RateLimitRemaining > TimeSpan.Zero, volume);
    }

    internal static SpotifyCapabilityReport DescribeCapabilities(SpotifyLocalReading? local,
        bool connected, bool limited, int volume)
    {
        bool cloud = connected && !limited;
        string reason = !connected ? "personal-account-required" : limited ? "cloud-cooldown" : "";
        SpotifyFeatureCapability Transport(string id, bool native) => new(id, native || cloud,
            local == null ? "spotify-web-api" : "windows-media-session",
            local == null ? "polling" : "events", native ? "local" : "cloud",
            native ? "" : reason.Length > 0 ? reason : "account-permissions-and-local-playback-device-required", Verified: native);
        return new(DateTimeOffset.UtcNow, local != null, connected, limited,
        [
            Transport("playpause", local is { CanPlay: true, CanPause: true }),
            Transport("next", local?.CanNext == true),
            Transport("previous", local?.CanPrevious == true),
            Transport("seek", local is { CanSeek: true, DurationTicks: > 0 }),
            Transport("shuffle", local?.CanShuffle == true),
            Transport("repeat", local?.CanRepeat == true),
            new("volume", cloud, "spotify-web-api", "polling", "cloud", reason, Verified: cloud && volume >= 0),
            new("playlist-context", cloud, "spotify-web-api", "polling", "cloud", reason),
            new("tracks", cloud, "spotify-web-api", "polling", "cloud", reason),
            new("library", cloud, "spotify-web-api", "polling", "cloud", reason),
            new("recommendation-queue-direct-selection", false, "spotify-web-api", "unsupported", "unsupported",
                "no-existing-queue-item-selection-endpoint"),
            new("context-only-realtime", false, "spotify-web-api", "polling", "unsupported",
                "windows-media-session-does-not-report-context")
        ]);
    }
}
