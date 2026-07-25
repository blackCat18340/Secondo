using System.Net;
using System.Net.Sockets;
using ScreenBridge.Windows.Adb;

namespace ScreenBridge.Host.Usb;

internal sealed class AdbUsbTunnel : IAsyncDisposable
{
    private readonly AdbClient _adbClient;
    private readonly int _port;
    private bool _forwarded;

    internal AdbUsbTunnel(string adbPath, int port, string serial)
    {
        _adbClient = new AdbClient(adbPath, serial);
        _port = port;
    }

    public async Task<UsbConnection> ConnectAsync(
        CancellationToken cancellationToken)
    {
        await _adbClient.WaitForDeviceAsync(
            TimeSpan.FromSeconds(20),
            allowDaemonRestart: false,
            cancellationToken).ConfigureAwait(false);
        int userId = await _adbClient.GetCurrentUserIdAsync(
            TimeSpan.FromSeconds(20),
            allowDaemonRestart: false,
            cancellationToken).ConfigureAwait(false);
        string socketName = AdbBridgeEndpoint.SocketName(userId);
        AdbCommandResult launch = await RunAdbAsync(
            cancellationToken,
            "shell",
            "am",
            "start",
            "--user",
            userId.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            "-n",
            AdbBridgeEndpoint.ActivityName).ConfigureAwait(false);
        EnsureActivityStarted(launch);
        await WaitForBridgeSocketAsync(
            socketName,
            cancellationToken).ConfigureAwait(false);

        await RemoveForwardAsync(cancellationToken).ConfigureAwait(false);
        await RunAdbAsync(
            cancellationToken,
            "forward",
            $"tcp:{_port}",
            $"localabstract:{socketName}").ConfigureAwait(false);
        _forwarded = true;

        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = new TcpClient(AddressFamily.InterNetwork)
            {
                NoDelay = true,
                // Keep only about two milliseconds of 500 Mbps video in the
                // loopback TCP queue. A larger queue hides stalls by showing
                // old frames later.
                ReceiveBufferSize = 128 * 1024,
                SendBufferSize = 128 * 1024,
            };
            try
            {
                await client
                    .ConnectAsync(IPAddress.Loopback, _port, cancellationToken)
                    .ConfigureAwait(false);
                return new UsbConnection(
                    client.GetStream(),
                    "ADB-forwarded USB");
            }
            catch (SocketException)
            {
                client.Dispose();
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
        throw new TimeoutException("The Android ADB bridge socket did not open.");
    }

    private async Task WaitForBridgeSocketAsync(
        string socketName,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdbCommandResult result;
            try
            {
                result = await _adbClient.ExecuteDeviceAsync(
                        TimeSpan.FromSeconds(3),
                        allowDaemonRestart: false,
                        cancellationToken,
                        "shell",
                        "grep",
                        "-q",
                        $"@{socketName}",
                        "/proc/net/unix")
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
                await Task.Delay(100, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            catch (TimeoutException)
            {
                await Task.Delay(100, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }
            if (result.Succeeded)
            {
                return;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        throw new TimeoutException(
            "The Android ScreenBridge receiver did not finish starting.");
    }

    private async Task<AdbCommandResult> RunAdbAsync(
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        AdbCommandResult result =
            await _adbClient.ExecuteDeviceAsync(
                TimeSpan.FromSeconds(15),
                allowDaemonRestart: false,
                cancellationToken,
                arguments).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new IOException(
                $"ADB failed ({result.ExitCode}): {result.Message}");
        }
        return result;
    }

    private static void EnsureActivityStarted(AdbCommandResult result)
    {
        string response = result.Output + Environment.NewLine + result.Error;
        if (response.Contains(
                "Error:",
                StringComparison.OrdinalIgnoreCase)
            || response.Contains(
                "Error type",
                StringComparison.OrdinalIgnoreCase)
            || response.Contains(
                "Status: timeout",
                StringComparison.OrdinalIgnoreCase)
            || response.Contains(
                "Status: canceled",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Android ScreenBridge could not start for the current "
                + $"Android user: {result.Message}");
        }
    }

    private async Task RemoveForwardAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await _adbClient.ExecuteDeviceAsync(
                TimeSpan.FromSeconds(4),
                allowDaemonRestart: false,
                cancellationToken,
                "forward",
                "--remove",
                $"tcp:{_port}").ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (TimeoutException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_forwarded)
        {
            return;
        }

        try
        {
            await RemoveForwardAsync(CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _forwarded = false;
        }
    }
}

internal sealed record UsbConnection(Stream Stream, string UsbSpeed);
