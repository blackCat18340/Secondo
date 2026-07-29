using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using ScreenBridge.Host.Input;
using ScreenBridge.Host.Network;
using ScreenBridge.Host.Usb;
using ScreenBridge.Host.Video;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Display;

namespace ScreenBridge.Host;

internal static class ScreenBridgeSession
{
    internal static async Task RunAsync(
        HostOptions options,
        CancellationToken cancellationToken)
    {
        if (options.Transport == HostTransport.Network)
        {
            await RunNetworkAsync(options, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await using var transport = new AdbUsbTunnel(
            options.AdbPath,
            options.AdbPort,
            options.AdbSerial);
        UsbConnection connection = await transport
            .ConnectAsync(cancellationToken)
            .ConfigureAwait(false);
        await using Stream stream = connection.Stream;
        await RunConnectedAsync(
                options,
                stream,
                connection.UsbSpeed,
                null,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task RunNetworkAsync(
        HostOptions options,
        CancellationToken cancellationToken)
    {
        using WirelessStreamingMode? streamingMode =
            options.Mode == HostMode.Display
                ? WirelessStreamingMode.TryEnable()
                : null;
        await using NetworkControlConnection connection =
            await NetworkControlConnection
                .ConnectAsync(
                    options.NetworkAddress,
                    options.NetworkPort,
                    cancellationToken)
                .ConfigureAwait(false);
        await RunConnectedAsync(
                options,
                connection.Stream,
                "native UDP network",
                connection.RemoteAddress,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task RunConnectedAsync(
        HostOptions options,
        Stream stream,
        string transportDescription,
        IPAddress? networkRemoteAddress,
        CancellationToken cancellationToken)
    {
        using var writer = new PacketWriter(stream);
        using var reader = new PacketReader(stream);
        byte[] networkToken = networkRemoteAddress == null
            ? Array.Empty<byte>()
            : NetworkSecurity.DecodePairingToken(
                options.PairingToken);
        byte[] hostNonce = networkRemoteAddress == null
            ? Array.Empty<byte>()
            : NetworkSecurity.CreateNonce();
        byte[] hostProof = networkRemoteAddress == null
            ? Array.Empty<byte>()
            : NetworkSecurity.ComputeHostProof(
                networkToken,
                options.HostId,
                hostNonce);
        NetworkSessionKeys? networkSessionKeys = null;
        using TouchpadInjector? touchpadInjector =
            options.Mode == HostMode.Touchpad
                ? new TouchpadInjector(options)
                : null;

        try
        {
            byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
            {
                host = Environment.MachineName,
                hostId = options.HostId,
                pairingToken = networkRemoteAddress == null
                    ? options.PairingToken
                    : string.Empty,
                purpose = options.Mode == HostMode.Touchpad
                    ? "touchpad"
                    : "stream",
                version = "0.6.0",
                requestedWidth = options.Width,
                requestedHeight = options.Height,
                requestedFps = options.Fps,
                codec = options.Codec == VideoCodec.Hevc
                    ? "hevc"
                    : "h264",
                transport = transportDescription,
                usbSpeed = transportDescription,
                touchEnabled = options.TouchEnabled,
                touchpad = options.Mode == HostMode.Touchpad
                    ? new
                    {
                        haptics = options.Haptics,
                        threeFingerDrag = options.ThreeFingerDrag,
                    }
                    : null,
                security = networkRemoteAddress == null
                    ? string.Empty
                    : NetworkSecurity.SessionScheme,
                hostNonce = hostNonce.Length == 0
                    ? string.Empty
                    : Convert.ToBase64String(hostNonce),
                authProof = hostProof.Length == 0
                    ? string.Empty
                    : Convert.ToBase64String(hostProof),
            });
            await writer
                .WriteAsync(
                    PacketType.Hello,
                    hello,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);

            using var handshakeTimeout =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(12));
            Packet capabilitiesPacket;
            try
            {
                capabilitiesPacket = await reader
                    .ReadAsync(handshakeTimeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    "The Android receiver did not answer the handshake "
                    + "within 12 seconds.");
            }
            if (capabilitiesPacket.Type == PacketType.PairingRequired)
            {
                throw new UnauthorizedAccessException(
                    "Android requires secure ScreenBridge pairing. "
                    + "Pair this device in ScreenBridge.App before "
                    + "streaming.");
            }
            if (capabilitiesPacket.Type != PacketType.Capabilities)
            {
                throw new InvalidDataException(
                    "Expected Capabilities, received "
                    + $"{capabilitiesPacket.Type}.");
            }

            using JsonDocument capabilities = JsonDocument.Parse(
                capabilitiesPacket.Payload);
            if (options.Mode == HostMode.Display)
            {
                CapabilitySelector.Validate(capabilities, options);
            }
            else
            {
                ValidateTouchpadCapabilities(capabilities.RootElement);
            }
            networkSessionKeys = networkRemoteAddress == null
                ? null
                : AuthenticateNetworkCapabilities(
                        capabilities.RootElement,
                        options.HostId,
                        networkToken,
                        hostNonce);
            if (networkSessionKeys != null)
            {
                writer.EnableEncryption(
                    networkSessionKeys.HostToDeviceControlKey);
                reader.EnableEncryption(
                    networkSessionKeys.DeviceToHostControlKey);
            }
            if (options.Mode == HostMode.Touchpad)
            {
                // The UI watches stdout for this line to move the touchpad
                // from "connecting" to "ready".
                Console.WriteLine("touchpad ready");
                try
                {
                    await ReceiveTouchpadInputAsync(
                            reader,
                            writer,
                            touchpadInjector!,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        await TrySendSessionEndAsync(writer)
                            .ConfigureAwait(false);
                    }
                }
                return;
            }

            NetworkVideoSender? networkVideoSender =
                networkRemoteAddress == null
                    ? null
                    : CreateNetworkVideoSender(
                        capabilities.RootElement,
                        networkRemoteAddress,
                        options,
                        networkSessionKeys!.VideoKey);
            HostOptions captureOptions = networkVideoSender == null
                ? options
                : options with
                {
                    BitrateMbps =
                        networkVideoSender.EncoderBitrateMbps,
                };
            byte[] videoConfig = JsonSerializer.SerializeToUtf8Bytes(new
            {
                mime = options.Codec == VideoCodec.Hevc
                    ? "video/hevc"
                    : "video/avc",
                width = options.Width,
                height = options.Height,
                fps = options.Fps,
                bitrate = captureOptions.BitrateMbps * 1_000_000,
                annexB = true,
            });
            await writer
                .WriteAsync(
                    PacketType.VideoConfig,
                    videoConfig,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);

            using var sessionCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            TouchInjector? touchInjector = options.TouchEnabled
                ? CreateTouchInjector(options.MonitorDevicePath)
                : null;
            using (touchInjector)
            using (networkVideoSender)
            {
                await using var source =
                    new NativeCaptureSource(captureOptions);
                NetworkSessionMetrics? networkMetrics =
                    networkVideoSender == null
                        ? null
                        : new NetworkSessionMetrics(
                            writer,
                            source.RequestKeyFrame,
                            (
                                receivedFragments,
                                lostFragments,
                                droppedFrames,
                                queueDrops,
                                jitterP95Us) =>
                            {
                                networkVideoSender.ApplyFeedback(
                                    receivedFragments,
                                    lostFragments,
                                    droppedFrames,
                                    queueDrops,
                                    jitterP95Us);
                                source.SetBitrateMbps(
                                    networkVideoSender
                                        .EncoderBitrateMbps);
                            });
                Task videoTask = SendVideoAsync(
                    writer,
                    networkVideoSender,
                    networkMetrics,
                    source.ReadAllAsync(sessionCancellation.Token),
                    options.Fps,
                    sessionCancellation.Token);
                Task inputTask = ReceiveInputAsync(
                    reader,
                    touchInjector,
                    networkMetrics,
                    sessionCancellation.Token);
                Task clockTask = networkMetrics?.RunClockSyncAsync(
                        sessionCancellation.Token)
                    ?? Task.CompletedTask;
                Task completed = await Task.WhenAny(videoTask, inputTask)
                    .ConfigureAwait(false);
                sessionCancellation.Cancel();
                try
                {
                    await completed.ConfigureAwait(false);
                }
                finally
                {
                    await IgnoreSessionShutdownAsync(
                            videoTask == completed
                                ? inputTask
                                : videoTask)
                        .ConfigureAwait(false);
                    await IgnoreSessionShutdownAsync(clockTask)
                        .ConfigureAwait(false);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(networkToken);
            CryptographicOperations.ZeroMemory(hostProof);
            CryptographicOperations.ZeroMemory(hostNonce);
            if (networkSessionKeys != null)
            {
                CryptographicOperations.ZeroMemory(
                    networkSessionKeys.HostToDeviceControlKey);
                CryptographicOperations.ZeroMemory(
                    networkSessionKeys.DeviceToHostControlKey);
                CryptographicOperations.ZeroMemory(
                    networkSessionKeys.VideoKey);
            }
        }
    }

    private static NetworkSessionKeys AuthenticateNetworkCapabilities(
        JsonElement capabilities,
        string hostId,
        ReadOnlySpan<byte> pairingToken,
        ReadOnlySpan<byte> hostNonce)
    {
        string security = capabilities.TryGetProperty(
                "security",
                out JsonElement securityElement)
            ? securityElement.GetString() ?? string.Empty
            : string.Empty;
        if (!security.Equals(
                NetworkSecurity.SessionScheme,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "Android does not support authenticated ScreenBridge "
                + "network transport.");
        }
        string deviceId = RequiredCapabilityString(
            capabilities,
            "deviceId");
        byte[] deviceNonce = RequiredCapabilityBase64(
            capabilities,
            "deviceNonce",
            NetworkSecurity.NonceSize);
        byte[] deviceProof = RequiredCapabilityBase64(
            capabilities,
            "deviceProof",
            32);
        byte[] expected = NetworkSecurity.ComputeDeviceProof(
            pairingToken,
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
        if (!NetworkSecurity.FixedTimeEquals(expected, deviceProof))
        {
            throw new UnauthorizedAccessException(
                "The Android receiver could not authenticate the "
                + "paired network session.");
        }
        return NetworkSecurity.DeriveSessionKeys(
            pairingToken,
            hostId,
            deviceId,
            hostNonce,
            deviceNonce);
    }

    private static void ValidateTouchpadCapabilities(
        JsonElement capabilities)
    {
        if (!capabilities.TryGetProperty(
                "touchpadProtocol",
                out JsonElement protocol)
            || !protocol.TryGetInt32(out int version)
            || version != 4)
        {
            throw new InvalidOperationException(
                "The Android receiver does not support touchpad mode. "
                + "Update the ScreenBridge Android app.");
        }
    }

    private static string RequiredCapabilityString(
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

    private static byte[] RequiredCapabilityBase64(
        JsonElement root,
        string name,
        int expectedLength)
    {
        string encoded = RequiredCapabilityString(root, name);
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
            throw new InvalidDataException(
                $"Android returned an invalid {name} length.");
        }
        return decoded;
    }

    private static NetworkVideoSender CreateNetworkVideoSender(
        JsonElement capabilities,
        IPAddress remoteAddress,
        HostOptions options,
        ReadOnlySpan<byte> videoKey)
    {
        string videoTransport = capabilities.TryGetProperty(
                "videoTransport",
                out JsonElement transport)
            ? transport.GetString() ?? string.Empty
            : string.Empty;
        if (!videoTransport.Equals(
                "udp",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The Android receiver did not offer the UDP video channel.");
        }
        if (!capabilities.TryGetProperty(
                "networkVideoVersion",
                out JsonElement versionElement)
            || !versionElement.TryGetUInt16(out ushort videoVersion)
            || videoVersion != NetworkVideoProtocol.Version)
        {
            throw new InvalidDataException(
                "The Android receiver does not support the required "
                + "secure UDP video protocol.");
        }
        string fec = capabilities.TryGetProperty(
                "networkFec",
                out JsonElement fecElement)
            ? fecElement.GetString() ?? string.Empty
            : string.Empty;
        if (!fec.Equals(
                "reed-solomon",
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The Android receiver does not support "
                + "Reed-Solomon recovery.");
        }
        if (!capabilities.TryGetProperty(
                "videoPort",
                out JsonElement portElement)
            || !portElement.TryGetInt32(out int port)
            || port is < 1 or > 65535)
        {
            throw new InvalidDataException(
                "The Android receiver returned an invalid UDP video port.");
        }
        string sessionText = capabilities.TryGetProperty(
                "videoSession",
                out JsonElement sessionElement)
            ? sessionElement.GetString() ?? string.Empty
            : string.Empty;
        if (!ulong.TryParse(
                sessionText,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out ulong sessionId))
        {
            throw new InvalidDataException(
                "The Android receiver returned an invalid video session.");
        }
        return new NetworkVideoSender(
            remoteAddress,
            port,
            sessionId,
            options.BitrateMbps,
            options.Fps,
            videoKey);
    }

    private static TouchInjector CreateTouchInjector(
        string monitorDevicePath)
    {
        var layout = new DisplayLayoutService();
        DisplayInfo display =
            layout.FindDisplayByMonitorDevicePath(monitorDevicePath)
            ?? throw new InvalidOperationException(
                "The ScreenBridge touch target is no longer active.");
        return new TouchInjector(display);
    }

    private static async Task ReceiveInputAsync(
        PacketReader reader,
        TouchInjector? touchInjector,
        NetworkSessionMetrics? networkMetrics,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Packet packet = await reader
                .ReadAsync(cancellationToken)
                .ConfigureAwait(false);
            if (networkMetrics?.TryHandle(packet) == true)
            {
                continue;
            }
            if (packet.Type != PacketType.TouchFrame)
            {
                throw new InvalidDataException(
                    $"Unexpected Android packet: {packet.Type}.");
            }
            if (touchInjector != null)
            {
                touchInjector.Inject(
                    TouchFrame.Parse(packet.Payload));
            }
        }
    }

    private static async Task ReceiveTouchpadInputAsync(
        PacketReader reader,
        PacketWriter writer,
        TouchpadInjector touchpadInjector,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Packet packet = await reader
                .ReadAsync(cancellationToken)
                .ConfigureAwait(false);
            if (packet.Type == PacketType.TouchpadContacts)
            {
                TouchpadFeedback feedback = touchpadInjector.Inject(
                    TouchpadContactFrame.Parse(packet.Payload));
                if (feedback != TouchpadFeedback.None)
                {
                    await writer
                        .WriteAsync(
                            PacketType.TouchpadFeedback,
                            new[] { (byte)feedback },
                            PacketFlags.None,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                continue;
            }
            throw new InvalidDataException(
                $"Unexpected Android packet: {packet.Type}.");
        }
    }

    private static async Task TrySendSessionEndAsync(PacketWriter writer)
    {
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(500));
        try
        {
            await writer
                .WriteAsync(
                    PacketType.SessionEnd,
                    ReadOnlyMemory<byte>.Empty,
                    PacketFlags.None,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task IgnoreSessionShutdownAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static async Task SendVideoAsync(
        PacketWriter writer,
        NetworkVideoSender? networkVideoSender,
        NetworkSessionMetrics? networkMetrics,
        IAsyncEnumerable<EncodedAccessUnit> accessUnits,
        int targetFps,
        CancellationToken cancellationToken)
    {
        long frames = 0;
        long bytes = 0;
        long lastFrameTimestamp = 0;
        var interval = Stopwatch.StartNew();
        await foreach (EncodedAccessUnit accessUnit in accessUnits
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            long frameTimestamp = Stopwatch.GetTimestamp();
            if (lastFrameTimestamp != 0
                && Stopwatch.GetElapsedTime(
                    lastFrameTimestamp,
                    frameTimestamp) > TimeSpan.FromMilliseconds(250))
            {
                frames = 0;
                bytes = 0;
                networkVideoSender?.ConsumeWireBytes();
                interval.Restart();
            }
            lastFrameTimestamp = frameTimestamp;

            if (networkVideoSender != null)
            {
                networkVideoSender.Send(
                    accessUnit,
                    cancellationToken);
            }
            else
            {
                PacketFlags flags = accessUnit.IsKeyFrame
                    ? PacketFlags.KeyFrame
                    : PacketFlags.None;
                await writer
                    .WriteAsync(
                        PacketType.VideoFrame,
                        accessUnit.Data,
                        flags,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            frames++;
            bytes += accessUnit.Data.Length;
            if (interval.Elapsed < TimeSpan.FromSeconds(2))
            {
                continue;
            }

            double seconds = interval.Elapsed.TotalSeconds;
            long measuredBytes = networkVideoSender?.ConsumeWireBytes()
                ?? bytes;
            Console.WriteLine(
                $"{frames / seconds:F1}/{targetFps} fps, "
                + $"{measuredBytes * 8 / seconds / 1_000_000:F1} Mbps"
                + (networkMetrics?.Snapshot() ?? string.Empty));
            frames = 0;
            bytes = 0;
            interval.Restart();
        }
    }
}
