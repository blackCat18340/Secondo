using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private sealed class ConnectStateProbeResult
    {
        public int RegistrationAttempts { get; set; }
        public int DeactivationAttempts { get; set; }
        public bool StateReadVerified { get; set; }
        public bool ObserverInactive { get; set; }
        public ConnectStateSnapshot? Snapshot { get; set; }
    }

    private sealed record ConnectQueueEntry(int Index, string Uri, string Uid, string Provider,
        string Title, string Artist, bool TapAllowed);

    // Deliberately excludes account identifiers, connection IDs, session IDs,
    // device IDs, public IP addresses, tokens, and unfiltered metadata maps.
    private sealed record ConnectStateSnapshot(bool ActiveDevicePresent, string ActiveDeviceName,
        int ActiveDeviceType, bool ActiveNameMatchesThisComputer, bool ContextPresent,
        string ContextUri, bool QueueRevisionPresent, bool Playing, bool Paused,
        bool RemoteControlAllowed, bool QueueTapAllowed, ConnectQueueEntry? Current,
        int PreviousCount, int NextCount, int NextWithUid, IReadOnlyList<ConnectQueueEntry> Next);

    private static async Task<ConnectStateProbeResult> ReadConnectStateProbeAsync(HttpClient http,
        Uri endpoint, SpotifySettings settings, string connectionId, List<ConnectProbeCheck> checks,
        CancellationToken ct)
    {
        var result = new ConnectStateProbeResult();
        string observerId = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
        bool registrationMayExist = false;
        try
        {
            using var request = CreateConnectStateRequest(HttpMethod.Put, endpoint,
                "connect-state/v1/devices/" + observerId, settings.AccessToken, connectionId);
            request.Content = new ByteArrayContent(ConnectWire.ObserverRegistration(observerId, settings.ClientId));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-protobuf"));
            result.RegistrationAttempts++;
            registrationMayExist = true;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                // Authentication/validation rejections cannot have registered
                // the device. A server failure is ambiguous, so still clean up.
                registrationMayExist = response.StatusCode is not (HttpStatusCode.Unauthorized
                    or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest);
                checks.Add(new("observer-registration", response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? "Rejected" : "Blocked", "Spotify did not accept observer registration with the user's existing authorization.",
                    (int)response.StatusCode));
                return result;
            }
            checks.Add(new("observer-registration", "Pass",
                "A non-player, inactive observer was registered using only the user's Client ID.", (int)response.StatusCode));
            using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            byte[] payload = await ReadBoundedConnectBodyAsync(stream, ct);
            result.Snapshot = ConnectWire.StateSnapshot(payload, Environment.MachineName);
            result.StateReadVerified = result.Snapshot.ActiveDevicePresent
                && result.Snapshot.Current is { Uri.Length: > 0 };
            checks.Add(new("connect-player-state", result.StateReadVerified ? "Pass" : "Blocked",
                result.StateReadVerified ? "The Connect cluster includes an active device and a current track."
                    : "The response has no active playback snapshot; no playback was started."));
            checks.Add(new("existing-queue-uids", result.Snapshot.NextWithUid > 0 ? "Pass" : "Blocked",
                result.Snapshot.NextWithUid > 0 ? "Upcoming tracks have queue item UIDs; selection is not yet tested."
                    : "No upcoming queue item with a UID was exposed."));
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            checks.Add(SafeConnectFailure("connect-state-inspection", error,
                error is HttpRequestException request && request.StatusCode.HasValue ? (int)request.StatusCode : null));
        }
        finally
        {
            if (registrationMayExist)
            {
                using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    using var cleanup = CreateConnectStateRequest(HttpMethod.Put, endpoint,
                        "connect-state/v1/devices/" + observerId + "/inactive?notify=false", settings.AccessToken, connectionId);
                    result.DeactivationAttempts++;
                    using var response = await http.SendAsync(cleanup, cleanupTimeout.Token);
                    result.ObserverInactive = response.StatusCode == HttpStatusCode.NoContent;
                    checks.Add(new("observer-deactivation", result.ObserverInactive ? "Pass" : "Blocked",
                        result.ObserverInactive ? "The temporary observer was marked inactive."
                            : "Observer deactivation was not confirmed; the Dealer connection is being closed.", (int)response.StatusCode));
                }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
                {
                    checks.Add(SafeConnectFailure("observer-deactivation", error));
                }
            }
        }
        return result;
    }

    private static HttpRequestMessage CreateConnectStateRequest(HttpMethod method, Uri endpoint,
        string path, string token, string connectionId)
    {
        var request = new HttpRequestMessage(method, new Uri(endpoint, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Spotify-Connection-Id", connectionId);
        return request;
    }

    private static async Task<byte[]> ReadBoundedConnectBodyAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        int count;
        while ((count = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > ConnectWire.MaximumBytes)
                throw new InvalidDataException("Connect response exceeded the probe's size limit.");
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    private static void ConnectStateContractChecks()
    {
        byte[] registration = ConnectWire.ObserverRegistration("fixture-observer", UserClientId);
        var request = ConnectWire.Read(registration);
        var device = ConnectWire.Read(ConnectWire.Bytes(request, 2));
        var info = ConnectWire.Read(ConnectWire.Bytes(device, 1));
        var capabilities = ConnectWire.Read(ConnectWire.Bytes(info, 4));
        Check("Connect registration uses the user's Client ID", ConnectWire.Text(info, 13) == UserClientId);
        Check("Connect observer cannot become an active player", ConnectWire.Number(request, 4) == 0
            && ConnectWire.Number(info, 1) == 0 && ConnectWire.Number(capabilities, 2) == 0
            && ConnectWire.Number(info, 7) == 102);
        Check("Connect observer is hidden and requests full playback state", ConnectWire.Number(capabilities, 12) == 1
            && ConnectWire.Number(capabilities, 22) == 1);
        var fixtureTrack = new ConnectWire.Writer().Text(1, "spotify:track:fixture").Text(2, "fixture-uid")
            .Message(3, new ConnectWire.Writer().Text(1, "title").Text(2, "Fixture title").Build()).Build();
        byte[] fixturePlayer = new ConnectWire.Writer().Text(2, "spotify:playlist:fixture")
            .Message(7, fixtureTrack).UInt(12, 1).Message(20, fixtureTrack).Text(24, "revision").Build();
        byte[] fixtureDevice = new ConnectWire.Writer().Text(3, "Fixture PC").UInt(7, 1).Build();
        byte[] fixtureCluster = new ConnectWire.Writer().Text(2, "fixture-private-device-id")
            .Message(3, fixturePlayer).Message(4, new ConnectWire.Writer().Text(1, "fixture-private-device-id")
                .Message(2, fixtureDevice).Build()).Build();
        ConnectStateSnapshot state = ConnectWire.StateSnapshot(fixtureCluster, "Fixture PC");
        Check("Connect reads current track, queue UID and context without a Web API lookup",
            state.Current?.Title == "Fixture title" && state.NextWithUid == 1 && state.QueueRevisionPresent
            && state.ContextUri == "spotify:playlist:fixture" && state.ActiveNameMatchesThisComputer);
        string report = System.Text.Json.JsonSerializer.Serialize(state);
        Check("Connect state report omits private device identifiers and unfiltered payloads",
            !report.Contains("fixture-private-device-id"));
        foreach (byte[] malformed in new[] { new byte[] { 0x80 }, new byte[] { 0x0a, 0x7f, 0x01 }, new byte[] { 0x0f } })
        {
            bool refused = false;
            try { _ = ConnectWire.Read(malformed); }
            catch (InvalidDataException) { refused = true; }
            Check("Connect rejects truncated or unsupported protobuf wire data", refused);
        }
    }
}
