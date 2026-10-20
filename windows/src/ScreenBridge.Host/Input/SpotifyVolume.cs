using System.Text.Json;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    // GSMTC and the Windows mixer cannot report Spotify's own volume. Only
    // visible volume controls request this shared player reading (two/minute
    // at rest, regardless of how many desktop/Android views are connected).
    internal static TimeSpan VolumeReadMaxAge { get; set; } = TimeSpan.FromSeconds(30);
    internal static TimeSpan VolumeCommandQuietTime { get; set; } = TimeSpan.FromMilliseconds(750);
    private sealed record VolumeCommand(int Level, string Device, string Scope, DateTimeOffset SentAt);
    private static VolumeCommand? _volumeCommand;
    private static VolumeCommand? _volumeReadCommand;
    private static readonly object VolumeReadGate = new();
    private static string _volumeObservationScope = "";
    private static bool _volumePlayerAvailable;

    private static string VolumeScope => ApiCacheKey("me/player/volume");
    private static VolumeCommand? PendingVolume => Volatile.Read(ref _volumeCommand) is { } pending
        && pending.Device == _localDeviceId && pending.Scope == VolumeScope
        && DateTimeOffset.UtcNow - pending.SentAt < TimeSpan.FromSeconds(3) ? pending : null;
    private static int? PendingVolumeForLocalDevice => PendingVolume?.Level;
    private static bool VolumeReadReady => PendingVolume is not { } pending
        || DateTimeOffset.UtcNow - pending.SentAt >= VolumeCommandQuietTime;

    private static void PrepareVolumeRead()
    {
        VolumeCommand? pending = Volatile.Read(ref _volumeCommand);
        if (pending == null || pending.Device != _localDeviceId || pending.Scope != VolumeScope
            || DateTimeOffset.UtcNow - pending.SentAt < VolumeCommandQuietTime) return;
        lock (VolumeReadGate)
        {
            if (ReferenceEquals(_volumeReadCommand, pending)) return;
            _volumeReadCommand = pending;
            InvalidatePlaybackReads(includeQueue: false);
        }
    }

    private static bool SupportsDeviceVolume(JsonElement player) =>
        player.TryGetProperty("device", out var device) && device.ValueKind == JsonValueKind.Object
        && (!device.TryGetProperty("supports_volume", out var supported) || supported.ValueKind != JsonValueKind.False)
        && (!device.TryGetProperty("is_restricted", out var restricted) || restricted.ValueKind != JsonValueKind.True);

    private static int DeviceVolume(JsonElement player) => SupportsDeviceVolume(player)
        && player.GetProperty("device").TryGetProperty("volume_percent", out var volume)
        && volume.ValueKind == JsonValueKind.Number && volume.TryGetInt32(out int level)
        && level is >= 0 and <= 100 ? level : -1;

    private static void RecordVolumeCommand(int level) => Volatile.Write(ref _volumeCommand,
        new(level, _localDeviceId, VolumeScope, DateTimeOffset.UtcNow));

    private static string _volumeReason = "";

    /// <summary>
    /// Says why a volume reading is, or is not, there.
    /// </summary>
    /// <remarks>
    /// Volume is the one key that goes blank for four different reasons --
    /// no player read yet, the player is on another device, the account
    /// changed, the device refuses volume -- and from the outside they all
    /// look the same: a fader with nothing in it. Reading correctly in a
    /// fresh process proves nothing about an app that has been running for
    /// an hour, so the running app has to be the one that says which.
    /// Logged only when the answer changes, so a steady state costs nothing.
    /// </remarks>
    private static void NoteVolume(string reason)
    {
        if (Interlocked.Exchange(ref _volumeReason, reason) == reason) return;
        DiagnosticLog.Debug("SpotifyVolumeReading", reason);
    }

    private static SpotifySnapshot ReconcileVolume(SpotifySnapshot snapshot)
    {
        bool local = _volumePlayerAvailable && _volumeObservationScope == VolumeScope
            && !_playerObservedElsewhere && _webPlayer is { } player && IsLocalPlayback(player);
        NoteVolume(local
            ? $"this PC's player says {DeviceVolume(_webPlayer!.Value)}"
                + (SupportsDeviceVolume(_webPlayer!.Value) ? "" : ", and refuses volume")
            : _playerObservedElsewhere ? "Spotify is playing on another device"
            : _webPlayer == null ? "no player read has landed yet"
            : !_volumePlayerAvailable ? "the last player read was not this PC"
            : _volumeObservationScope != VolumeScope ? "the account or API host changed"
            : "the player read is not this PC");
        int actual = local ? DeviceVolume(_webPlayer!.Value) : -1;
        bool supported = local && SupportsDeviceVolume(_webPlayer!.Value);
        DateTimeOffset? observed = local ? _webPlayerObservedAt : null;
        if (PendingVolume is { } pending && _playerObservedElsewhere)
            Interlocked.CompareExchange(ref _volumeCommand, null, pending);
        if (PendingVolume is { } requested)
        {
            // PUT/204 acknowledges a command, not an observed volume. Keep
            // its intent across native playback ticks until a newer read
            // agrees, or the bounded confirmation window expires.
            if (actual == requested.Level && observed >= requested.SentAt)
                Interlocked.CompareExchange(ref _volumeCommand, null, requested);
            else
                return snapshot with { Volume = requested.Level, VolumeQuality = "pending",
                    VolumeObservedAt = null, VolumeSupported = true };
        }
        bool fresh = observed.HasValue && DateTimeOffset.UtcNow - observed.Value <= VolumeReadMaxAge
            && RateLimitRemaining == TimeSpan.Zero
            && !(Volatile.Read(ref _volumeCommand) is { } unverified && unverified.Scope == VolumeScope
                && unverified.Device == _localDeviceId && observed < unverified.SentAt);
        return snapshot with { Volume = actual, VolumeSupported = supported,
            VolumeQuality = actual < 0 ? "unknown" : fresh ? "confirmed" : "stale",
            VolumeObservedAt = observed };
    }
}
