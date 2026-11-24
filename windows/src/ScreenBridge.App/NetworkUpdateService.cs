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

    /// <param name="byLink">
    /// Send a link to the build instead of the build itself, for a receiver
    /// that asked for one. A Flutter release is several times the single
    /// packet limit, so this is the only way it reaches the device over
    /// Wi-Fi; the device fetches it from this machine and checks the hash.
    /// </param>
    internal async Task SendAsync(
        string hostId,
        string pairingToken,
        string apkPath,
        bool byLink,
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
            || (!byLink
                && package.Length > ProtocolConstants.MaxPayloadSize))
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

            Packet capabilities = await DeviceJson.ReadWithTimeoutAsync(
                    reader,
                    TimeSpan.FromSeconds(10),
                    "Android did not complete the Wi-Fi update in time.",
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

            using LocalApkDownloadServer? download = byLink
                ? LocalApkDownloadServer.Start(apkPath)
                : null;
            if (download != null)
            {
                // The address this very connection is using, so the link is
                // reachable from the device without guessing which of this
                // machine's networks it is on.
                var local =
                    (IPEndPoint)client.Client.LocalEndPoint!;
                await using FileStream contents = File.OpenRead(apkPath);
                byte[] link = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    url = download
                        .GetDownloadUri(local.Address)
                        .AbsoluteUri,
                    length = package.Length,
                    sha256 = Convert.ToHexString(
                            await SHA256.HashDataAsync(
                                    contents,
                                    cancellationToken)
                                .ConfigureAwait(false))
                        .ToLowerInvariant(),
                });
                await writer.WriteAsync(
                        PacketType.UpdatePackage,
                        link,
                        PacketFlags.None,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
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
            }

            // The device downloads the build before it answers, so the wait
            // covers a transfer over the same Wi-Fi, not just an install.
            Packet result = await DeviceJson.ReadWithTimeoutAsync(
                    reader,
                    byLink
                        ? TimeSpan.FromMinutes(5)
                        : TimeSpan.FromSeconds(30),
                    "Android did not complete the Wi-Fi update in time.",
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

    private static NetworkSessionKeys AuthenticateCapabilities(
        JsonElement root,
        string hostId,
        ReadOnlySpan<byte> pairingToken,
        ReadOnlySpan<byte> hostNonce)
    {
        string security = DeviceJson.RequiredString(root, "security");
        if (!security.Equals(
                NetworkSecurity.SessionScheme,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Android did not authorize a secure update session.");
        }
        string deviceId = DeviceJson.RequiredString(root, "deviceId");
        byte[] deviceNonce = DeviceJson.RequiredBase64(
            root,
            "deviceNonce",
            NetworkSecurity.NonceSize);
        byte[] deviceProof = DeviceJson.RequiredBase64(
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
        // The device is the authority on what it has installed. Being told
        // it is already current means this side was working from stale
        // discovery data, not that anything went wrong.
        //
        // Builds from before this was given a code still say it in prose,
        // and those are exactly the devices that hit it, so the old wording
        // is matched too. It is this project's own string, not a third
        // party's, so it only changes when we change it.
        if (DeviceJson.OptionalString(root, "code") == "up-to-date"
            || reason.Contains(
                "not newer than the installed app",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new AndroidAlreadyCurrentException(reason);
        }
        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(reason)
                ? "Android rejected the Wi-Fi update."
                : reason);
    }
}

/// <summary>
/// The device declined the update because it already has this build or a
/// newer one. Nothing failed; the caller should carry on.
/// </summary>
internal sealed class AndroidAlreadyCurrentException : Exception
{
    internal AndroidAlreadyCurrentException(string reason)
        : base(string.IsNullOrWhiteSpace(reason)
            ? "The Android app is already up to date."
            : reason)
    {
    }
}
