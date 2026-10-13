using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using ScreenBridge.Host.Input;
using ScreenBridge.Host.Network;
using ScreenBridge.Host.Usb;
using ScreenBridge.Host.Video;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Display;
using ScreenBridge.Windows.Diagnostics;
using ScreenBridge.Monitoring;

namespace ScreenBridge.Host;

internal static class ScreenBridgeSession
{
    internal static async Task RunAsync(
        HostOptions options,
        CancellationToken cancellationToken)
    {
        var context = new DiagnosticLogContext
        {
            Transport = options.Transport == HostTransport.Usb
                ? "USB"
                : "Wi-Fi",
        };
        DiagnosticLog.Info(
            "TransportConnecting",
            $"Connecting through {context.Transport}.",
            context);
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
        DiagnosticLog.Info(
            "TransportConnected",
            $"USB transport connected ({connection.UsbSpeed}).",
            context);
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
        DiagnosticLog.Info(
            "TransportConnected",
            "Wi-Fi control transport connected.",
            new DiagnosticLogContext
            {
                Transport = "Wi-Fi",
            });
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
        MediaLayoutFile? layout = options.Mode == HostMode.MediaPanel
            ? MediaLayoutFile.Load(options.MediaLayoutPath)
            : null;
        VirtualDeckLayout? deckLayout = options.Mode == HostMode.VirtualDeck
            ? LoadVirtualDeckLayout(options.VirtualDeckLayoutPath)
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
                purpose = options.Mode switch
                {
                    HostMode.Touchpad => "touchpad",
                    HostMode.MediaPanel => "media",
                    HostMode.VirtualDeck => "deck",
                    _ => "stream",
                },
                version = ScreenBridgeVersion.Current,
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
                media = layout == null
                    ? null
                    : new
                    {
                        name = MediaPanelName(options),
                        orientation = layout.Orientation,
                        width = options.Width,
                        height = options.Height,
                        layers = layout.Layers.Select(layer => new
                        {
                            mime = layer.Mime,
                            length = layer.Length,
                            sha256 = layer.Sha256,
                            centerX = layer.CenterX,
                            centerY = layer.CenterY,
                            width = layer.Width,
                            cover = layer.Cover,
                            fit = layer.Fit,
                            opacity = layer.Opacity,
                            rotation = layer.Rotation,
                        }).ToArray(),
                        widgets = layout.Widgets.Select(MediaWidgetPayload).ToArray(),
                    },
                deck = deckLayout == null
                    ? null
                    : new
                    {
                        name = VirtualDeckName(options),
                        orientation = deckLayout.Orientation,
                        columns = deckLayout.Columns,
                        rows = deckLayout.Rows,
                        pages = deckLayout.Pages.Count,
                    },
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
            else if (options.Mode == HostMode.Touchpad)
            {
                ValidateTouchpadCapabilities(capabilities.RootElement);
            }
            else if (options.Mode == HostMode.MediaPanel)
            {
                ValidateMediaCapabilities(
                    capabilities.RootElement,
                    layout!.Widgets.Count > 0);
            }
            else
            {
                ValidateVirtualDeckCapabilities(capabilities.RootElement);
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
            DiagnosticLog.Info(
                "HandshakeCompleted",
                "The Android receiver handshake completed.",
                new DiagnosticLogContext
                {
                    Transport = networkRemoteAddress == null
                        ? "USB"
                        : "Wi-Fi",
                });
            if (options.Mode == HostMode.Touchpad)
            {
                // The UI watches stdout for this line to move the touchpad
                // from "connecting" to "ready".
                Console.WriteLine(
                    new HostEvent { Event = HostEvent.ReadyEvent }.ToLine());
                DiagnosticLog.Info(
                    "TouchpadReady",
                    "Touchpad input is ready.");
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
            if (options.Mode == HostMode.MediaPanel)
            {
                await RunMediaPanelAsync(
                        writer,
                        reader,
                        layout!,
                        options,
                        capabilities.RootElement,
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            if (options.Mode == HostMode.VirtualDeck)
            {
                await RunVirtualDeckAsync(
                        writer,
                        reader,
                        deckLayout!,
                        options,
                        capabilities.RootElement,
                        cancellationToken)
                    .ConfigureAwait(false);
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
            DiagnosticLog.Info(
                "VideoConfigured",
                $"Video configured for {options.Width}x{options.Height} "
                    + $"@ {options.Fps} FPS using {options.Codec} at "
                    + $"{captureOptions.BitrateMbps} Mbps.",
                new DiagnosticLogContext
                {
                    Transport = networkRemoteAddress == null
                        ? "USB"
                        : "Wi-Fi",
                });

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

    private static void ValidateMediaCapabilities(
        JsonElement capabilities,
        bool hasWidgets)
    {
        if (!capabilities.TryGetProperty(
                "mediaProtocol",
                out JsonElement protocol)
            || !protocol.TryGetInt32(out int version)
            || version < (hasWidgets ? MediaWidgetProtocolVersion : MediaLayerProtocolVersion))
        {
            throw new InvalidOperationException(
                "The Android receiver does not support this media panel "
                + "layout. Update the ScreenBridge Android app.");
        }
    }

    /// <summary>
    /// Streams each key image as chunks terminated by a commit, reusing the
    /// media transfer packets: to the transport these are the same "here are
    /// bytes / that is all of them" pair, and a deck session never carries
    /// media of its own, so there is nothing to disambiguate.
    /// </summary>
    private static async Task SendDeckAssetsAsync(
        PacketWriter writer,
        IEnumerable<VirtualDeckAsset> assets,
        CancellationToken cancellationToken)
    {
        const int chunkSize = 512 * 1024;
        byte[] buffer = new byte[chunkSize];
        foreach (VirtualDeckAsset asset in assets)
        {
            await using (FileStream input = File.OpenRead(asset.Path))
            {
                while (true)
                {
                    int read = await input
                        .ReadAsync(buffer.AsMemory(), cancellationToken)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    await writer.WriteAsync(
                            PacketType.MediaChunk,
                            buffer.AsMemory(0, read),
                            PacketFlags.None,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            await writer.WriteAsync(
                    PacketType.MediaCommit,
                    ReadOnlyMemory<byte>.Empty,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Receivers below this version cannot show key images.</summary>
    private const int VirtualDeckProtocolVersion =
        VirtualDeckLayout.CurrentVersion;

    private static void ValidateVirtualDeckCapabilities(
        JsonElement capabilities)
    {
        if (!capabilities.TryGetProperty(
                "virtualDeckProtocol",
                out JsonElement protocol)
            || !protocol.TryGetInt32(out int version)
            || version < VirtualDeckProtocolVersion
            || !capabilities.TryGetProperty("virtualDeckStateVersion", out JsonElement stateProtocol)
            || !stateProtocol.TryGetInt32(out int stateVersion) || stateVersion < 1)
        {
            throw new InvalidOperationException(
                "The Android receiver does not support Virtual Deck. "
                + "Update the ScreenBridge Android app.");
        }
    }

    /// <summary>
    /// Receivers below this version only understand a single media file.
    /// </summary>
    private const int MediaLayerProtocolVersion = 2;
    private const int MediaWidgetProtocolVersion = 5;

    private static string MediaPanelName(HostOptions options)
    {
        string name = string.IsNullOrWhiteSpace(options.MediaName)
            ? "Media Panel"
            : options.MediaName.Trim();
        return name.Length <= 80 ? name : name[..80];
    }

    private static string VirtualDeckName(HostOptions options)
    {
        string name = string.IsNullOrWhiteSpace(options.VirtualDeckName)
            ? "Virtual Deck"
            : options.VirtualDeckName.Trim();
        return name.Length <= 80 ? name : name[..80];
    }

    private static VirtualDeckLayout LoadVirtualDeckLayout(string path)
    {
        VirtualDeckLayout? layout = JsonSerializer.Deserialize<VirtualDeckLayout>(
            File.ReadAllText(path),
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });
        if (layout == null
            || layout.Version != VirtualDeckLayout.CurrentVersion
            || layout.Columns is < 1 or > VirtualDeckLayout.MaximumColumns
            || layout.Rows is < 1 or > VirtualDeckLayout.MaximumRows)
        {
            throw new InvalidDataException(
                "The Virtual Deck layout is invalid.");
        }

        VirtualDeckProfile[] profiles = VirtualDeckProfiles(layout);
        if (profiles.Length is < 1 or > 32
            || profiles.Sum(profile => profile.Pages.Count) > 128
            || layout.Assets.Count > 256)
        {
            throw new InvalidDataException(
                "The Virtual Deck layout contains too many profiles, pages, or assets.");
        }

        var profileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var buttonIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (VirtualDeckProfile profile in profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Id)
                || !profileIds.Add(profile.Id)
                || profile.Name.Length > 80
                || profile.Application.Length > 2048
                || profile.Pages.Count is < 1 or > 32)
            {
                throw new InvalidDataException(
                    "The Virtual Deck profile is invalid.");
            }
            foreach (VirtualDeckPage page in profile.Pages)
            {
                if (string.IsNullOrWhiteSpace(page.Id)
                    || !pageIds.Add(page.Id)
                    || page.Name.Length > 80
                    || page.Buttons.Count > layout.Columns * layout.Rows)
                {
                    throw new InvalidDataException(
                        "The Virtual Deck page is invalid.");
                }
                foreach (VirtualDeckButton button in page.Buttons)
                {
                    if (!ValidVirtualDeckButton(
                            button,
                            layout.Columns,
                            layout.Rows)
                        || !buttonIds.Add(button.Id))
                    {
                        throw new InvalidDataException(
                            "The Virtual Deck button layout is invalid.");
                    }
                }
            }
        }

        var assetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long assetBytes = 0;
        foreach (VirtualDeckAsset asset in layout.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Id)
                || !assetIds.Add(asset.Id)
                || asset.Path.Length > 2048
                || asset.Sha256.Length != 64
                || asset.Sha256.Any(character => !Uri.IsHexDigit(character))
                || asset.Length is < 1 or > 16 * 1024 * 1024
                || !(asset.IsImage || asset.IsAudio))
            {
                throw new InvalidDataException(
                    $"Virtual Deck asset '{asset.DisplayName}' ({asset.Id}) has invalid metadata or an unsupported format '{asset.Mime}'.");
            }
            if (!File.Exists(asset.Path))
            {
                throw new InvalidDataException(
                    $"Virtual Deck asset '{asset.DisplayName}' ({asset.Id}) is missing: {asset.Path}");
            }
            if (new FileInfo(asset.Path).Length != asset.Length)
            {
                throw new InvalidDataException(
                    $"Virtual Deck asset '{asset.DisplayName}' ({asset.Id}) has a different file size than its saved metadata.");
            }
            using FileStream input = File.OpenRead(asset.Path);
            string actualHash = Convert.ToHexString(SHA256.HashData(input));
            if (!actualHash.Equals(
                    asset.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Virtual Deck asset '{asset.DisplayName}' ({asset.Id}) failed SHA-256 verification.");
            }
            assetBytes += asset.Length;
        }
        if (assetBytes > 128L * 1024 * 1024)
        {
            throw new InvalidDataException(
                "The Virtual Deck asset library is too large.");
        }
        return layout;
    }

    private static bool ValidVirtualDeckButton(
        VirtualDeckButton button,
        int columns,
        int rows)
    {
        if (string.IsNullOrWhiteSpace(button.Id)
            || button.Column < 0
            || button.Row < 0
            || button.ColumnSpan is < 1
            || button.RowSpan is < 1
            || button.Column + button.ColumnSpan > columns
            || button.Row + button.RowSpan > rows
            || button.Title.Length > 80
            || button.Icon.Length > 160
            || button.ActiveIcon.Length > 160
            || button.ExecutionMode?.Trim().ToLowerInvariant() is not (
                VirtualDeckButton.SequenceMode
                or VirtualDeckButton.RandomMode
                or VirtualDeckButton.SwitchMode)
            || button.Value.Length > 16_384
            || button.Actions.Count > 32)
        {
            return false;
        }
        foreach (VirtualDeckAction action in button.Actions)
        {
            if (action.Type.Length is < 1 or > 40
                || action.Value.Length > 16_384
                || action.DelayMs is < 0 or > 60_000
                || action.Settings.Count > 32
                || action.Settings.Any(pair =>
                    pair.Key.Length > 80 || pair.Value.Length > 4096)
                || action.Condition is { } condition
                    && (condition.Type.Length > 40
                        || condition.Value.Length > 2048))
            {
                return false;
            }
        }
        return true;
    }

    private static VirtualDeckProfile[] VirtualDeckProfiles(
        VirtualDeckLayout layout)
    {
        if (layout.Profiles.Count > 0)
        {
            return layout.Profiles.ToArray();
        }
        return
        [
            new VirtualDeckProfile
            {
                Id = string.IsNullOrWhiteSpace(layout.DefaultProfileId)
                    ? "default"
                    : layout.DefaultProfileId,
                Name = "Default",
                Pages = layout.Pages,
            },
        ];
    }

    private static string DefaultVirtualDeckProfileId(
        VirtualDeckLayout layout,
        IReadOnlyList<VirtualDeckProfile> profiles)
    {
        return profiles.Any(profile => profile.Id.Equals(
                layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase))
            ? layout.DefaultProfileId
            : profiles[0].Id;
    }

    private static async Task RunMediaPanelAsync(
        PacketWriter writer,
        PacketReader reader,
        MediaLayoutFile layout,
        HostOptions options,
        JsonElement capabilities,
        CancellationToken cancellationToken)
    {
        // The receiver reports the hashes it already holds, so a layout that
        // reuses a sticker across panels only ever transfers it once.
        HashSet<string> cachedHashes = ReadCachedHashes(capabilities);
        byte[] config = JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = MediaPanelName(options),
            orientation = layout.Orientation,
            layers = layout.Layers.Select(layer => new
            {
                mime = layer.Mime,
                length = layer.Length,
                sha256 = layer.Sha256,
                centerX = layer.CenterX,
                centerY = layer.CenterY,
                width = layer.Width,
                cover = layer.Cover,
                fit = layer.Fit,
                opacity = layer.Opacity,
                rotation = layer.Rotation,
                cached = cachedHashes.Contains(layer.Sha256),
            }).ToArray(),
            widgets = layout.Widgets.Select(MediaWidgetPayload).ToArray(),
        });
        await writer.WriteAsync(
                PacketType.MediaConfig,
                config,
                PacketFlags.None,
                cancellationToken)
            .ConfigureAwait(false);

        // Assets follow in declared order, each terminated by its own
        // commit. Cached layers are skipped entirely, so the receiver counts
        // commits against the uncached layers in the same order.
        const int chunkSize = 512 * 1024;
        byte[] buffer = new byte[chunkSize];
        foreach (MediaLayerDescriptor layer in layout.Layers)
        {
            if (cachedHashes.Contains(layer.Sha256))
            {
                continue;
            }
            await using (FileStream input = File.OpenRead(layer.Path))
            {
                while (true)
                {
                    int read = await input.ReadAsync(
                            buffer.AsMemory(),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    await writer.WriteAsync(
                            PacketType.MediaChunk,
                            buffer.AsMemory(0, read),
                            PacketFlags.None,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            await writer.WriteAsync(
                    PacketType.MediaCommit,
                    ReadOnlyMemory<byte>.Empty,
                    PacketFlags.None,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        using var resultTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        resultTimeout.CancelAfter(TimeSpan.FromMinutes(2));
        Packet resultPacket = await reader
            .ReadAsync(resultTimeout.Token)
            .ConfigureAwait(false);
        if (resultPacket.Type != PacketType.MediaResult)
        {
            throw new InvalidDataException(
                $"Expected MediaResult, received {resultPacket.Type}.");
        }
        using JsonDocument result = JsonDocument.Parse(resultPacket.Payload);
        bool accepted = result.RootElement.TryGetProperty(
                "accepted",
                out JsonElement acceptedElement)
            && acceptedElement.ValueKind == JsonValueKind.True;
        if (!accepted)
        {
            string reason = result.RootElement.TryGetProperty(
                    "reason",
                    out JsonElement reasonElement)
                ? reasonElement.GetString() ?? string.Empty
                : string.Empty;
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(reason)
                    ? "The Android device could not activate the media panel."
                    : reason);
        }

        Console.WriteLine(
            new HostEvent { Event = HostEvent.ReadyEvent }.ToLine());
        DiagnosticLog.Info(
            "MediaPanelReady",
            $"Media panel '{MediaPanelName(options)}' is ready with "
                + $"{layout.Layers.Count} media layer(s) and "
                + $"{layout.Widgets.Count} monitoring widget(s).");
        using var sessionLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            Task incoming = RejectMediaInputAsync(reader, sessionLifetime.Token);
            Task monitoring = !layout.Widgets.Any(widget => widget.Kind != "text")
                ? Task.Delay(Timeout.Infinite, sessionLifetime.Token)
                : SendMediaMetricsAsync(writer, layout, sessionLifetime.Token);
            await Task.WhenAny(incoming, monitoring).ConfigureAwait(false);
            sessionLifetime.Cancel();
            await Task.WhenAll(incoming, monitoring).ConfigureAwait(false);
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested)
            {
                await TrySendSessionEndAsync(writer).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Mirrors real system state onto the keys that represent it. Only
    /// changes are sent, so an idle deck costs nothing, and a machine with no
    /// playback device simply never produces an update.
    /// </summary>
    private static async Task PushVirtualDeckStateAsync(
        PacketWriter writer,
        VirtualDeckStateFlow stateFlow,
        IEnumerable<VirtualDeckButton> buttons,
        VirtualDeckLayout layout,
        HostOptions options,
        CancellationToken cancellationToken,
        Func<VirtualDeckButton, bool>? spotifyVisible = null)
    {
        VirtualDeckButton[] allKeys = buttons.ToArray();
        VirtualDeckButton[] audioKeys = allKeys
            .Where(button => VirtualDeckActions(button).Any(action =>
                action.Type.Equals("volume", StringComparison.OrdinalIgnoreCase)
                || action.Type.Equals(
                    "microphone",
                    StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var monitorKeys = allKeys
            .Select(button => new
            {
                Button = button,
                Action = VirtualDeckActions(button).FirstOrDefault(action =>
                    action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase)),
            })
            .Where(item => item.Action != null)
            .Select(item => (item.Button, Action: item.Action!))
            .ToArray();
        var pluginKeys = allKeys
            .SelectMany(button => VirtualDeckActions(button)
                .Where(action => action.Type.Equals(
                    "plugin",
                    StringComparison.OrdinalIgnoreCase))
                .Select(action => (Button: button, Action: action)))
            .Where(item => PluginId(item.Action) is string id
                && StreamDeckPluginRuntime.IsStreamDeckPlugin(id))
            .ToArray();
        var obsKeys = allKeys
            .SelectMany(button => VirtualDeckActions(button)
                .Where(action => action.Type.Equals(
                    "obs",
                    StringComparison.OrdinalIgnoreCase))
                .Select(action => (Button: button, Action: action)))
            .Where(item => Setting(item.Action, "operation", item.Action.Value)
                .ToLowerInvariant() is "togglestream" or "togglerecord"
                    or "togglerecordpause" or "togglereplaybuffer"
                    or "studiomode" or "virtualcamera" or "scene"
                    or "previewscene" or "scenecollection" or "inputmute"
                    or "sourcevisibility" or "filter")
            .ToArray();
        VirtualDeckButton[] spotifyKeys = allKeys
            .Where(button => VirtualDeckActions(button).Any(action =>
                action.Type.Equals(
                    "spotify",
                    StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        VirtualDeckButton[] smartHomeKeys = allKeys
            .Where(button => VirtualDeckActions(button).Any(action =>
                action.Type.Equals(
                    "smarthome",
                    StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (audioKeys.Length == 0
            && monitorKeys.Length == 0
            && pluginKeys.Length == 0
            && obsKeys.Length == 0
            && spotifyKeys.Length == 0
            && smartHomeKeys.Length == 0)
        {
            return;
        }

        Task pluginWatcher = pluginKeys.Length == 0
            ? Task.Delay(Timeout.Infinite, cancellationToken)
            : StreamDeckPluginRuntime.ObserveAsync(
                pluginKeys.Select(item => (
                    item.Button.Id,
                    item.Action,
                    Context: PluginContext(layout, item.Button, options))),
                async state =>
                {
                    await PublishDeckStateAsync(writer, stateFlow, state, "plugin", cancellationToken).ConfigureAwait(false);
                },
                cancellationToken);

        using var smartHomeLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task spotifyWatcher = SpotifyClient.ObserveDeckAsync(spotifyKeys,
            state => PublishDeckStateAsync(writer, stateFlow, state, "spotify", cancellationToken),
            smartHomeLifetime.Token, spotifyVisible);
        Task smartHomeWatcher = SmartHome.SmartHome.ObserveAsync(
            smartHomeKeys.Select(key => (key.Id, Action: VirtualDeckActions(key).First(action =>
                action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)))),
            state => PublishDeckStateAsync(writer, stateFlow, state, "smarthome", cancellationToken),
            smartHomeLifetime.Token);

        var sent = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        var histories = new Dictionary<string, Queue<double>>(
            StringComparer.Ordinal);
        HardwareMetricsSession? monitor = null;
        if (monitorKeys.Length > 0)
        {
            string[] metrics = monitorKeys
                .Select(item => item.Action.Value)
                .Where(HardwareMetricKeys.IsSupported)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (metrics.Length > 0)
            {
                try
                {
                    monitor = await HardwareMetricsSession.OpenAsync(
                        metrics,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticLog.Warning(
                        "VirtualDeckMonitoringUnavailable",
                        "Virtual Deck monitoring is unavailable: " + error.Message);
                }
            }
        }

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            int poll = 0;
            while (await timer.WaitForNextTickAsync(cancellationToken)
                .ConfigureAwait(false))
            {
            poll++;
            var audioReads = audioKeys.ToDictionary(key => key.Id, key => stateFlow.BeginRead(key.Id));
            var monitorReads = monitorKeys.ToDictionary(item => item.Button.Id, item => stateFlow.BeginRead(item.Button.Id));
            IReadOnlyDictionary<string, double> monitorValues =
                new Dictionary<string, double>();
            if (monitor != null)
            {
                try
                {
                    monitorValues = await monitor.ReadAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticLog.Warning(
                        "VirtualDeckMonitoringStopped",
                        "Virtual Deck monitoring stopped: " + error.Message);
                    await monitor.DisposeAsync().ConfigureAwait(false);
                    monitor = null;
                }
            }

            SystemAudioState.Reading? playback = SystemAudioState.TryRead();
            SystemAudioState.Reading? capture =
                SystemAudioState.TryReadCapture();
            foreach (VirtualDeckButton key in audioKeys)
            {
                VirtualDeckAction action = VirtualDeckActions(key).First(item =>
                    item.Type.Equals("volume", StringComparison.OrdinalIgnoreCase)
                    || item.Type.Equals(
                        "microphone",
                        StringComparison.OrdinalIgnoreCase));
                bool microphone = action.Type.Equals(
                    "microphone",
                    StringComparison.OrdinalIgnoreCase);
                SystemAudioState.Reading? reading = microphone
                    ? capture
                    : playback;
                if (reading == null)
                {
                    await SendUnavailableDeckStateAsync(writer, stateFlow, sent, key.Id, cancellationToken, audioReads[key.Id]).ConfigureAwait(false);
                    continue;
                }
                bool mute = microphone || action.Value.Trim().Equals(
                    "mute",
                    StringComparison.OrdinalIgnoreCase);
                bool active = mute && reading.Value.Muted;
                string title = mute
                    ? key.Title
                    : reading.Value.VolumePercent.ToString(
                        CultureInfo.InvariantCulture) + "%";
                await SendTrackedDeckStateAsync(writer, stateFlow, sent, key.Id,
                    new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Active = active,
                        Title = title,
                        Enabled = true,
                    }, cancellationToken, audioReads[key.Id])
                    .ConfigureAwait(false);
            }

                foreach ((VirtualDeckButton key, VirtualDeckAction action) in monitorKeys)
                {
                    string metric = action.Value.Trim();
                    double? current = monitorValues.TryGetValue(metric, out double value)
                        ? value : null;
                    double[] history = AddHistory(histories, metric, current);
                    string statistic = Setting(action, "statistic", "current");
                    current = Statistic(history, current, statistic);
                    int decimals = Math.Clamp(IntSetting(action, "decimals", 0), 0, 3);
                    string unit = Setting(action, "unit", MetricUnit(metric));
                    string label = VirtualDeckMonitorIdentity.ResolveLabel(action, key.Title,
                        layout.DisplayLanguage == "zh-TW");
                    var state = new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Enabled = current.HasValue,
                        Title = current.HasValue
                            ? Math.Round(current.Value, decimals).ToString(
                                $"F{decimals}", CultureInfo.InvariantCulture) + unit
                            : "—",
                        Color = ThresholdColor(action, current, key.Color),
                        Monitor = new VirtualDeckMonitorState
                        {
                            Metric = metric,
                            Visualization = Setting(action, "visualization", "text"),
                            Value = current,
                            Minimum = DoubleSetting(action, "minimum", 0),
                            Maximum = DoubleSetting(action, "maximum", MetricMaximum(metric)),
                            Unit = unit,
                            Label = label,
                            Decimals = decimals,
                            History = history,
                            TrackColor = Setting(action, "trackColor", "#2B393F"),
                        },
                    };
                    await PublishDeckStateAsync(writer, stateFlow, state, "monitor", cancellationToken, monitorReads[key.Id]).ConfigureAwait(false);
                }

                if (poll % 2 == 0)
                {
                    foreach ((VirtualDeckButton key, VirtualDeckAction action) in obsKeys)
                    {
                        VirtualDeckStateFlow.Read read = stateFlow.BeginRead(key.Id);
                        try
                        {
                            VirtualDeckState? state =
                                await VirtualDeckNetworkActions.ReadObsStateAsync(
                                    action,
                                    cancellationToken).ConfigureAwait(false);
                            if (state != null)
                            {
                                await SendTrackedDeckStateAsync(
                                    writer,
                                    stateFlow,
                                    sent,
                                    key.Id,
                                    state,
                                    cancellationToken, read).ConfigureAwait(false);
                            }
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            await SendUnavailableDeckStateAsync(
                                writer,
                                stateFlow,
                                sent,
                                key.Id,
                                cancellationToken, read).ConfigureAwait(false);
                            DiagnosticLog.Debug(
                                "VirtualDeckObsStateUnavailable",
                                error.Message);
                        }
                    }

                }
            }
        }
        finally
        {
            smartHomeLifetime.Cancel();
            try { await spotifyWatcher.ConfigureAwait(false); }
            catch (OperationCanceledException) when (smartHomeLifetime.IsCancellationRequested) { }
            try { await smartHomeWatcher.ConfigureAwait(false); }
            catch (OperationCanceledException) when (smartHomeLifetime.IsCancellationRequested) { }
            if (monitor != null)
            {
                await monitor.DisposeAsync().ConfigureAwait(false);
            }
            try
            {
                await pluginWatcher.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private static async Task SendTrackedDeckStateAsync(
        PacketWriter writer,
        VirtualDeckStateFlow stateFlow,
        Dictionary<string, string> sent,
        string buttonId,
        VirtualDeckState state,
        CancellationToken cancellationToken,
        VirtualDeckStateFlow.Read? read = null)
    {
        state.ButtonId = buttonId;
        // Whole percent: a bar that only moves when the song changes is not
        // a progress bar.
        int progress = state.Progress < 0
            ? -1
            : (int)Math.Round(Math.Clamp(state.Progress, 0, 1) * 100);
        state.Progress = progress < 0 ? -1 : progress / 100d;
        string signature = JsonSerializer.Serialize(state);
        if (sent.TryGetValue(buttonId, out string? previous) && previous == signature) return;
        if (await PublishDeckStateAsync(writer, stateFlow, state, "integration", cancellationToken, read).ConfigureAwait(false))
            sent[buttonId] = signature;
    }

    private static async Task<bool> PublishDeckStateAsync(PacketWriter writer,
        VirtualDeckStateFlow flow, VirtualDeckState state, string source, CancellationToken ct,
        VirtualDeckStateFlow.Read? read = null)
    {
        if (!flow.Stamp(state, read ?? flow.BeginRead(state.ButtonId), source)) return false;
        await writer.WriteAsync(PacketType.VirtualDeckState, JsonSerializer.SerializeToUtf8Bytes(state),
            PacketFlags.None, ct).ConfigureAwait(false);
        return true;
    }

    private static Task SendUnavailableDeckStateAsync(
        PacketWriter writer,
        VirtualDeckStateFlow stateFlow,
        Dictionary<string, string> sent,
        string buttonId,
        CancellationToken cancellationToken,
        VirtualDeckStateFlow.Read? read = null) => SendTrackedDeckStateAsync(
            writer,
            stateFlow,
            sent,
            buttonId,
            new VirtualDeckState { Enabled = false, StateKnown = false },
            cancellationToken, read);

    private static string? PluginId(VirtualDeckAction action)
    {
        if (action.Settings.TryGetValue("pluginId", out string? configured)
            && !string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }
        string[] parts = action.Value.Split(
            '/',
            2,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 2 ? parts[0] : null;
    }

    private static string Setting(
        VirtualDeckAction action,
        string name,
        string fallback = "") =>
        action.Settings.TryGetValue(name, out string? value)
            && !string.IsNullOrWhiteSpace(value)
                ? value.Trim() : fallback;

    private static double DoubleSetting(
        VirtualDeckAction action,
        string name,
        double fallback) =>
        double.TryParse(
            Setting(action, name),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double value)
            && double.IsFinite(value) ? value : fallback;

    private static int IntSetting(
        VirtualDeckAction action,
        string name,
        int fallback) =>
        int.TryParse(
            Setting(action, name),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int value) ? value : fallback;

    private static double[] AddHistory(
        Dictionary<string, Queue<double>> histories,
        string metric,
        double? value)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            return [];
        }
        if (!histories.TryGetValue(metric, out Queue<double>? history))
        {
            history = new Queue<double>();
            histories[metric] = history;
        }
        if (value.HasValue)
        {
            history.Enqueue(value.Value);
            while (history.Count > 60)
            {
                history.Dequeue();
            }
        }
        return history.ToArray();
    }

    private static double? Statistic(
        double[] history,
        double? current,
        string statistic) => statistic.ToLowerInvariant() switch
    {
        "minimum" or "min" when history.Length > 0 => history.Min(),
        "maximum" or "max" when history.Length > 0 => history.Max(),
        "average" or "avg" when history.Length > 0 => history.Average(),
        _ => current,
    };

    private static string ThresholdColor(
        VirtualDeckAction action,
        double? value,
        string fallback)
    {
        if (!value.HasValue)
        {
            return fallback;
        }
        string color = Setting(action, "baseColor", fallback);
        for (int index = 1; index <= 3; index++)
        {
            double threshold = DoubleSetting(action, $"threshold{index}", double.NaN);
            string candidate = Setting(action, $"thresholdColor{index}");
            if (double.IsFinite(threshold)
                && value.Value >= threshold
                && candidate.Length == 7
                && candidate[0] == '#')
            {
                color = candidate;
            }
        }
        return color;
    }

    private static string MetricUnit(string metric) => metric switch
    {
        "cpu.temperature" or "gpu.temperature" or "storage.temperature" => "°C",
        "cpu.power" or "gpu.power" => " W",
        "cpu.clock" or "gpu.clock" => " MHz",
        "memory.used" or "memory.available" => " GB",
        "network.download" or "network.upload" => " Mbps",
        _ => metric.Length == 0 ? string.Empty : "%",
    };

    private static double MetricMaximum(string metric) => metric switch
    {
        "cpu.temperature" or "gpu.temperature" or "storage.temperature" => 100,
        "cpu.power" => 250,
        "gpu.power" => 600,
        "cpu.clock" => 6000,
        "gpu.clock" => 3500,
        "memory.used" or "memory.available" => 64,
        "network.download" or "network.upload" => 1000,
        _ => 100,
    };

    private static IReadOnlyList<VirtualDeckAction> VirtualDeckActions(
        VirtualDeckButton button)
    {
        return button.Actions.Count > 0
            ? button.Actions
            :
            [
                new VirtualDeckAction
                {
                    Type = button.Action,
                    Value = button.Value,
                },
            ];
    }

    private static async Task PushVirtualDeckProfileAsync(
        PacketWriter writer,
        VirtualDeckStateFlow stateFlow,
        IReadOnlyList<VirtualDeckProfile> profiles,
        string defaultProfileId,
        CancellationToken cancellationToken)
    {
        if (!profiles.Any(profile =>
                !string.IsNullOrWhiteSpace(profile.Application)))
        {
            return;
        }
        string selected = defaultProfileId;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(300));
        while (await timer.WaitForNextTickAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            string foreground = VirtualDeckForegroundApplication.Name();
            VirtualDeckProfile? match = profiles.FirstOrDefault(profile =>
                VirtualDeckForegroundApplication.Matches(
                    profile.Application,
                    foreground));
            string next = match?.Id ?? defaultProfileId;
            if (next.Equals(selected, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            selected = next;
            await PublishDeckStateAsync(writer, stateFlow,
                new VirtualDeckState { ProfileId = selected }, "foreground", cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task RunVirtualDeckAsync(
        PacketWriter writer,
        PacketReader reader,
        VirtualDeckLayout layout,
        HostOptions options,
        JsonElement capabilities,
        CancellationToken cancellationToken)
    {
        // Only images a button actually references are worth sending, and the
        // receiver already reports what it holds, so a key image reused across
        // pages - or shared with a media panel - transfers once.
        SmartHome.SmartHomeDeckControls.Normalize(layout);
        SmartHome.SmartHomeText.UseEnglish = !string.Equals(layout.DisplayLanguage, "zh-TW", StringComparison.OrdinalIgnoreCase);
        VirtualDeckProfile[] profiles = VirtualDeckProfiles(layout);
        if (profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
            .Any(button => button.Control == VirtualDeckButton.TrackListControl)
            && (!capabilities.TryGetProperty("virtualDeckTrackList", out JsonElement tracks)
                || tracks.ValueKind != JsonValueKind.True))
            throw new InvalidOperationException("Update the ScreenBridge Android app to use Spotify track lists.");
        if (profiles.SelectMany(profile => profile.Pages).SelectMany(page => page.Buttons)
            .Any(button => button.Control == VirtualDeckButton.ColorControl)
            && (!capabilities.TryGetProperty("virtualDeckColorPicker", out JsonElement colorPicker)
                || colorPicker.ValueKind != JsonValueKind.True))
            throw new InvalidOperationException("Update the ScreenBridge Android app to use RGB colour pickers.");
        string defaultProfileId = DefaultVirtualDeckProfileId(layout, profiles);
        VirtualDeckProfile defaultProfile = profiles.First(profile =>
            profile.Id.Equals(
                defaultProfileId,
                StringComparison.OrdinalIgnoreCase));
        bool reportVisibility = capabilities.TryGetProperty("virtualDeckVisibility", out var visibility)
            && visibility.ValueKind == JsonValueKind.True;
        HashSet<string> referenced = profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .SelectMany(button => new[] { button.Icon, button.ActiveIcon })
            .Select(VirtualDeckAsset.ReferencedId)
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> cachedHashes = ReadCachedHashes(capabilities);
        VirtualDeckAsset[] assets = layout.Assets
            .Where(asset => asset.IsImage && referenced.Contains(asset.Id)
                && asset.Sha256.Length == 64
                && asset.Length > 0
                && File.Exists(asset.Path))
            .ToArray();

        byte[] config = JsonSerializer.SerializeToUtf8Bytes(new
        {
            assets = assets.Select(asset => new
            {
                id = asset.Id,
                mime = asset.Mime,
                length = asset.Length,
                sha256 = asset.Sha256,
                cached = cachedHashes.Contains(asset.Sha256),
            }).ToArray(),
            version = VirtualDeckLayout.CurrentVersion,
            name = VirtualDeckName(options),
            displayLanguage = layout.DisplayLanguage,
            orientation = layout.Orientation,
            columns = layout.Columns,
            rows = layout.Rows,
            keyScale = layout.KeyScale,
            panelOpacity = layout.PanelOpacity,
            frameColor = layout.FrameColor,
            hideEmptyKeys = layout.HideEmptyKeys,
            defaultProfileId,
            reportVisibility,
            profiles = profiles.Select(profile => new
            {
                id = profile.Id,
                name = profile.Name,
                application = profile.Application,
                pages = profile.Pages.Select(page => DeckPagePayload(page)).ToArray(),
            }).ToArray(),
            // Kept in v2 for receivers that can render v2 key images but do
            // not yet expose smart profiles.
            pages = defaultProfile.Pages.Select(page => DeckPagePayload(page)).ToArray(),
        });
        await writer.WriteAsync(
                PacketType.VirtualDeckConfig,
                config,
                PacketFlags.None,
                cancellationToken)
            .ConfigureAwait(false);

        // Same shape as the media panel transfer: declared order, each image
        // terminated by its own commit, cached ones skipped entirely.
        await TransferDeckAssetsAsync(writer, reader,
            assets.Where(asset => !cachedHashes.Contains(asset.Sha256)), cancellationToken)
            .ConfigureAwait(false);

        Console.WriteLine(
            new HostEvent { Event = HostEvent.ReadyEvent }.ToLine());
        DiagnosticLog.Info(
            "VirtualDeckReady",
            $"Virtual Deck '{VirtualDeckName(options)}' is ready with "
                + $"{profiles.Length} profile(s).");

        Dictionary<string, VirtualDeckButton> buttons = profiles
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .ToDictionary(
                button => button.Id,
                StringComparer.OrdinalIgnoreCase);

        using var deckLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stateFlow = new VirtualDeckStateFlow();
        IEnumerable<VirtualDeckButton> initialSpotifyView = reportVisibility
            ? VirtualDeckVisibility.Buttons(defaultProfile, defaultProfile.Pages[0]) : buttons.Values;
        HashSet<string> visibleSpotify = initialSpotifyView
            .Select(button => button.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Task stateWatcher = PushVirtualDeckStateAsync(
            writer,
            stateFlow,
            buttons.Values,
            layout,
            options,
            deckLifetime.Token,
            button => Volatile.Read(ref visibleSpotify).Contains(button.Id));
        Task profileWatcher = PushVirtualDeckProfileAsync(
            writer,
            stateFlow,
            profiles,
            defaultProfileId,
            deckLifetime.Token);
        var controlQueues = new Dictionary<string, Channel<VirtualDeckEvent>>(StringComparer.OrdinalIgnoreCase);
        var controlWorkers = new List<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Packet packet = await reader
                    .ReadAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (packet.Type != PacketType.VirtualDeckEvent)
                {
                    throw new InvalidDataException(
                        $"Unexpected Android packet: {packet.Type}.");
                }
                VirtualDeckEvent? deckEvent =
                    JsonSerializer.Deserialize<VirtualDeckEvent>(
                        packet.Payload);
                if (deckEvent?.Event == "view")
                {
                    var owner = profiles.FirstOrDefault(profile => profile.Pages.Any(page => page.Id == deckEvent.ButtonId));
                    if (!reportVisibility || owner == null)
                        throw new InvalidDataException("Invalid Virtual Deck page visibility event.");
                    var page = owner.Pages.First(page => page.Id == deckEvent.ButtonId);
                    Volatile.Write(ref visibleSpotify, VirtualDeckVisibility.Buttons(owner, page)
                        .Select(button => button.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
                    SpotifyClient.RequestObserverRefresh();
                    continue;
                }
                if (deckEvent == null
                    || deckEvent.Event is not (
                        "press" or "double" or "long" or "down" or "up"
                        or "level" or "color" or "track")
                    || !buttons.TryGetValue(
                        deckEvent.ButtonId,
                        out VirtualDeckButton? button))
                {
                    throw new InvalidDataException(
                        "The Android device sent an invalid Virtual Deck event.");
                }
                if (deckEvent.Event == "track")
                {
                    if (button.Control != VirtualDeckButton.TrackListControl || deckEvent.TrackId.Length is < 1 or > 80)
                        throw new InvalidDataException("Invalid track list selection.");
                    VirtualDeckState state;
                    using var command = stateFlow.BeginCommand(button.Id);
                    try { state = await SpotifyClient.SelectTrackAsync(button, deckEvent.TrackId, cancellationToken).ConfigureAwait(false); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        DiagnosticLog.Warning("VirtualDeckTrackSelectionFailed", error.Message);
                        state = await SpotifyClient.ReadTrackListAsync(button, cancellationToken).ConfigureAwait(false);
                        if (state.TrackList!.Rows.Count == 0) state.TrackList.Message = "unavailable";
                        state.TrackList.Error = error.Message;
                    }
                    command.Dispose();
                    await PublishDeckStateAsync(writer, stateFlow, state, "spotify", cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (button.Control == VirtualDeckButton.TrackListControl) continue;
                if (deckEvent.Event is "level" or "color")
                {
                    if (deckEvent.Event == "level" && (deckEvent.Level is not (>= 0 and <= 100)
                        || button.Control is not (VirtualDeckButton.DialControl or VirtualDeckButton.FaderControl)
                            && SpotifyClient.ButtonOperation(button) != "nowplaying")
                        || deckEvent.Event == "color" && (button.Control != VirtualDeckButton.ColorControl
                            || !VirtualDeckColor.TryParse(deckEvent.Color, out _)))
                        throw new InvalidDataException("Invalid Virtual Deck control.");
                    if (!controlQueues.TryGetValue(button.Id, out Channel<VirtualDeckEvent>? controls))
                    {
                        controls = Channel.CreateBounded<VirtualDeckEvent>(new BoundedChannelOptions(1)
                        { SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest });
                        controlQueues.Add(button.Id, controls);
                        controlWorkers.Add(RunVirtualDeckControlAsync(controls.Reader, writer, stateFlow, button, deckLifetime.Token));
                    }
                    controls.Writer.TryWrite(deckEvent);
                    continue;
                }
                bool holdEvent = deckEvent.Event is "down" or "up";
                if (holdEvent)
                {
                    throw new InvalidDataException(
                        "The Android device sent a hold event for a non-hold action.");
                }
                try
                {
                    using var command = stateFlow.BeginCommand(button.Id);
                    VirtualDeckState? state =
                        await VirtualDeckActionExecutor.ExecuteWithStateAsync(
                            button,
                            holdEvent
                                ? deckEvent.Event == "down"
                                : deckEvent.Active,
                            deckEvent.Event switch
                            {
                                "double" => VirtualDeckAction.DoublePress,
                                "long" => VirtualDeckAction.LongPress,
                                _ => VirtualDeckAction.SinglePress,
                            },
                            PluginContext(layout, button, options),
                            cancellationToken)
                        .ConfigureAwait(false);
                    command.Dispose();
                    if (VirtualDeckActions(button).Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)))
                        SpotifyClient.RequestObserverRefresh();
                    if (state != null && !VirtualDeckActions(button).Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)))
                    {
                        state.ButtonId = button.Id;
                        await PublishDeckStateAsync(writer, stateFlow, state, "command", cancellationToken).ConfigureAwait(false);
                    }
                    DiagnosticLog.Debug(
                        "VirtualDeckAction",
                        $"Executed Virtual Deck action '{button.Action}'.");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    DiagnosticLog.Warning(
                        "VirtualDeckActionFailed",
                        $"Virtual Deck action '{button.Action}' failed: "
                            + error.Message);
                }
            }
        }
        finally
        {
            deckLifetime.Cancel();
            foreach (Channel<VirtualDeckEvent> controls in controlQueues.Values) controls.Writer.TryComplete();
            await StreamDeckPluginRuntime.ShutdownAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(controlWorkers.Append(stateWatcher).Append(profileWatcher))
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            if (cancellationToken.IsCancellationRequested)
            {
                await TrySendSessionEndAsync(writer).ConfigureAwait(false);
            }
        }
    }

    private static async Task RunVirtualDeckControlAsync(ChannelReader<VirtualDeckEvent> reader,
        PacketWriter writer, VirtualDeckStateFlow stateFlow, VirtualDeckButton button, CancellationToken cancellationToken)
    {
        long lastSentAt = 0;
        while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (lastSentAt != 0)
            {
                double interval = VirtualDeckActions(button).Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase))
                    ? (await SpotifyClient.ContinuousControlIntervalAsync(button, cancellationToken).ConfigureAwait(false)).TotalMilliseconds : 80;
                double remaining = interval - Stopwatch.GetElapsedTime(lastSentAt).TotalMilliseconds;
                if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining), cancellationToken).ConfigureAwait(false);
            }
            VirtualDeckEvent? latest = null;
            while (reader.TryRead(out VirtualDeckEvent? next)) latest = next;
            if (latest == null) continue;
            lastSentAt = Stopwatch.GetTimestamp();
            try
            {
                using var command = stateFlow.BeginCommand(button.Id);
                VirtualDeckState? state = latest.Event == "color"
                    ? await VirtualDeckActionExecutor.ExecuteColorAsync(button, latest.Color, cancellationToken).ConfigureAwait(false)
                    : await VirtualDeckActionExecutor.ExecuteLevelAsync(button, latest.Level!.Value, null, cancellationToken).ConfigureAwait(false);
                command.Dispose();
                if (VirtualDeckActions(button).Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)))
                    SpotifyClient.RequestObserverRefresh();
                if (state == null || reader.TryPeek(out _)
                    || VirtualDeckActions(button).Any(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase))) continue;
                state.ButtonId = button.Id;
                await PublishDeckStateAsync(writer, stateFlow, state, "command", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                DiagnosticLog.Warning("VirtualDeckControlFailed", error.Message);
            }
        }
    }

    private static StreamDeckPluginContext PluginContext(
        VirtualDeckLayout layout,
        VirtualDeckButton button,
        HostOptions options)
    {
        return StreamDeckPluginContext.Create(
            "screenbridge-android",
            VirtualDeckName(options),
            layout,
            button);
    }

    private static async Task TransferDeckAssetsAsync(
        PacketWriter writer,
        PacketReader reader,
        IEnumerable<VirtualDeckAsset> assets,
        CancellationToken cancellationToken)
    {
        using var transferLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task result = ReadDeckResultAsync(reader, transferLifetime.Token);
        Task sending = SendDeckAssetsAsync(writer, assets, transferLifetime.Token);
        try
        {
            if (await Task.WhenAny(result, sending).ConfigureAwait(false) == result)
            {
                await result.ConfigureAwait(false);
            }
            try
            {
                await sending.ConfigureAwait(false);
            }
            catch (IOException)
            {
                await Task.WhenAny(result, Task.Delay(1000, cancellationToken)).ConfigureAwait(false);
                if (result.IsFaulted && result.Exception?.InnerException is InvalidOperationException)
                    await result.ConfigureAwait(false);
                throw;
            }
            transferLifetime.CancelAfter(TimeSpan.FromSeconds(15));
            await result.ConfigureAwait(false);
        }
        finally
        {
            transferLifetime.Cancel();
            await IgnoreSessionShutdownAsync(sending).ConfigureAwait(false);
            await IgnoreSessionShutdownAsync(result).ConfigureAwait(false);
        }
    }

    private static async Task ReadDeckResultAsync(PacketReader reader, CancellationToken cancellationToken)
    {
        Packet packet = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (packet.Type != PacketType.VirtualDeckResult)
            throw new InvalidDataException($"Expected VirtualDeckResult, received {packet.Type}.");
        using JsonDocument result = JsonDocument.Parse(packet.Payload);
        if (result.RootElement.TryGetProperty("accepted", out JsonElement accepted)
            && accepted.ValueKind == JsonValueKind.True)
            return;
        string reason = result.RootElement.TryGetProperty("reason", out JsonElement value)
            ? value.GetString() ?? string.Empty : string.Empty;
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(reason)
            ? "The Android device could not activate Virtual Deck." : reason);
    }

    private static object DeckPagePayload(VirtualDeckPage page)
    {
        return new
        {
            id = page.Id,
            name = page.Name,
            buttons = page.Buttons.Select(button => new
            {
                id = button.Id,
                column = button.Column,
                row = button.Row,
                columnSpan = button.ColumnSpan,
                rowSpan = button.RowSpan,
                title = button.Title,
                showTitle = button.ShowTitle,
                icon = button.Icon,
                activeIcon = button.ActiveIcon,
                color = button.Color,
                activeColor = button.ActiveColor,
                action = button.Actions.FirstOrDefault()?.Type
                    ?? button.Action,
                value = button.Actions.FirstOrDefault()?.Value
                    ?? button.Value,
                actions = button.Actions,
                toggle = VirtualDeckButtonSemantics.HasToggleState(button),
                // A knob or a fader is dragged, not pressed, so the receiver
                // has to know before it can draw or handle one.
                control = button.Control,
                trackFontSize = VirtualDeckTrackListOptions.FontSize(button),
                trackCoverSize = VirtualDeckTrackListOptions.CoverSize(button),
                trackShowArtist = VirtualDeckTrackListOptions.ShowArtist(button),
                colorMode = VirtualDeckColor.Mode(button),
                minimum = VirtualDeckColor.TemperatureRange(button).Minimum,
                maximum = VirtualDeckColor.TemperatureRange(button).Maximum,
                // The receiver only delays a tap when the key actually has a
                // double press to wait for; every other key stays instant.
                hasDouble = button.Actions.Any(action => string.Equals(
                    action.Press,
                    VirtualDeckAction.DoublePress,
                    StringComparison.OrdinalIgnoreCase)),
                hasLong = button.Actions.Any(action => string.Equals(
                    action.Press,
                    VirtualDeckAction.LongPress,
                    StringComparison.OrdinalIgnoreCase)),
                pinned = button.Pinned,
            }).ToArray(),
        };
    }

    private static object MediaWidgetPayload(MediaWidgetDescriptor widget)
    {
        return new
        {
            id = widget.Id,
            kind = widget.Kind,
            metric = widget.Metric,
            secondaryMetric = widget.SecondaryMetric,
            title = widget.Title,
            secondaryTitle = widget.SecondaryTitle,
            text = widget.Text,
            style = widget.Style,
            centerX = widget.CenterX,
            centerY = widget.CenterY,
            width = widget.Width,
            height = widget.Height,
            minimum = widget.Minimum,
            maximum = widget.Maximum,
            strokeWidth = widget.StrokeWidth,
            innerStrokeWidth = widget.InnerStrokeWidth,
            showTitle = widget.ShowTitle,
            showLegend = widget.ShowLegend,
            showBorder = widget.ShowBorder,
            color = widget.Color,
            secondaryColor = widget.SecondaryColor,
            trackColor = widget.TrackColor,
            textColor = widget.TextColor,
            thresholds = widget.Thresholds.Select(entry => new
            {
                value = entry.Value,
                color = entry.Color,
            }).ToArray(),
        };
    }

    private static async Task RejectMediaInputAsync(
        PacketReader reader,
        CancellationToken cancellationToken)
    {
        Packet packet = await reader.ReadAsync(cancellationToken)
            .ConfigureAwait(false);
        throw new InvalidDataException(
            $"Unexpected Android packet: {packet.Type}.");
    }

    private static async Task SendMediaMetricsAsync(
        PacketWriter writer,
        MediaLayoutFile layout,
        CancellationToken cancellationToken)
    {
        IEnumerable<string> metrics = layout.Widgets
            .Where(widget => widget.Kind != "text")
            .SelectMany(widget => new[]
            {
                widget.Metric,
                widget.SecondaryMetric,
                widget.Style.CenterMetric,
            });

        // Sensors are the one part of a media panel that can be refused: the
        // elevation prompt may be declined, the agent may be missing from a
        // partial install, or a machine may simply expose nothing readable.
        // None of that is a reason to close a panel the user asked for - the
        // widgets already render an em dash when a value is absent, so the
        // layout keeps running and only the numbers go blank.
        HardwareMetricsSession? collector = null;
        try
        {
            collector = await HardwareMetricsSession
                .OpenAsync(metrics, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (
            error is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException
                or InvalidDataException
                // OpenAsync gives the agent thirty seconds to connect; that
                // deadline is its own token, so a hung agent surfaces here as
                // a cancellation the session must not be ended by.
                or OperationCanceledException)
        {
            DiagnosticLog.Warning(
                "MonitoringUnavailable",
                "Hardware monitoring is unavailable, so the panel will show "
                    + "no readings: " + error.Message);
        }

        try
        {
            var empty = new Dictionary<string, double>();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyDictionary<string, double> values = empty;
                if (collector != null)
                {
                    try
                    {
                        values = await collector.ReadAsync(cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                        when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error) when (
                        error is IOException
                            or ObjectDisposedException
                            or InvalidDataException
                            // Same story as above: ReadAsync carries its own
                            // ten-second deadline.
                            or OperationCanceledException)
                    {
                        // The agent died or went incoherent. Drop it and keep
                        // the panel alive on blank readings rather than
                        // reporting whatever it said last.
                        DiagnosticLog.Warning(
                            "MonitoringStopped",
                            "Hardware monitoring stopped mid-session: "
                                + error.Message);
                        await collector.DisposeAsync().ConfigureAwait(false);
                        collector = null;
                    }
                }
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    values,
                });
                await writer.WriteAsync(
                    PacketType.MediaMetrics,
                    payload,
                    PacketFlags.None,
                    cancellationToken).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(cancellationToken)
                .ConfigureAwait(false));
        }
        finally
        {
            if (collector != null)
            {
                await collector.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static HashSet<string> ReadCachedHashes(
        JsonElement capabilities)
    {
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (capabilities.TryGetProperty(
                "mediaCachedHashes",
                out JsonElement cached)
            && cached.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in cached.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String
                    && entry.GetString() is string hash
                    && hash.Length == 64)
                {
                    hashes.Add(hash);
                }
            }
        }
        return hashes;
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
            var sample = new HostEvent
            {
                Event = HostEvent.MetricsEvent,
                ActualFps = frames / seconds,
                TargetFps = targetFps,
                BitrateMbps = measuredBytes * 8 / seconds / 1_000_000,
            };
            sample = networkMetrics?.Describe(sample) ?? sample;
            Console.WriteLine(sample.ToLine());
            // Log the payload, not the stdout framing: the "@sb " prefix is
            // transport, and it only made the message harder to read.
            DiagnosticLog.Debug("StreamMetrics", sample.ToSummary());
            frames = 0;
            bytes = 0;
            interval.Restart();
        }
    }
}
