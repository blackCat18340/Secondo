using System.Diagnostics;
using System.Globalization;

namespace ScreenBridge.Windows.Adb;

public sealed record AdbDeviceDescriptor(
    string Serial,
    string State,
    string Model);

public sealed record AdbCommandResult(
    int ExitCode,
    string Output,
    string Error)
{
    public bool Succeeded => ExitCode == 0;

    public string Message
    {
        get
        {
            string value = string.IsNullOrWhiteSpace(Error)
                ? Output
                : Error;
            return string.IsNullOrWhiteSpace(value)
                ? "ADB 沒有提供錯誤訊息。"
                : value.Trim();
        }
    }

    /// <summary>
    /// True when "am start" reported a failure. It exits 0 even when the
    /// activity never came up, so the text is the only signal.
    /// </summary>
    public bool ActivityFailed
    {
        get
        {
            string response = Output + Environment.NewLine + Error;
            return response.Contains(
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
                    StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>
/// Owns the single formal ADB command path used by the Windows UI and Host.
/// It waits through USB re-enumeration and can rebuild an unresponsive ADB
/// daemon only when the caller confirms that no active stream would be cut.
/// </summary>
public sealed class AdbClient
{
    private static readonly SemaphoreSlim CommandGate = new(1, 1);
    private static readonly TimeSpan CommandSlice =
        TimeSpan.FromSeconds(12);
    private readonly string _adbPath;
    private readonly string? _serial;

    public AdbClient(string adbPath, string? serial = null)
    {
        if (string.IsNullOrWhiteSpace(adbPath))
        {
            throw new ArgumentException(
                "ADB executable path is required.",
                nameof(adbPath));
        }

        _adbPath = adbPath;
        _serial = string.IsNullOrWhiteSpace(serial)
            ? null
            : serial;
    }

    public async Task<IReadOnlyList<AdbDeviceDescriptor>> ListDevicesAsync(
        TimeSpan timeout,
        bool allowDaemonRestart,
        CancellationToken cancellationToken)
    {
        DateTime deadline = CreateDeadline(timeout);
        AdbCommandResult? lastResult = null;
        Exception? lastError = null;
        bool restarted = false;
        int consecutiveFailures = 0;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                lastResult = await ExecuteRawAsync(
                    useSelectedDevice: false,
                    RemainingSlice(deadline),
                    cancellationToken,
                    "devices",
                    "-l").ConfigureAwait(false);
                lastError = null;
                if (lastResult.Succeeded)
                {
                    return ParseDevices(lastResult.Output);
                }
            }
            catch (TimeoutException error)
            {
                lastError = error;
            }
            consecutiveFailures++;

            bool daemonFailed = lastError is TimeoutException
                || (lastResult != null
                    && IsDaemonFailure(lastResult));
            if (daemonFailed
                && allowDaemonRestart
                && !restarted
                && consecutiveFailures >= 2)
            {
                await RestartDaemonAsync(
                    deadline,
                    cancellationToken).ConfigureAwait(false);
                restarted = true;
                continue;
            }

            await DelayUntilRetryAsync(
                deadline,
                cancellationToken).ConfigureAwait(false);
        }

        if (lastError != null)
        {
            throw new IOException(
                "ADB daemon 沒有在期限內恢復。",
                lastError);
        }
        throw new IOException(
            $"ADB 無法列出 Android USB 裝置："
                + $"{lastResult?.Message ?? "沒有回應。"}");
    }

    public async Task WaitForDeviceAsync(
        TimeSpan timeout,
        bool allowDaemonRestart,
        CancellationToken cancellationToken)
    {
        string serial = RequiredSerial();
        DateTime deadline = CreateDeadline(timeout);
        AdbCommandResult? lastResult = null;
        Exception? lastError = null;
        bool restarted = false;
        DateTime nextReconnect = DateTime.MinValue;
        int consecutiveFailures = 0;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                lastResult = await ExecuteRawAsync(
                    useSelectedDevice: true,
                    RemainingSlice(deadline),
                    cancellationToken,
                    "get-state").ConfigureAwait(false);
                lastError = null;
                if (lastResult.Succeeded
                    && lastResult.Output.Trim().Equals(
                        "device",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            catch (TimeoutException error)
            {
                lastError = error;
            }
            consecutiveFailures++;

            bool daemonFailed = lastError is TimeoutException
                || (lastResult != null
                    && IsDaemonFailure(lastResult));
            if (daemonFailed
                && allowDaemonRestart
                && !restarted
                && consecutiveFailures >= 2)
            {
                await RestartDaemonAsync(
                    deadline,
                    cancellationToken).ConfigureAwait(false);
                restarted = true;
                continue;
            }

            if (DateTime.UtcNow >= nextReconnect
                && (lastResult == null
                    || IsTransientTransportFailure(lastResult)))
            {
                await ReconnectSelectedDeviceAsync(
                    deadline,
                    cancellationToken).ConfigureAwait(false);
                nextReconnect = DateTime.UtcNow.AddSeconds(3);
            }

            await DelayUntilRetryAsync(
                deadline,
                cancellationToken).ConfigureAwait(false);
        }

        string detail = lastResult?.Message
            ?? lastError?.Message
            ?? "裝置沒有回應。";
        if (detail.Contains(
                "unauthorized",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"Android 裝置 {serial} 尚未允許 USB 偵錯。"
                    + "請解鎖裝置並接受電腦的 RSA 授權後再試。");
        }
        throw new IOException(
            $"Android USB 裝置 {serial} 沒有進入可用狀態：{detail}");
    }

    public async Task<AdbCommandResult> ExecuteDeviceAsync(
        TimeSpan timeout,
        bool allowDaemonRestart,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        DateTime deadline = CreateDeadline(timeout);
        await WaitForDeviceUntilAsync(
            deadline,
            allowDaemonRestart,
            cancellationToken).ConfigureAwait(false);

        AdbCommandResult result = await ExecuteRawAsync(
            useSelectedDevice: true,
            Remaining(deadline),
            cancellationToken,
            arguments).ConfigureAwait(false);
        if (result.Succeeded
            || !IsTransientTransportFailure(result)
            || DateTime.UtcNow >= deadline)
        {
            return result;
        }

        await WaitForDeviceUntilAsync(
            deadline,
            allowDaemonRestart,
            cancellationToken).ConfigureAwait(false);
        return await ExecuteRawAsync(
            useSelectedDevice: true,
            Remaining(deadline),
            cancellationToken,
            arguments).ConfigureAwait(false);
    }

    public async Task<int> GetCurrentUserIdAsync(
        TimeSpan timeout,
        bool allowDaemonRestart,
        CancellationToken cancellationToken)
    {
        AdbCommandResult result = await ExecuteDeviceAsync(
            timeout,
            allowDaemonRestart,
            cancellationToken,
            "shell",
            "am",
            "get-current-user").ConfigureAwait(false);
        string value = result.Output.Trim();
        if (!result.Succeeded
            || !int.TryParse(
                value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int userId)
            || userId < 0)
        {
            throw new IOException(
                $"ADB 無法判斷 Android 目前使用者：{result.Message}");
        }
        return userId;
    }

    public static bool IsDaemonFailure(AdbCommandResult result)
    {
        string message = result.Message;
        return message.Contains(
                "failed to check server version",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "cannot connect to daemon",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "daemon not running",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "protocol fault",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "connection reset",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "server version",
                StringComparison.OrdinalIgnoreCase)
            || (result.ExitCode != 0
                && string.IsNullOrWhiteSpace(result.Output)
                && string.IsNullOrWhiteSpace(result.Error));
    }

    public static bool IsTransientTransportFailure(
        AdbCommandResult result)
    {
        string message = result.Message;
        return IsDaemonFailure(result)
            || message.Contains(
                "device offline",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "device not found",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "no devices/emulators found",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "unauthorized",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "transport",
                StringComparison.OrdinalIgnoreCase)
            || message.Contains(
                "connection closed",
                StringComparison.OrdinalIgnoreCase);
    }

    private async Task WaitForDeviceUntilAsync(
        DateTime deadline,
        bool allowDaemonRestart,
        CancellationToken cancellationToken)
    {
        await WaitForDeviceAsync(
            Remaining(deadline),
            allowDaemonRestart,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RestartDaemonAsync(
        DateTime deadline,
        CancellationToken cancellationToken)
    {
        await CommandGate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            try
            {
                _ = await ExecuteRawUnlockedAsync(
                    useSelectedDevice: false,
                    RemainingSlice(
                        deadline,
                        TimeSpan.FromSeconds(4)),
                    cancellationToken,
                    "kill-server").ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }

            await DelayUntilRetryAsync(
                deadline,
                cancellationToken).ConfigureAwait(false);
            AdbCommandResult start =
                await ExecuteRawUnlockedAsync(
                    useSelectedDevice: false,
                    RemainingSlice(deadline),
                    cancellationToken,
                    "start-server").ConfigureAwait(false);
            if (!start.Succeeded)
            {
                throw new IOException(
                    $"無法重新啟動 ADB daemon：{start.Message}");
            }

            while (DateTime.UtcNow < deadline)
            {
                AdbCommandResult health =
                    await ExecuteRawUnlockedAsync(
                        useSelectedDevice: false,
                        RemainingSlice(deadline),
                        cancellationToken,
                        "devices",
                        "-l").ConfigureAwait(false);
                if (health.Succeeded)
                {
                    return;
                }
                await DelayUntilRetryAsync(
                    deadline,
                    cancellationToken).ConfigureAwait(false);
            }
            throw new TimeoutException(
                "ADB daemon 已重新啟動，但控制連線沒有恢復。");
        }
        finally
        {
            CommandGate.Release();
        }
    }

    private async Task ReconnectSelectedDeviceAsync(
        DateTime deadline,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await ExecuteRawAsync(
                useSelectedDevice: true,
                RemainingSlice(deadline),
                cancellationToken,
                "reconnect").ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    private async Task<AdbCommandResult> ExecuteRawAsync(
        bool useSelectedDevice,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        await CommandGate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            return await ExecuteRawUnlockedAsync(
                useSelectedDevice,
                timeout,
                cancellationToken,
                arguments).ConfigureAwait(false);
        }
        finally
        {
            CommandGate.Release();
        }
    }

    private async Task<AdbCommandResult> ExecuteRawUnlockedAsync(
        bool useSelectedDevice,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        params string[] arguments)
    {
        using var timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        timeoutSource.CancelAfter(timeout);
        using Process process = CreateProcess(
            useSelectedDevice,
            arguments);
        if (!process.Start())
        {
            throw new InvalidOperationException("無法啟動 adb。");
        }

        Task<string> outputTask =
            process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask =
            process.StandardError.ReadToEndAsync();
        try
        {
            await process
                .WaitForExitAsync(timeoutSource.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
            {
                // ADB may launch its long-lived daemon as a child while this
                // short-lived client waits. Killing the whole tree here would
                // repeatedly terminate a healthy daemon during USB startup.
                process.Kill();
            }
            throw new TimeoutException(
                $"ADB 操作超過 {timeout.TotalSeconds:0.#} 秒。");
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
            throw;
        }

        return new AdbCommandResult(
            process.ExitCode,
            await outputTask.ConfigureAwait(false),
            await errorTask.ConfigureAwait(false));
    }

    private Process CreateProcess(
        bool useSelectedDevice,
        IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _adbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (useSelectedDevice)
        {
            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add(RequiredSerial());
        }
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        return new Process
        {
            StartInfo = startInfo,
        };
    }

    private string RequiredSerial()
    {
        return _serial
            ?? throw new InvalidOperationException(
                "This ADB operation requires a selected device serial.");
    }

    private static IReadOnlyList<AdbDeviceDescriptor> ParseDevices(
        string output)
    {
        var devices = new List<AdbDeviceDescriptor>();
        foreach (string line in output.Split(
                     new[] { '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2
                || parts[0].Equals(
                    "List",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string model = parts
                .Skip(2)
                .FirstOrDefault(part => part.StartsWith(
                    "model:",
                    StringComparison.OrdinalIgnoreCase))?
                ["model:".Length..]
                .Replace('_', ' ')
                ?? "Android 裝置";
            devices.Add(new AdbDeviceDescriptor(
                parts[0],
                parts[1],
                model));
        }
        return devices;
    }

    private static DateTime CreateDeadline(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        return DateTime.UtcNow + timeout;
    }

    private static TimeSpan Remaining(DateTime deadline)
    {
        TimeSpan remaining = deadline - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeoutException("ADB 操作等待逾時。");
        }
        return remaining;
    }

    private static TimeSpan RemainingSlice(DateTime deadline)
    {
        return RemainingSlice(deadline, CommandSlice);
    }

    private static TimeSpan RemainingSlice(
        DateTime deadline,
        TimeSpan maximum)
    {
        TimeSpan remaining = Remaining(deadline);
        return remaining < maximum ? remaining : maximum;
    }

    private static async Task DelayUntilRetryAsync(
        DateTime deadline,
        CancellationToken cancellationToken)
    {
        TimeSpan remaining = Remaining(deadline);
        TimeSpan delay = remaining < TimeSpan.FromMilliseconds(250)
            ? remaining
            : TimeSpan.FromMilliseconds(250);
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }
}
