using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.Protocol;

namespace ScreenBridge.App;

internal sealed class NetworkPairingService
{
    private readonly string _address;
    private readonly int _port;

    internal NetworkPairingService(string address, int port)
    {
        _address = address;
        _port = port;
    }

    internal async Task<PairingCredential> PairAsync(
        string hostId,
        string existingToken,
        Func<PairingChallenge, PairingDecision?> showChallenge,
        CancellationToken cancellationToken)
    {
        byte[] hostNonce = NetworkSecurity.CreateNonce();
        using ECDiffieHellman hostKey = ECDiffieHellman.Create(
            ECCurve.NamedCurves.nistP256);
        byte[] hostPublicKey = hostKey.ExportSubjectPublicKeyInfo();
        byte[] token = string.IsNullOrWhiteSpace(existingToken)
            ? Array.Empty<byte>()
            : NetworkSecurity.DecodePairingToken(existingToken);
        byte[] authProof = token.Length == 0
            ? Array.Empty<byte>()
            : NetworkSecurity.ComputeHostProof(
                token,
                hostId,
                hostNonce);

        try
        {
            using TcpClient client = await ConnectAsync(cancellationToken);
            await using NetworkStream stream = client.GetStream();
            using var writer = new PacketWriter(stream);
            using var reader = new PacketReader(stream);
            byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
            {
                host = Environment.MachineName,
                hostId,
                purpose = "pair",
                version = "0.6.0",
                transport = "network",
                security = NetworkSecurity.PairingScheme,
                hostNonce = Convert.ToBase64String(hostNonce),
                hostPublicKey = Convert.ToBase64String(hostPublicKey),
                authProof = authProof.Length == 0
                    ? string.Empty
                    : Convert.ToBase64String(authProof),
            });
            await writer.WriteAsync(
                PacketType.Hello,
                hello,
                PacketFlags.None,
                cancellationToken);

            Packet response = await ReadWithTimeoutAsync(
                reader,
                TimeSpan.FromSeconds(10),
                cancellationToken);
            if (response.Type == PacketType.PairingResult)
            {
                return ParseAuthenticatedResult(
                    response.Payload,
                    hostId,
                    existingToken,
                    token,
                    hostNonce);
            }
            if (response.Type != PacketType.PairingRequired)
            {
                throw new InvalidDataException(
                    "Android returned an unexpected packet during "
                    + $"network pairing: {response.Type}.");
            }

            PairingHandshake handshake = ParseHandshake(
                response.Payload,
                hostId,
                hostNonce,
                hostPublicKey,
                hostKey);
            try
            {
                PairingDecision? decision = showChallenge(
                    handshake.Challenge);
                if (decision == null)
                {
                    throw new PairingCancelledException();
                }
                byte[] confirmation =
                    NetworkSecurity.ComputePairingConfirmation(
                        handshake.Keys.ConfirmationKey,
                        handshake.Transcript);
                byte[] confirmationPayload =
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        requestId = handshake.Challenge.RequestId,
                        code = handshake.Challenge.Code,
                        rememberDevice = decision.RememberDevice,
                        confirmationProof =
                            Convert.ToBase64String(confirmation),
                    });
                await writer.WriteAsync(
                    PacketType.PairingConfirm,
                    confirmationPayload,
                    PacketFlags.None,
                    cancellationToken);

