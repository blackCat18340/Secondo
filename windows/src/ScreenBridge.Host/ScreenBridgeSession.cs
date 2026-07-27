using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Host.Input;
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
        await using var transport = new AdbUsbTunnel(
            options.AdbPath,
            options.AdbPort,
            options.AdbSerial);
        UsbConnection connection = await transport
            .ConnectAsync(cancellationToken)
            .ConfigureAwait(false);
        await using Stream stream = connection.Stream;
        var writer = new PacketWriter(stream);
        var reader = new PacketReader(stream);

        byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
        {
            host = Environment.MachineName,
            hostId = options.HostId,
            pairingToken = options.PairingToken,
            purpose = "stream",
            version = "0.4.0",
            requestedWidth = options.Width,
            requestedHeight = options.Height,
            requestedFps = options.Fps,
            codec = "h264",
            usbSpeed = connection.UsbSpeed,
            touchEnabled = options.TouchEnabled,
        });
        await writer
            .WriteAsync(
                PacketType.Hello,
                hello,
                PacketFlags.None,
                cancellationToken)
            .ConfigureAwait(false);

        using var handshakeTimeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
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
                "The Android receiver did not answer the USB handshake within 12 seconds.");
        }
        if (capabilitiesPacket.Type == PacketType.PairingRequired)
        {
            throw new UnauthorizedAccessException(
                "Android requires ScreenBridge pairing. "
                + "Pair this device in ScreenBridge.App before streaming.");
        }
        if (capabilitiesPacket.Type != PacketType.Capabilities)
        {
            throw new InvalidDataException(
                $"Expected Capabilities, received {capabilitiesPacket.Type}.");
        }

        using JsonDocument capabilities = JsonDocument.Parse(
            capabilitiesPacket.Payload);
        CapabilitySelector.Validate(capabilities, options);
        byte[] videoConfig = JsonSerializer.SerializeToUtf8Bytes(new
        {
            mime = "video/avc",
            width = options.Width,
            height = options.Height,
            fps = options.Fps,
            bitrate = options.BitrateMbps * 1_000_000,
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
        {
            await using var source = new NativeCaptureSource(options);
            Task videoTask = SendVideoAsync(
                writer,
                source.ReadAllAsync(sessionCancellation.Token),
                options.Fps,
                sessionCancellation.Token);
            Task inputTask = ReceiveInputAsync(
                reader,
                touchInjector,
                sessionCancellation.Token);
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
                        videoTask == completed ? inputTask : videoTask)
                    .ConfigureAwait(false);
            }
        }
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
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Packet packet = await reader
                .ReadAsync(cancellationToken)
                .ConfigureAwait(false);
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
                interval.Restart();
            }
            lastFrameTimestamp = frameTimestamp;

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

            frames++;
            bytes += accessUnit.Data.Length;
            if (interval.Elapsed < TimeSpan.FromSeconds(2))
            {
                continue;
            }

            double seconds = interval.Elapsed.TotalSeconds;
            Console.WriteLine(
                $"{frames / seconds:F1}/{targetFps} fps, "
                + $"{bytes * 8 / seconds / 1_000_000:F1} Mbps");
            frames = 0;
            bytes = 0;
            interval.Restart();
        }
    }
}
