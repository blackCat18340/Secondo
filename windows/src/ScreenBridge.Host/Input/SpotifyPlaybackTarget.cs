using System.Net;
using System.Text.Json;

using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal static partial class SpotifyClient
{
    private sealed record DesktopDevice(string Id, bool Active);
    private static string _localDeviceApiBase = string.Empty;
    internal static TimeSpan DeviceDiscoveryReadMaxAge { get; set; } = TimeSpan.FromSeconds(1);

    private static void StartLocalPlayer()
    {
        _localDeviceId = string.Empty;
        ApiReads.Invalidate(key => CachedApiPath(key) == "me/player/devices");
        InvalidatePlaybackReads(includeQueue: true);
        _webPlayer = null;
        _webPlayerObservedAt = null;
        _volumeCommand = null;
        _volumePlayerAvailable = false;
        DesktopApp.Start();
    }

    private static string AimAtLocalDevice(string path)
    {
        if (_localDeviceId.Length == 0)
            throw new InvalidOperationException("The Spotify player on this PC is not ready.");
        string[] parts = path.Split('?', 2);
        string query = parts.Length > 1
            ? string.Join('&', parts[1].Split('&').Where(value => !value.StartsWith("device_id=", StringComparison.Ordinal)))
            : string.Empty;
        return parts[0] + "?" + (query.Length > 0 ? query + "&" : string.Empty)
            + "device_id=" + Uri.EscapeDataString(_localDeviceId);
    }

    private static DesktopDevice? LocalDevice(JsonElement? listed)
    {
        if (listed is not JsonElement root
            || !root.TryGetProperty("devices", out JsonElement devices)
            || devices.ValueKind != JsonValueKind.Array)
            return null;
        foreach (JsonElement device in devices.EnumerateArray())
        {
            if (!device.TryGetProperty("id", out JsonElement id)
                || id.GetString() is not string value || value.Length == 0
                || !device.TryGetProperty("type", out JsonElement type)
                || !string.Equals(type.GetString(), "computer", StringComparison.OrdinalIgnoreCase)
                || device.TryGetProperty("is_restricted", out JsonElement locked) && locked.ValueKind == JsonValueKind.True)
                continue;
            bool known = value.Equals(_localDeviceId, StringComparison.Ordinal);
            bool named = device.TryGetProperty("name", out JsonElement name)
                && string.Equals(name.GetString(), DesktopApp.DeviceName, StringComparison.OrdinalIgnoreCase);
            if (known || named)
                return new DesktopDevice(value,
                    device.TryGetProperty("is_active", out JsonElement active) && active.ValueKind == JsonValueKind.True);
        }
        return null;
    }

    private static bool IsLocalPlayback(JsonElement player)
    {
        if (!player.TryGetProperty("device", out JsonElement device) || device.ValueKind != JsonValueKind.Object)
            return false;
        if (device.TryGetProperty("id", out JsonElement id) && id.GetString() is string value
            && value.Length > 0 && value.Equals(_localDeviceId, StringComparison.Ordinal))
            return true;
        return device.TryGetProperty("name", out JsonElement name)
            && string.Equals(name.GetString(), DesktopApp.DeviceName, StringComparison.OrdinalIgnoreCase)
            && device.TryGetProperty("type", out JsonElement type)
            && string.Equals(type.GetString(), "computer", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Makes sure this PC is the device Spotify will act on.
    /// </summary>
    /// <param name="willPlay">
    /// The caller is about to send a play command naming this device, so the
    /// hand-over below is skipped.
    /// </param>
    /// <remarks>
    /// The hand-over exists for commands that cannot name a device -- it has
    /// to be sent with play:false, because play:true would start something
    /// nobody asked for. That leaves the Spotify desktop app registered as
    /// the active device with nothing loaded on it, and Spotify then answers
    /// every command with "disallowed": there is nothing to resume, skip or
    /// hand over. Observed on 2026-10-10: one device, active, item null,
    /// context null, all five actions disallowed, and playback dead.
    ///
    /// A play command does not need it. "device_id" on /me/player/play both
    /// targets and activates the device, in one request that always has
    /// something to play -- so for those callers the hand-over is a round
    /// trip whose only effect is the window where playback is stopped.
    /// </remarks>
    private static async Task EnsureLocalPlayerAsync(string token, CancellationToken cancellationToken,
        bool reuseKnownDevice = false, bool willPlay = false)
    {
        if (!DesktopApp.IsRunning)
        {
            StartLocalPlayer();
        }
        else if (reuseKnownDevice && _localDeviceId.Length > 0 && _localDeviceApiBase == ApiBase
            && (!_playerObservedElsewhere || willPlay))
            return;
        DateTimeOffset deadline = DateTimeOffset.UtcNow + StartupTimeout;
        DesktopDevice? local;
        do
        {
            local = LocalDevice(await GetAsync("me/player/devices", token, cancellationToken,
                DeviceDiscoveryReadMaxAge).ConfigureAwait(false));
            if (local != null) break;
            if (DateTimeOffset.UtcNow >= deadline)
                throw new InvalidOperationException(
                    "Spotify opened, but this PC is not available on the connected account. Sign in to the same Spotify account on this PC, then try again.");
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }
        while (true);
        _localDeviceId = local.Id;
        _localDeviceApiBase = ApiBase;
        if (local.Active || willPlay) return;

        // This is the only thing ScreenBridge does that stops playback on
        // purpose, and it only runs when Spotify says this PC is not the
        // active device. If music stops when someone picks a song, this
        // line having run is the first thing to check.
        DiagnosticLog.Debug("SpotifyTransfer",
            "This PC (" + local.Id + ") was not the active device; taking playback over.");
        string body = JsonSerializer.Serialize(new { device_ids = new[] { local.Id }, play = false });
        (HttpStatusCode status, string said) = await TrySendAsync(HttpMethod.Put, "me/player", token,
            body, cancellationToken).ConfigureAwait(false);
        if (!Accepted(status))
            throw new InvalidOperationException(Explain(status, said));

        // A paused player can remain inactive until its first play command.
        // The command itself always includes this PC's device ID.
        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
    }
}
