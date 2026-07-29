using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Adb;

namespace ScreenBridge.App;

internal sealed class AndroidPairingService
{
    internal const int PackagedVersionCode = 23;
    internal const string PackagedVersionName = "0.6.0";

    private const int PairingPort = 28184;

    private readonly AdbClient _adbClient;
    private readonly bool _allowDaemonRestart;

    internal AndroidPairingService(
        string adbPath,
        string serial,
        bool allowDaemonRestart)
    {
        _adbClient = new AdbClient(adbPath, serial);
        _allowDaemonRestart = allowDaemonRestart;
    }

    internal async Task<bool> IsInstalledAsync(
        CancellationToken cancellationToken)
    {
        int userId = await GetCurrentUserIdAsync(cancellationToken);
        string user = UserArgument(userId);
        AdbCommandResult packages = await RunAdbAsync(
            TimeSpan.FromSeconds(20),
            cancellationToken,
            "shell",
            "pm",
            "list",
            "packages",
            "--user",
            user,
            AdbBridgeEndpoint.PackageName);
        bool packageInstalled = packages.Output
            .Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.Trim().Equals(
                $"package:{AdbBridgeEndpoint.PackageName}",
                StringComparison.OrdinalIgnoreCase));
        if (!packageInstalled)
        {
            return false;
        }

