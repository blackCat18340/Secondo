using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.Protocol;

namespace ScreenBridge.App;

internal sealed class NetworkUpdateService
{
    private readonly string _address;
    private readonly int _port;

    internal NetworkUpdateService(string address, int port)
    {
        _address = address;
        _port = port;
    }

    internal async Task SendAsync(
        string hostId,
        string pairingToken,
        string apkPath,
        CancellationToken cancellationToken)
    {
        var package = new FileInfo(apkPath);
        if (!package.Exists)
        {
            throw new FileNotFoundException(
                "The packaged Android APK was not found.",
                apkPath);
        }
        if (package.Length <= 0
            || package.Length > ProtocolConstants.MaxPayloadSize)
        {
            throw new InvalidDataException(
                "The packaged Android APK exceeds the update limit.");
        }

        byte[] token =
            NetworkSecurity.DecodePairingToken(pairingToken);
        byte[] hostNonce = NetworkSecurity.CreateNonce();
        byte[] hostProof = NetworkSecurity.ComputeHostProof(
            token,
            hostId,
            hostNonce);
        NetworkSessionKeys? sessionKeys = null;
        try
        {
            await Task.Delay(
                    TimeSpan.FromMilliseconds(350),
                    cancellationToken)
                .ConfigureAwait(false);
            using TcpClient client = await ConnectAsync(
                    cancellationToken)
                .ConfigureAwait(false);
            await using NetworkStream stream = client.GetStream();
            using var writer = new PacketWriter(stream);
            using var reader = new PacketReader(stream);

            byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
            {
                host = Environment.MachineName,
                hostId,
                purpose = "update",
                version = AndroidPairingService.PackagedVersionName,
                transport = "network",
                security = NetworkSecurity.SessionScheme,
                hostNonce = Convert.ToBase64String(hostNonce),
                authProof = Convert.ToBase64String(hostProof),
                updateVersionCode =
                    AndroidPairingService.PackagedVersionCode,
                updateVersionName =
                    AndroidPairingService.PackagedVersionName,
            });
            await writer.WriteAsync(
                    PacketType.Hello,
                    hello,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);

            Packet capabilities = await ReadWithTimeoutAsync(
                    reader,
                    TimeSpan.FromSeconds(10),
                    cancellationToken)
                .ConfigureAwait(false);
            if (capabilities.Type == PacketType.PairingRequired)
            {
                throw new UnauthorizedAccessException(
                    "The Android device requires ScreenBridge pairing "
                    + "before a Wi-Fi update.");
            }
            if (capabilities.Type != PacketType.Capabilities)
            {
                throw new InvalidDataException(
                    "The Android device does not support direct Wi-Fi "
                    + "updates.");
            }

            using JsonDocument response = JsonDocument.Parse(
                capabilities.Payload);
            sessionKeys = AuthenticateCapabilities(
                response.RootElement,
                hostId,
                token,
                hostNonce);
            writer.EnableEncryption(
                sessionKeys.HostToDeviceControlKey);
            reader.EnableEncryption(
                sessionKeys.DeviceToHostControlKey);

            byte[] packageData = await File.ReadAllBytesAsync(
                    apkPath,
                    cancellationToken)
                .ConfigureAwait(false);
            try
            {
                await writer.WriteAsync(
                        PacketType.UpdatePackage,
                        packageData,
                        PacketFlags.None,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(packageData);
            }

            Packet result = await ReadWithTimeoutAsync(
                    reader,
                    TimeSpan.FromSeconds(30),
                    cancellationToken)
                .ConfigureAwait(false);
            if (result.Type != PacketType.UpdateResult)
            {
                throw new InvalidDataException(
                    "Android did not return an update result.");
            }
            RequireAcceptedResult(result.Payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(token);
            CryptographicOperations.ZeroMemory(hostNonce);
            CryptographicOperations.ZeroMemory(hostProof);
            if (sessionKeys != null)
            {
                CryptographicOperations.ZeroMemory(
                    sessionKeys.HostToDeviceControlKey);
                CryptographicOperations.ZeroMemory(
                    sessionKeys.DeviceToHostControlKey);
                CryptographicOperations.ZeroMemory(
                    sessionKeys.VideoKey);
            }
        }
    }

    private async Task<TcpClient> ConnectAsync(
        CancellationToken cancellationToken)
    {
        IPAddress address = IPAddress.Parse(_address);
        var client = new TcpClient(AddressFamily.InterNetwork)
        {
            NoDelay = true,
            ReceiveBufferSize = 256 * 1024,
            SendBufferSize = 256 * 1024,
        };
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await client.ConnectAsync(address, _port, timeout.Token)
                .ConfigureAwait(false);
            return client;
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            client.Dispose();
            throw new TimeoutException(
                "The Android device did not accept the Wi-Fi update "
                + "connection.");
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
            return await reader
                .ReadAsync(timeoutSource.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "Android did not complete the Wi-Fi update in time.");
        }
    }

    private static NetworkSessionKeys AuthenticateCapabilities(
        JsonElement root,
        string hostId,
        ReadOnlySpan<byte> pairingToken,
        ReadOnlySpan<byte> hostNonce)
    {
        string security = RequiredString(root, "security");
        if (!security.Equals(
                NetworkSecurity.SessionScheme,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Android did not authorize a secure update session.");
        }
        string deviceId = RequiredString(root, "deviceId");
        byte[] deviceNonce = RequiredBase64(
            root,
            "deviceNonce",
            NetworkSecurity.NonceSize);
        byte[] deviceProof = RequiredBase64(
            root,
            "deviceProof",
            32);
        byte[] expected = NetworkSecurity.ComputeDeviceProof(
            pairingToken,
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
        try
        {
            if (!NetworkSecurity.FixedTimeEquals(
                    expected,
                    deviceProof))
            {
                throw new UnauthorizedAccessException(
                    "The Android device could not authenticate the "
                    + "Wi-Fi update session.");
            }
            return NetworkSecurity.DeriveSessionKeys(
                pairingToken,
                hostId,
                deviceId,
                hostNonce,
                deviceNonce);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(deviceNonce);
            CryptographicOperations.ZeroMemory(deviceProof);
            CryptographicOperations.ZeroMemory(expected);
        }
    }

    private static void RequireAcceptedResult(byte[] payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        bool accepted = root.TryGetProperty(
                "accepted",
                out JsonElement value)
            && value.ValueKind is JsonValueKind.True;
        if (accepted)
        {
            return;
        }
        string reason = root.TryGetProperty(
                "reason",
                out JsonElement reasonValue)
            && reasonValue.ValueKind == JsonValueKind.String
                ? reasonValue.GetString() ?? string.Empty
                : string.Empty;
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(reason)
                ? "Android rejected the Wi-Fi update."
                : reason);
    }

    private static string RequiredString(
        JsonElement root,
        string name)
    {
        if (!root.TryGetProperty(name, out JsonElement value)
            || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException(
                $"Android did not provide {name}.");
        }
        return value.GetString()!;
    }

    private static byte[] RequiredBase64(
        JsonElement root,
        string name,
        int expectedLength)
    {
        string encoded = RequiredString(root, name);
        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(encoded);
        }
        catch (FormatException error)
        {
            throw new InvalidDataException(
                $"Android returned invalid Base64 for {name}.",
                error);
        }
        if (decoded.Length != expectedLength)
        {
            CryptographicOperations.ZeroMemory(decoded);
            throw new InvalidDataException(
                $"Android returned an invalid {name} length.");
        }
        return decoded;
    }
}