                Packet result = await ReadWithTimeoutAsync(
                    reader,
                    TimeSpan.FromSeconds(
                        handshake.Challenge.ExpiresInSeconds + 10),
                    cancellationToken);
                if (result.Type != PacketType.PairingResult)
                {
                    throw new InvalidDataException(
                        "Android returned an unexpected packet after "
                        + "network pairing confirmation: "
                        + $"{result.Type}.");
                }
                return ParseSecurePairingResult(
                    result.Payload,
                    hostId,
                    handshake,
                    decision.RememberDevice);
            }
            finally
            {
                handshake.Clear();
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(token);
            CryptographicOperations.ZeroMemory(authProof);
        }
    }

    private async Task<TcpClient> ConnectAsync(
        CancellationToken cancellationToken)
    {
        IPAddress address = IPAddress.Parse(_address);
        var client = new TcpClient(AddressFamily.InterNetwork)
        {
            NoDelay = true,
            ReceiveBufferSize = 64 * 1024,
            SendBufferSize = 64 * 1024,
        };
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await client.ConnectAsync(address, _port, timeout.Token);
            return client;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException(
                "The Android ScreenBridge receiver did not answer. "
                + "Make sure the app is open and both devices are "
                + "on the same local network.");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<Packet> ReadWithTimeoutAsync(
        PacketReader reader,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            return await reader.ReadAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "Android ScreenBridge did not complete pairing in time.");
        }
    }

    private static PairingHandshake ParseHandshake(
        byte[] payload,
        string hostId,
        byte[] hostNonce,
        byte[] hostPublicKey,
        ECDiffieHellman hostKey)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        RequireSecurity(root);
        string deviceId = RequiredString(root, "deviceId");
        string deviceName = RequiredString(root, "deviceName");
        byte[] deviceNonce = RequiredBase64(
            root,
            "deviceNonce",
            NetworkSecurity.NonceSize);
        byte[] devicePublicKey = RequiredBase64(
            root,
            "devicePublicKey",
            expectedLength: 0);
        byte[] sharedSecret;
        using (ECDiffieHellman peer = ECDiffieHellman.Create())
        {
            peer.ImportSubjectPublicKeyInfo(
                devicePublicKey,
                out int bytesRead);
            if (bytesRead != devicePublicKey.Length)
            {
                throw new InvalidDataException(
                    "Android returned a malformed pairing public key.");
            }
            sharedSecret = hostKey.DeriveRawSecretAgreement(
                peer.PublicKey);
        }

        byte[] transcript = NetworkSecurity.BuildPairingTranscript(
            hostId,
            deviceId,
            hostNonce,
            hostPublicKey,
            deviceNonce,
            devicePublicKey);
        NetworkPairingKeys keys;
        try
        {
            keys = NetworkSecurity.DerivePairingKeys(
                sharedSecret,
                transcript);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sharedSecret);
        }
        string code = NetworkSecurity.ComputePairingCode(
            keys.CodeKey,
            transcript);
        string androidCode = RequiredString(root, "code");
        if (!NetworkSecurity.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(code),
                System.Text.Encoding.ASCII.GetBytes(androidCode)))
        {
            throw new UnauthorizedAccessException(
                "The Android pairing identity changed during the handshake.");
        }
        int expiresInSeconds = root.TryGetProperty(
                "expiresInSeconds",
                out JsonElement expiry)
            ? Math.Clamp(expiry.GetInt32(), 30, 180)
            : 120;
        return new PairingHandshake(
            new PairingChallenge(
                RequiredString(root, "requestId"),
                code,
                deviceId,
                deviceName,
                expiresInSeconds),
            transcript,
            keys);
    }

    private static PairingCredential ParseAuthenticatedResult(
        byte[] payload,
        string hostId,
        string existingToken,
        byte[] token,
        byte[] hostNonce)
    {
        if (token.Length != NetworkSecurity.KeySize
            || string.IsNullOrWhiteSpace(existingToken))
        {
            throw new UnauthorizedAccessException(
                "Android claimed an existing pairing that Windows "
                + "cannot authenticate.");
        }
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        RequireApproval(root);
        RequireSecurity(root);
        string deviceId = RequiredString(root, "deviceId");
        byte[] deviceNonce = RequiredBase64(
            root,
            "deviceNonce",
            NetworkSecurity.NonceSize);
        byte[] proof = RequiredBase64(
            root,
            "deviceProof",
            32);
        byte[] expected = NetworkSecurity.ComputeDeviceProof(
            token,
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
        if (!NetworkSecurity.FixedTimeEquals(expected, proof))
        {
            throw new UnauthorizedAccessException(
                "The Android device could not authenticate its pairing.");
        }
        return new PairingCredential(
            hostId,
            existingToken,
            deviceId,
            RequiredString(root, "deviceName"),
            OptionalBoolean(root, "rememberedHost"),
            true);
    }

    private static PairingCredential ParseSecurePairingResult(
        byte[] payload,
        string hostId,
        PairingHandshake handshake,
        bool rememberDevice)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        RequireApproval(root);
        RequireSecurity(root);
        string deviceId = RequiredString(root, "deviceId");
        if (!deviceId.Equals(
                handshake.Challenge.DeviceId,
                StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException(
                "The Android identity changed during pairing.");
        }

        byte[] nonce = RequiredBase64(
            root,
            "tokenNonce",
            NetworkSecurity.GcmNonceSize);
        byte[] encryptedToken = RequiredBase64(
            root,
            "encryptedPairingToken",
            expectedLength: 0);
        byte[] proof = RequiredBase64(
            root,
            "resultProof",
            32);
        byte[] expected =
            NetworkSecurity.ComputePairingResultProof(
                handshake.Keys.ResultKey,
                handshake.Transcript,
                nonce,
                encryptedToken);
        if (!NetworkSecurity.FixedTimeEquals(expected, proof))
        {
            throw new UnauthorizedAccessException(
                "The Android pairing result could not be authenticated.");
        }
        byte[] token = NetworkSecurity.DecryptPairingToken(
            handshake.Keys.TokenKey,
            nonce,
            handshake.Transcript,
            encryptedToken);
        try
        {
            if (token.Length != NetworkSecurity.KeySize)
            {
                throw new InvalidDataException(
                    "Android returned an invalid pairing token.");
            }
            return new PairingCredential(
                hostId,
                Convert.ToBase64String(token),
                deviceId,
                RequiredString(root, "deviceName"),
                OptionalBoolean(root, "rememberedHost"),
                rememberDevice);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(token);
        }
    }

    private static void RequireApproval(JsonElement root)
    {
        bool approved = root.TryGetProperty(
                "approved",
                out JsonElement approval)
            && approval.ValueKind is JsonValueKind.True
                or JsonValueKind.False
            && approval.GetBoolean();
        if (approved)
        {
            return;
        }
        string reason = OptionalString(root, "reason");
        throw new UnauthorizedAccessException(
            string.IsNullOrWhiteSpace(reason)
                ? "The Android device declined ScreenBridge pairing."
                : reason);
    }

    private static void RequireSecurity(JsonElement root)
    {
        if (!OptionalString(root, "security").Equals(
                NetworkSecurity.PairingScheme,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Android does not support secure ScreenBridge pairing.");
        }
    }

    private static byte[] RequiredBase64(
        JsonElement root,
        string name,
        int expectedLength)
    {
        string value = RequiredString(root, name);
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(value);
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(
                $"Android returned invalid Base64 for {name}.",
                error);
        }
        if ((expectedLength > 0 && decoded.Length != expectedLength)
            || (expectedLength == 0
                && decoded.Length is < 16 or > 1_024))
        {
            throw new InvalidDataException(
                $"Android returned an invalid {name} length.");
        }
        return decoded;
    }

    private static string RequiredString(
        JsonElement root,
        string name)
    {
        string value = OptionalString(root, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException(
                $"Android did not provide {name}.")
            : value;
    }

    private static string OptionalString(
        JsonElement root,
        string name)
    {
        return root.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.String
                ? property.GetString() ?? string.Empty
                : string.Empty;
    }

    private static bool OptionalBoolean(
        JsonElement root,
        string name)
    {
        return root.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.True;
    }

    private sealed record PairingHandshake(
        PairingChallenge Challenge,
        byte[] Transcript,
        NetworkPairingKeys Keys)
    {
        internal void Clear()
        {
            CryptographicOperations.ZeroMemory(Transcript);
            CryptographicOperations.ZeroMemory(Keys.CodeKey);
            CryptographicOperations.ZeroMemory(Keys.ConfirmationKey);
            CryptographicOperations.ZeroMemory(Keys.TokenKey);
            CryptographicOperations.ZeroMemory(Keys.ResultKey);
        }
    }
}