        AdbCommandResult activity = await RunAdbAsync(
            TimeSpan.FromSeconds(20),
            cancellationToken,
            "shell",
            "cmd",
            "package",
            "resolve-activity",
            "--brief",
            "--user",
            user,
            "-c",
            "android.intent.category.LAUNCHER",
            AdbBridgeEndpoint.PackageName);
        return activity.Output
            .Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.Trim().Equals(
                AdbBridgeEndpoint.ActivityName,
                StringComparison.OrdinalIgnoreCase));
    }

    internal async Task InstallAsync(
        string apkPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(apkPath))
        {
            throw new FileNotFoundException(
                "ScreenBridge 安裝包不完整，找不到 Android APK。",
                apkPath);
        }

        int userId = await GetCurrentUserIdAsync(cancellationToken);
        AdbCommandResult result = await RunAdbAsync(
            TimeSpan.FromMinutes(2),
            cancellationToken,
            "install",
            "--user",
            UserArgument(userId),
            "-r",
            apkPath);
        if (!result.Output.Contains(
                "Success",
                StringComparison.OrdinalIgnoreCase)
            && !result.Error.Contains(
                "Success",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "Android ScreenBridge 安裝沒有回報成功。"
                + Environment.NewLine
                + CombinedOutput(result));
        }
    }

    internal async Task<int?> GetInstalledVersionCodeAsync(
        CancellationToken cancellationToken)
    {
        AdbCommandResult result = await RunAdbAsync(
            TimeSpan.FromSeconds(20),
            cancellationToken,
            "shell",
            "dumpsys",
            "package",
            AdbBridgeEndpoint.PackageName);
        foreach (string line in result.Output.Split(
                     new[] { '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string value = line.Trim();
            const string prefix = "versionCode=";
            if (!value.StartsWith(
                    prefix,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int separator = value.IndexOf(' ', prefix.Length);
            string number = separator < 0
                ? value[prefix.Length..]
                : value[prefix.Length..separator];
            if (int.TryParse(number, out int versionCode))
            {
                return versionCode;
            }
        }
        return null;
    }

    internal async Task<PairingCredential> PairAsync(
        string hostId,
        string existingToken,
        int streamWidth,
        int streamHeight,
        Func<PairingChallenge, PairingDecision?> showChallenge,
        CancellationToken cancellationToken)
    {
        int userId = await GetCurrentUserIdAsync(cancellationToken);
        string user = UserArgument(userId);
        string socketName = AdbBridgeEndpoint.SocketName(userId);
        await RemoveForwardBestEffortAsync();
        await RunAdbAsync(
            TimeSpan.FromSeconds(15),
            cancellationToken,
            "shell",
            "am",
            "force-stop",
            "--user",
            user,
            AdbBridgeEndpoint.PackageName);
        await WaitForBridgeSocketStateAsync(
            socketName,
            listening: false,
            TimeSpan.FromSeconds(5),
            cancellationToken);
        AdbCommandResult launch = await RunAdbAsync(
            TimeSpan.FromSeconds(25),
            cancellationToken,
            "shell",
            "am",
            "start",
            "--user",
            user,
            "-W",
            "-n",
            AdbBridgeEndpoint.ActivityName,
            "--ei",
            "screenbridge_width",
            streamWidth.ToString(),
            "--ei",
            "screenbridge_height",
            streamHeight.ToString());
        EnsureActivityStarted(launch);
        await WaitForBridgeSocketStateAsync(
            socketName,
            listening: true,
            TimeSpan.FromSeconds(12),
            cancellationToken);

        try
        {
            await RunAdbAsync(
                TimeSpan.FromSeconds(20),
                cancellationToken,
                "forward",
                $"tcp:{PairingPort}",
                $"localabstract:{socketName}");

            using TcpClient client = await ConnectAsync(cancellationToken);
            await using NetworkStream stream = client.GetStream();
            var writer = new PacketWriter(stream);
            var reader = new PacketReader(stream);
            byte[] hello = JsonSerializer.SerializeToUtf8Bytes(new
            {
                host = Environment.MachineName,
                hostId,
                pairingToken = existingToken,
                purpose = "pair",
                version = PackagedVersionName,
            });
            await writer.WriteAsync(
                PacketType.Hello,
                hello,
                PacketFlags.None,
                cancellationToken);

            Packet response = await ReadWithTimeoutAsync(
                reader,
                TimeSpan.FromSeconds(15),
                cancellationToken);
            if (response.Type == PacketType.PairingResult)
            {
                return ParseSuccessfulResult(
                    response.Payload,
                    hostId,
                    existingToken);
            }
            if (response.Type != PacketType.PairingRequired)
            {
                throw new InvalidDataException(
                    $"Android 回傳非預期的 {response.Type} 封包。");
            }

            PairingChallenge challenge = ParseChallenge(response.Payload);
            PairingDecision? decision = showChallenge(challenge);
            if (decision == null)
            {
                throw new PairingCancelledException();
            }

            byte[] confirmation = JsonSerializer.SerializeToUtf8Bytes(new
            {
                requestId = challenge.RequestId,
                code = challenge.Code,
                rememberDevice = decision.RememberDevice,
            });
            await writer.WriteAsync(
                PacketType.PairingConfirm,
                confirmation,
                PacketFlags.None,
                cancellationToken);

            Packet result = await ReadWithTimeoutAsync(
                reader,
                TimeSpan.FromSeconds(challenge.ExpiresInSeconds + 10),
                cancellationToken);
            if (result.Type != PacketType.PairingResult)
            {
                throw new InvalidDataException(
                    $"Android 配對時回傳非預期的 {result.Type} 封包。");
            }
            return ParseSuccessfulResult(
                result.Payload,
                hostId,
                existingToken);
        }
        finally
        {
            await RemoveForwardBestEffortAsync();
        }
    }

    private async Task WaitForBridgeSocketStateAsync(
        string socketName,
        bool listening,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                AdbCommandResult sockets = await RunAdbAsync(
                    TimeSpan.FromSeconds(2),
                    cancellationToken,
                    "shell",
                    "cat",
                    "/proc/net/unix");
                if (HasListeningBridgeSocket(
                        sockets.Output,
                        socketName) == listening)
                {
                    return;
                }
            }
            catch (IOException)
            {
            }
            catch (TimeoutException)
            {
            }
            await Task.Delay(100, cancellationToken);
        }
        if (!listening)
        {
            throw new TimeoutException(
                "舊的 Android ScreenBridge USB 接收器沒有正常停止。");
        }
        throw new TimeoutException(
            "Android ScreenBridge 已開啟，但 USB 接收服務沒有完成啟動。");
    }

    private static bool HasListeningBridgeSocket(
        string socketTable,
        string socketName)
    {
        string expectedPath = $"@{socketName}";
        foreach (string line in socketTable.Split(
                     new[] { '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = line.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 8
                && fields[5] == "01"
                && fields[^1] == expectedPath)
            {
                return true;
            }
        }
        return false;
    }

    private async Task<TcpClient> ConnectAsync(
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = new TcpClient(AddressFamily.InterNetwork)
            {
                NoDelay = true,
                ReceiveBufferSize = 128 * 1024,
                SendBufferSize = 128 * 1024,
            };
            try
            {
                await client.ConnectAsync(
                    IPAddress.Loopback,
                    PairingPort,
                    cancellationToken);
                return client;
            }
            catch (SocketException)
            {
                client.Dispose();
                await Task.Delay(100, cancellationToken);
            }
        }
        throw new TimeoutException(
            "Android ScreenBridge 已啟動，但配對服務沒有回應。");
    }

    private async Task<int> GetCurrentUserIdAsync(
        CancellationToken cancellationToken)
    {
        return await _adbClient.GetCurrentUserIdAsync(
            TimeSpan.FromSeconds(20),
            _allowDaemonRestart,
            cancellationToken);
    }

    private static string UserArgument(int userId)
    {
        return userId.ToString(CultureInfo.InvariantCulture);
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
                "Android ScreenBridge 無法在目前的手機使用者中啟動："
                + CombinedOutput(result));
        }
    }

    private async Task<AdbCommandResult> RunAdbAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        AdbCommandResult result =
            await _adbClient.ExecuteDeviceAsync(
                timeout,
                _allowDaemonRestart,
                cancellationToken,
                arguments);
        if (result.ExitCode != 0)
        {
            throw new IOException(
                $"ADB 失敗（{result.ExitCode}）：{CombinedOutput(result)}");
        }
        return result;
    }

    private async Task RemoveForwardBestEffortAsync()
    {
        try
        {
            _ = await RunAdbAsync(
                TimeSpan.FromSeconds(3),
                CancellationToken.None,
                "forward",
                "--remove",
                $"tcp:{PairingPort}");
        }
        catch
        {
        }
    }

    private static async Task<Packet> ReadWithTimeoutAsync(
        PacketReader reader,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            return await reader.ReadAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "等待 Android ScreenBridge 回應配對要求逾時。");
        }
    }

    private static PairingChallenge ParseChallenge(byte[] payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        int expiresInSeconds = root.TryGetProperty(
                "expiresInSeconds",
                out JsonElement expiry)
            ? Math.Clamp(expiry.GetInt32(), 30, 180)
            : 120;
        return new PairingChallenge(
            RequiredString(root, "requestId"),
            RequiredString(root, "code"),
            RequiredString(root, "deviceId"),
            RequiredString(root, "deviceName"),
            expiresInSeconds);
    }

    private static PairingCredential ParseSuccessfulResult(
        byte[] payload,
        string hostId,
        string existingToken)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;
        bool approved = root.TryGetProperty(
                "approved",
                out JsonElement approval)
            && approval.GetBoolean();
        if (!approved)
        {
            string reason = OptionalString(root, "reason");
            throw new UnauthorizedAccessException(
                string.IsNullOrWhiteSpace(reason)
                    ? "Android 裝置拒絕了 ScreenBridge 配對。"
                    : reason);
        }

        string token = OptionalString(root, "pairingToken");
        if (string.IsNullOrWhiteSpace(token))
        {
            token = existingToken;
        }
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidDataException(
                "Android 配對成功但沒有提供配對權杖。");
        }
        bool rememberedHost = root.TryGetProperty(
                "rememberedHost",
                out JsonElement remembered)
            && remembered.GetBoolean();
        return new PairingCredential(
            hostId,
            token,
            RequiredString(root, "deviceId"),
            RequiredString(root, "deviceName"),
            rememberedHost,
            false);
    }

    private static string RequiredString(JsonElement root, string name)
    {
        string value = OptionalString(root, name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException(
                $"Android 配對回應缺少 {name}。")
            : value;
    }

    private static string OptionalString(JsonElement root, string name)
    {
        return root.TryGetProperty(name, out JsonElement property)
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string CombinedOutput(AdbCommandResult result)
    {
        return result.Message;
    }
}

internal sealed record PairingChallenge(
    string RequestId,
    string Code,
    string DeviceId,
    string DeviceName,
    int ExpiresInSeconds);

internal sealed record PairingDecision(bool RememberDevice);

internal sealed record PairingCredential(
    string HostId,
    string PairingToken,
    string DeviceId,
    string DeviceName,
    bool RememberedHost,
    bool RememberedDevice);

internal sealed class PairingCancelledException : OperationCanceledException
{
}

internal sealed class AndroidUpdatePendingException
    : OperationCanceledException
{
}
