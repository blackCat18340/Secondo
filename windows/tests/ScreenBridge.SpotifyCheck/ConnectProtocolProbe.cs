using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private sealed record ConnectProbeCheck(string Name, string Status, string Detail,
        int? HttpStatus = null, double? ElapsedMs = null, string? Error = null, int? NativeError = null);

    // Opt-in diagnostic only. The default command performs no registration;
    // the explicit state command temporarily registers a non-player observer.
    // Neither sends playback commands, refreshes/writes credentials, adopts a
    // private client identity, or makes public Web API requests.
    // A successful Dealer handshake alone does not verify queue selection.
    private static async Task<int> RunConnectProtocolProbeAsync(string output, bool inspectState = false)
    {
        var checks = new List<ConnectProbeCheck>();
        int discoveryRequests = 0, dealerAttempts = 0;
        bool dealerAuthenticated = false, connectionObserved = false;
        bool credentialsAvailable = false, tokenCurrent = false;
        var state = new ConnectStateProbeResult();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            SpotifySettings settings = SpotifyStore.Load();
            credentialsAvailable = SpotifyClient.IsUserClientId(settings.ClientId)
                && settings.AccessToken.Length > 0;
            tokenCurrent = credentialsAvailable && settings.ExpiresAt > DateTimeOffset.UtcNow;
            checks.Add(new("personal-credentials", credentialsAvailable ? "Pass" : "Blocked",
                credentialsAvailable ? "Using only the user's existing ScreenBridge authorization."
                    : "The user's Spotify authorization is not readable in this execution context."));
            if (credentialsAvailable)
                checks.Add(new("current-access-token", tokenCurrent ? "Pass" : "Blocked",
                    tokenCurrent ? "An unexpired token is available; no refresh is needed."
                        : "The stored token has expired. This read-only probe does not refresh or replace credentials."));

            using var handler = new HttpClientHandler { AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ScreenBridge-Connect-Probe/0.8.1");
            var discoveryTimer = Stopwatch.StartNew();
            discoveryRequests++;
            using var response = await http.GetAsync(
                "https://apresolve.spotify.com/?type=dealer&type=spclient", timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                checks.Add(new("endpoint-discovery", "Blocked", "Unauthenticated endpoint discovery was refused.",
                    (int)response.StatusCode, discoveryTimer.Elapsed.TotalMilliseconds));
                return SaveReport();
            }
            using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
            using JsonDocument endpoints = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token);
            string? dealer = endpoints.RootElement.TryGetProperty("dealer", out var dealers)
                && dealers.ValueKind == JsonValueKind.Array && dealers.GetArrayLength() > 0
                && dealers[0].ValueKind == JsonValueKind.String ? dealers[0].GetString() : null;
            string? spclient = endpoints.RootElement.TryGetProperty("spclient", out var clients)
                && clients.ValueKind == JsonValueKind.Array && clients.GetArrayLength() > 0
                && clients[0].ValueKind == JsonValueKind.String ? clients[0].GetString() : null;
            if (!TryConnectDealerUri(dealer, out Uri? endpoint))
            {
                checks.Add(new("endpoint-discovery", "Blocked", "Discovery did not provide a trusted Spotify Dealer endpoint."));
                return SaveReport();
            }
            checks.Add(new("endpoint-discovery", "Pass", "A Spotify TLS Dealer endpoint was resolved.",
                (int)response.StatusCode, discoveryTimer.Elapsed.TotalMilliseconds));
            if (!tokenCurrent) return SaveReport();

            using var socket = new ClientWebSocket();
            using var socketHttp = new HttpMessageInvoker(new HttpClientHandler { AllowAutoRedirect = false });
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.SetRequestHeader("User-Agent", "ScreenBridge-Connect-Probe/0.8.1");
            var socketTimer = Stopwatch.StartNew();
            // Never log this URI, an exception message, response headers, or a
            // raw Dealer payload: all may contain authorization or account IDs.
            var authenticatedEndpoint = new UriBuilder(endpoint!)
            {
                Query = "access_token=" + Uri.EscapeDataString(settings.AccessToken),
            };
            dealerAttempts++;
            try
            {
                await socket.ConnectAsync(authenticatedEndpoint.Uri, socketHttp, timeout.Token);
                dealerAuthenticated = true;
                checks.Add(new("dealer-authorization", "Pass", "The existing personal token completed the Dealer handshake.",
                    (int)socket.HttpStatusCode, socketTimer.Elapsed.TotalMilliseconds));
            }
            catch (Exception error) when (error is WebSocketException or HttpRequestException or OperationCanceledException)
            {
                int? status = (int)socket.HttpStatusCode > 0 ? (int)socket.HttpStatusCode : null;
                checks.Add(SafeConnectFailure("dealer-authorization", error, status, socketTimer.Elapsed.TotalMilliseconds));
                return SaveReport();
            }

            using var receiveTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            receiveTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            string connectionId = "";
            try
            {
                byte[] buffer = new byte[4096];
                using var message = new MemoryStream();
                while (!connectionObserved && socket.State == WebSocketState.Open)
                {
                    ValueWebSocketReceiveResult part = await socket.ReceiveAsync(buffer.AsMemory(), receiveTimeout.Token);
                    if (part.MessageType == WebSocketMessageType.Close) break;
                    if (message.Length + part.Count > 256 * 1024)
                        throw new InvalidDataException("Dealer message exceeded the probe's size limit.");
                    message.Write(buffer, 0, part.Count);
                    if (!part.EndOfMessage) continue;
                    if (part.MessageType == WebSocketMessageType.Text)
                    {
                        using JsonDocument packet = JsonDocument.Parse(message.ToArray());
                        connectionObserved = HasConnectConnectionNotice(packet.RootElement);
                        if (connectionObserved)
                            connectionId = packet.RootElement.GetProperty("headers").GetProperty("Spotify-Connection-Id").GetString()!;
                    }
                    message.SetLength(0);
                }
            }
            catch (OperationCanceledException) when (receiveTimeout.IsCancellationRequested)
            {
                // No reconnect loop and no inferred authentication failure.
            }
            checks.Add(new("dealer-connection-notice", connectionObserved ? "Pass" : "Blocked",
                connectionObserved ? "A connection notice arrived; its account-specific contents were not recorded."
                    : "No connection notice arrived within the observation window."));
            if (inspectState && connectionObserved)
            {
                if (!TryConnectDealerUri(spclient, out Uri? spclientSocket))
                    checks.Add(new("connect-state-endpoint", "Blocked", "No trusted Spotify state endpoint was resolved."));
                else
                {
                    var stateEndpoint = new UriBuilder(spclientSocket!) { Scheme = "https", Port = 443 }.Uri;
                    state = await ReadConnectStateProbeAsync(http, stateEndpoint, settings, connectionId, checks, timeout.Token);
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or WebSocketException
            or OperationCanceledException or JsonException or InvalidDataException)
        {
            checks.Add(SafeConnectFailure("connect-prerequisites", error,
                error is HttpRequestException request && request.StatusCode.HasValue ? (int)request.StatusCode : null));
        }
        return SaveReport();

        int SaveReport()
        {
            checks.Add(new("existing-queue-direct-selection", "NotTested",
                inspectState ? "State inspection sent no playback commands. Existing-queue selection and preservation remain unverified."
                    : "No controller was registered and no playback command was sent. Queue preservation is not verified."));
            var report = new
            {
                Schema = 2, Scope = inspectState ? "live-personal-connect-state" : "live-personal-connect-read-only",
                CompletedAt = DateTimeOffset.UtcNow,
                Status = checks.Any(check => check.Status == "Rejected") ? "Rejected"
                    : checks.Any(check => check.Status == "Blocked") ? "Blocked" : "Incomplete",
                CredentialsAvailable = credentialsAvailable, TokenCurrent = tokenCurrent,
                DealerAuthenticated = dealerAuthenticated, ConnectionObserved = connectionObserved,
                StateReadVerified = state.StateReadVerified, ObserverInactive = state.ObserverInactive,
                State = state.Snapshot,
                QueueSelectionVerified = false, QueuePreservationVerified = false,
                Requests = new { Discovery = discoveryRequests, DealerHandshakes = dealerAttempts,
                    PublicWebApi = 0, TokenRefresh = 0, DeviceRegistration = state.RegistrationAttempts,
                    DeviceDeactivation = state.DeactivationAttempts, PlaybackCommands = 0 },
                CredentialsWritten = false, SpotifyClientModified = false, Checks = checks,
            };
            string path = Path.GetFullPath(output);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            Console.WriteLine(json);
            return 2; // Not an acceptance pass, even if authorization succeeded.
        }
    }

    private static bool TryConnectDealerUri(string? authority, out Uri? endpoint)
    {
        endpoint = null;
        if (string.IsNullOrWhiteSpace(authority)
            || !Uri.TryCreate("wss://" + authority, UriKind.Absolute, out Uri? candidate)
            || candidate.UserInfo.Length > 0 || candidate.Port != 443
            || candidate.AbsolutePath != "/" || candidate.Query.Length > 0 || candidate.Fragment.Length > 0
            || !candidate.IdnHost.EndsWith(".spotify.com", StringComparison.OrdinalIgnoreCase)) return false;
        endpoint = candidate;
        return true;
    }

    private static bool HasConnectConnectionNotice(JsonElement packet) =>
        packet.ValueKind == JsonValueKind.Object
        && packet.TryGetProperty("uri", out JsonElement uri) && uri.ValueKind == JsonValueKind.String
        && uri.GetString()?.StartsWith("hm://pusher/v1/connections/", StringComparison.Ordinal) == true
        && packet.TryGetProperty("headers", out JsonElement headers) && headers.ValueKind == JsonValueKind.Object
        && headers.TryGetProperty("Spotify-Connection-Id", out JsonElement id)
        && id.ValueKind == JsonValueKind.String && id.GetString()?.Length > 0;

    private static ConnectProbeCheck SafeConnectFailure(string name, Exception error,
        int? status = null, double? elapsedMs = null)
    {
        SocketException? socket = null;
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
            if (cause is SocketException native) socket = native;
        return new(name, status is 401 or 403 ? "Rejected" : "Blocked",
            status is 401 or 403 ? "Spotify refused the existing authorization; no alternative identity was tried."
                : "The transport or prerequisites did not complete; this is not proof of an authorization rejection.",
            status, elapsedMs, error.GetType().Name, socket?.NativeErrorCode);
    }

    private static void ConnectProbeContractChecks()
    {
        Check("Connect accepts a Spotify TLS endpoint", TryConnectDealerUri("gew1-dealer.spotify.com:443", out _));
        foreach (string rejected in new[] { "spotify.com.evil.test", "evilspotify.com", "127.0.0.1:443",
            "user@dealer.spotify.com", "dealer.spotify.com:80", "dealer.spotify.com/other",
            "dealer.spotify.com?access_token=secret", "dealer.spotify.com#other" })
            Check("Connect rejects untrusted or credential-bearing endpoint " + rejected,
                !TryConnectDealerUri(rejected, out _));
        using JsonDocument notice = JsonDocument.Parse("""
            {"uri":"hm://pusher/v1/connections/fixture","headers":{"Spotify-Connection-Id":"private-fixture"}}
            """);
        Check("Connect recognizes a connection notice without retaining its ID", HasConnectConnectionNotice(notice.RootElement));
        var failure = SafeConnectFailure("fixture", new HttpRequestException("Bearer secret-token"), 403);
        string json = JsonSerializer.Serialize(failure);
        Check("Connect reports authorization refusal without disclosing exception text",
            failure.Status == "Rejected" && !json.Contains("secret-token"));
        Check("Connect does not label a blocked socket as an account authorization failure",
            SafeConnectFailure("fixture", new WebSocketException("private-url")).Status == "Blocked");
        ConnectStateContractChecks();
    }
}
