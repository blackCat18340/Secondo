using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Secondo.Windows.Diagnostics;

namespace Secondo.Windows.Display;

public static class WallpaperEngineMonitorGuard
{
    private const string EventWindowClassName = "WPEEventWindow";
    private const uint WmClose = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int DuplicateLocationGraceSeconds = 5;

    private static readonly string[] WallpaperEngineProcessNames =
    {
        "wallpaper32",
        "wallpaper64",
    };

    private static readonly TimeSpan ConfigFlushTimeout =
        TimeSpan.FromMilliseconds(4500);
    private static readonly TimeSpan ConfigPollInterval =
        TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan GracefulExitTimeout =
        TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RelaunchReadyTimeout =
        TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TimestampAdvanceCap =
        TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan PostExitSettleDelay =
        TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan PostRelaunchSettleDelay =
        TimeSpan.FromMilliseconds(300);

    private static readonly JsonDocumentOptions ConfigJsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    internal readonly record struct MonitorMapEntry(
        int Location,
        long Timestamp);

    internal enum ReloadDecisionKind
    {
        NotNeeded,
        WaitForConfigFlush,
        ReloadRequired,
    }

    internal readonly record struct ReloadDecision(
        ReloadDecisionKind Kind,
        long MaxActiveTimestamp);

    internal static string NormalizeMonitorDevicePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        return path.Trim().Replace('\\', '/');
    }

    internal static bool TryReadManagedMonitorMap(
        string json,
        string userName,
        out Dictionary<string, MonitorMapEntry> monitorMap)
    {
        monitorMap = new Dictionary<string, MonitorMapEntry>(
            StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)
            || string.IsNullOrWhiteSpace(userName))
        {
            return false;
        }

        using JsonDocument document = JsonDocument.Parse(
            json,
            ConfigJsonOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryGetPropertyIgnoreCase(
                document.RootElement,
                userName,
                out JsonElement accountElement)
            || accountElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryGetPropertyIgnoreCase(
                accountElement,
                "general",
                out JsonElement generalElement)
            || generalElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryGetPropertyIgnoreCase(
                generalElement,
                "user",
                out JsonElement userElement)
            || userElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (TryGetPropertyIgnoreCase(
                userElement,
                "monitordetection",
                out JsonElement detectionElement)
            && detectionElement.ValueKind == JsonValueKind.String)
        {
            string? mode = detectionElement.GetString();
            if (!string.IsNullOrWhiteSpace(mode)
                && !mode.Equals(
                    "managed",
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (!TryGetPropertyIgnoreCase(
                userElement,
                "monitormap",
                out JsonElement mapElement)
            || mapElement.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        foreach (JsonProperty entryProperty in mapElement.EnumerateObject())
        {
            if (entryProperty.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            if (!TryGetPropertyIgnoreCase(
                    entryProperty.Value,
                    "location",
                    out JsonElement locationElement)
                || !locationElement.TryGetInt32(out int location))
            {
                continue;
            }

            long timestamp = 0;
            if (TryGetPropertyIgnoreCase(
                    entryProperty.Value,
                    "timestamp",
                    out JsonElement timestampElement))
            {
                if (timestampElement.TryGetInt64(out long int64Ts))
                {
                    timestamp = int64Ts;
                }
                else if (timestampElement.TryGetDouble(out double doubleTs))
                {
                    timestamp = (long)doubleTs;
                }
            }

            string normalizedKey = NormalizeMonitorDevicePath(
                entryProperty.Name);
            if (string.IsNullOrEmpty(normalizedKey))
            {
                continue;
            }
            if (!monitorMap.TryGetValue(normalizedKey, out MonitorMapEntry existing)
                || timestamp >= existing.Timestamp)
            {
                monitorMap[normalizedKey] = new MonitorMapEntry(
                    location,
                    timestamp);
            }
        }

        return true;
    }

    internal static ReloadDecision EvaluateReloadNeed(
        IReadOnlyDictionary<string, MonitorMapEntry> monitorMap,
        IReadOnlyCollection<string> activeSecondoPaths,
        IReadOnlyCollection<string> allActivePaths,
        long wpeStartUnixSeconds,
        long nowUnixSeconds)
    {
        var secondoSet = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        foreach (string path in activeSecondoPaths)
        {
            string normalized = NormalizeMonitorDevicePath(path);
            if (!string.IsNullOrEmpty(normalized))
            {
                secondoSet.Add(normalized);
            }
        }
        if (secondoSet.Count == 0)
        {
            return new ReloadDecision(ReloadDecisionKind.NotNeeded, 0);
        }

        foreach (string secondoPath in secondoSet)
        {
            if (!monitorMap.ContainsKey(secondoPath))
            {
                return new ReloadDecision(
                    ReloadDecisionKind.WaitForConfigFlush,
                    0);
            }
        }

        var activeUnion = new HashSet<string>(
            secondoSet,
            StringComparer.OrdinalIgnoreCase);
        foreach (string path in allActivePaths)
        {
            string normalized = NormalizeMonitorDevicePath(path);
            if (!string.IsNullOrEmpty(normalized))
            {
                activeUnion.Add(normalized);
            }
        }

        bool needsReload = false;
        long maxActiveTimestamp = 0;
        var seenLocations = new HashSet<int>();
        bool duplicateActiveLocation = false;

        foreach (string activePath in activeUnion)
        {
            if (!monitorMap.TryGetValue(activePath, out MonitorMapEntry entry))
            {
                continue;
            }
            if (entry.Timestamp > maxActiveTimestamp)
            {
                maxActiveTimestamp = entry.Timestamp;
            }
            if (entry.Timestamp >= wpeStartUnixSeconds)
            {
                needsReload = true;
            }
            if (!seenLocations.Add(entry.Location))
            {
                duplicateActiveLocation = true;
            }
        }

        if (duplicateActiveLocation
            && nowUnixSeconds >= wpeStartUnixSeconds
                + DuplicateLocationGraceSeconds)
        {
            needsReload = true;
        }

        return needsReload
            ? new ReloadDecision(
                ReloadDecisionKind.ReloadRequired,
                maxActiveTimestamp)
            : new ReloadDecision(ReloadDecisionKind.NotNeeded, 0);
    }

    public static async Task PrepareBeforeAddingDisplayAsync(
        IReadOnlyCollection<string> activeSecondoMonitorPaths,
        IReadOnlyCollection<string> allActiveMonitorPaths,
        CancellationToken cancellationToken = default)
    {
        if (activeSecondoMonitorPaths == null
            || activeSecondoMonitorPaths.Count == 0)
        {
            return;
        }

        int currentSessionId = Process.GetCurrentProcess().SessionId;
        RunningWallpaperEngine? instance = TryFindRunningWallpaperEngine(
            currentSessionId);
        if (instance == null)
        {
            return;
        }

        using Process wpeProcess = instance.Process;
        string? exeDir = Path.GetDirectoryName(instance.ExecutablePath);
        if (string.IsNullOrWhiteSpace(exeDir))
        {
            return;
        }

        string configPath = Path.Combine(exeDir, "config.json");
        if (!File.Exists(configPath))
        {
            return;
        }

        string userName = Environment.UserName;
        long wpeStartUnix = instance.StartTimeUtc.ToUnixTimeSeconds();
        ReloadDecision? finalDecision = await WaitForReloadDecisionAsync(
            configPath,
            userName,
            activeSecondoMonitorPaths,
            allActiveMonitorPaths ?? Array.Empty<string>(),
            wpeStartUnix,
            cancellationToken);
        if (finalDecision == null
            || finalDecision.Value.Kind != ReloadDecisionKind.ReloadRequired)
        {
            return;
        }

        await ReloadWallpaperEngineAsync(
            wpeProcess,
            instance.ExecutablePath,
            exeDir,
            currentSessionId,
            finalDecision.Value.MaxActiveTimestamp,
            cancellationToken);
    }

    private static async Task<ReloadDecision?> WaitForReloadDecisionAsync(
        string configPath,
        string userName,
        IReadOnlyCollection<string> activeSecondoPaths,
        IReadOnlyCollection<string> allActivePaths,
        long wpeStartUnix,
        CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string json = await ReadFileSharedAsync(
                    configPath,
                    cancellationToken);
                if (!TryReadManagedMonitorMap(
                        json,
                        userName,
                        out Dictionary<string, MonitorMapEntry> monitorMap))
                {
                    return new ReloadDecision(ReloadDecisionKind.NotNeeded, 0);
                }

                long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                ReloadDecision decision = EvaluateReloadNeed(
                    monitorMap,
                    activeSecondoPaths,
                    allActivePaths,
                    wpeStartUnix,
                    nowUnix);
                if (decision.Kind != ReloadDecisionKind.WaitForConfigFlush)
                {
                    return decision;
                }
            }
            catch (IOException)
            {
            }
            catch (JsonException)
            {
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }

            if (deadline.Elapsed >= ConfigFlushTimeout)
            {
                DiagnosticLog.Info(
                    "display.wpe_guard_skip",
                    "Wallpaper Engine config.json did not flush active Secondo monitor paths before timeout; skipping reload.");
                return null;
            }

            await Task.Delay(ConfigPollInterval, cancellationToken);
        }
    }

    private static async Task ReloadWallpaperEngineAsync(
        Process wpeProcess,
        string exePath,
        string exeDir,
        int currentSessionId,
        long maxActiveTimestamp,
        CancellationToken cancellationToken)
    {
        try
        {
            if (wpeProcess.HasExited)
            {
                return;
            }
        }
        catch (Win32Exception)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        IntPtr eventWindow = FindEventWindow(wpeProcess.Id);
        if (eventWindow == IntPtr.Zero)
        {
            DiagnosticLog.Warning(
                "display.wpe_guard_no_window",
                "Could not locate WPEEventWindow for Wallpaper Engine; skipping reload.");
            return;
        }

        DiagnosticLog.Info(
            "display.wpe_guard_reloading",
            "Reloading Wallpaper Engine cleanly before adding another Secondo display so its in-memory monitor map includes existing Secondo displays.");

        if (!PostMessage(eventWindow, WmClose, IntPtr.Zero, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            DiagnosticLog.Warning(
                "display.wpe_guard_close_denied",
                $"PostMessage(WM_CLOSE) to WPEEventWindow failed (Win32 error {error}); skipping reload.");
            return;
        }

        using (var exitCts = CancellationTokenSource.CreateLinkedTokenSource(
                   cancellationToken))
        {
            exitCts.CancelAfter(GracefulExitTimeout);
            try
            {
                await wpeProcess.WaitForExitAsync(exitCts.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                DiagnosticLog.Warning(
                    "display.wpe_guard_exit_timeout",
                    "Wallpaper Engine did not exit within the graceful timeout; continuing without killing it.");
                return;
            }
            catch (Win32Exception)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }

        await Task.Delay(PostExitSettleDelay, cancellationToken);

        var tickWait = Stopwatch.StartNew();
        while (DateTimeOffset.UtcNow.ToUnixTimeSeconds() <= maxActiveTimestamp
               && tickWait.Elapsed < TimestampAdvanceCap)
        {
            await Task.Delay(100, cancellationToken);
        }

        RunningWallpaperEngine? alreadyRestarted = TryFindRunningWallpaperEngine(
            currentSessionId);
        if (alreadyRestarted != null)
        {
            alreadyRestarted.Process.Dispose();
            await Task.Delay(PostRelaunchSettleDelay, cancellationToken);
            return;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = "-silent",
            WorkingDirectory = exeDir,
            UseShellExecute = false,
        };

        using Process? restarted = Process.Start(startInfo);
        if (restarted == null)
        {
            DiagnosticLog.Warning(
                "display.wpe_guard_relaunch_failed",
                "Failed to relaunch Wallpaper Engine after clean exit.");
            return;
        }

        await WaitForWallpaperEngineReadyAsync(restarted, cancellationToken);
        await Task.Delay(PostRelaunchSettleDelay, cancellationToken);
        DiagnosticLog.Info(
            "display.wpe_guard_reloaded",
            "Wallpaper Engine reloaded cleanly.");
    }

    private static async Task WaitForWallpaperEngineReadyAsync(
        Process process,
        CancellationToken cancellationToken)
    {
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < RelaunchReadyTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (process.HasExited)
                {
                    return;
                }
            }
            catch (Win32Exception)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            if (FindEventWindow(process.Id) != IntPtr.Zero)
            {
                int remainingMs = (int)Math.Max(
                    500,
                    (RelaunchReadyTimeout - wait.Elapsed).TotalMilliseconds);
                await Task.Run(
                    () => TryWaitForInputIdle(process, remainingMs),
                    cancellationToken);
                return;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    private static void TryWaitForInputIdle(Process process, int timeoutMs)
    {
        try
        {
            process.WaitForInputIdle(timeoutMs);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private static async Task<string> ReadFileSharedAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private static RunningWallpaperEngine? TryFindRunningWallpaperEngine(
        int currentSessionId)
    {
        foreach (string processName in WallpaperEngineProcessNames)
        {
            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(processName);
            }
            catch (InvalidOperationException)
            {
                continue;
            }
            catch (Win32Exception)
            {
                continue;
            }

            Process? matchedProcess = null;
            string? matchedPath = null;
            DateTimeOffset matchedStartUtc = default;

            foreach (Process candidate in candidates)
            {
                bool keep = false;
                try
                {
                    if (matchedProcess == null
                        && candidate.SessionId == currentSessionId
                        && FindEventWindow(candidate.Id) != IntPtr.Zero)
                    {
                        string? exePath = TryGetProcessImagePath(candidate);
                        if (!string.IsNullOrWhiteSpace(exePath))
                        {
                            matchedStartUtc = new DateTimeOffset(
                                candidate.StartTime.ToUniversalTime(),
                                TimeSpan.Zero);
                            matchedPath = exePath;
                            matchedProcess = candidate;
                            keep = true;
                        }
                    }
                }
                catch (Win32Exception)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (NotSupportedException)
                {
                }
                finally
                {
                    if (!keep)
                    {
                        candidate.Dispose();
                    }
                }
            }

            if (matchedProcess != null && matchedPath != null)
            {
                return new RunningWallpaperEngine(
                    matchedProcess,
                    matchedPath,
                    matchedStartUtc);
            }
        }

        return null;
    }

    private static string? TryGetProcessImagePath(Process process)
    {
        IntPtr handle = OpenProcess(
            ProcessQueryLimitedInformation,
            false,
            (uint)process.Id);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                int length = buffer.Capacity;
                if (QueryFullProcessImageName(handle, 0, buffer, ref length)
                    && length > 0)
                {
                    return buffer.ToString(0, length);
                }
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        try
        {
            return process.MainModule?.FileName;
        }
        catch (Win32Exception)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IntPtr FindEventWindow(int processId)
    {
        IntPtr topLevel = FindEventWindowUnderParent(IntPtr.Zero, processId);
        if (topLevel != IntPtr.Zero)
        {
            return topLevel;
        }
        return FindEventWindowUnderParent(new IntPtr(-3), processId);
    }

    private static IntPtr FindEventWindowUnderParent(
        IntPtr parent,
        int processId)
    {
        IntPtr current = IntPtr.Zero;
        while (true)
        {
            current = FindWindowEx(
                parent,
                current,
                EventWindowClassName,
                null);
            if (current == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            _ = GetWindowThreadProcessId(current, out uint windowPid);
            if (windowPid == (uint)processId)
            {
                return current;
            }
        }
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name.Equals(
                    propertyName,
                    StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private sealed class RunningWallpaperEngine
    {
        internal RunningWallpaperEngine(
            Process process,
            string executablePath,
            DateTimeOffset startTimeUtc)
        {
            Process = process;
            ExecutablePath = executablePath;
            StartTimeUtc = startTimeUtc;
        }

        internal Process Process { get; }
        internal string ExecutablePath { get; }
        internal DateTimeOffset StartTimeUtc { get; }
    }

    [DllImport(
        "user32.dll",
        EntryPoint = "FindWindowExW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    private static extern IntPtr FindWindowEx(
        IntPtr hwndParent,
        IntPtr hwndChildAfter,
        string lpszClass,
        string? lpszWindow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(
        IntPtr hWnd,
        out uint lpdwProcessId);

    [DllImport(
        "user32.dll",
        EntryPoint = "PostMessageW",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        IntPtr hWnd,
        uint msg,
        IntPtr wParam,
        IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(
        uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle,
        uint dwProcessId);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "QueryFullProcessImageNameW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        uint dwFlags,
        StringBuilder lpExeName,
        ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
