using System.Windows.Threading;

namespace Secondo.App;

/// <summary>
/// Launching, watching, and stopping Secondo Host processes, plus parsing what they report on stdout.
/// </summary>
public partial class MainWindow
{
    private static async Task StopHostProcessAsync(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            SignalHostProcessStop(process);
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromMilliseconds(1500));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    private static void SignalHostProcessStop(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            process.StandardInput.WriteLine("stop");
            process.StandardInput.Flush();
            process.StandardInput.Close();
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
    }

    private static void StopOrphanedHostProcesses()
    {
        string hostPath;
        try
        {
            hostPath = ToolLocator.FindHost();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        int sessionId;
        using (Process current = Process.GetCurrentProcess())
        {
            sessionId = current.SessionId;
        }
        foreach (Process process in
                 Process.GetProcessesByName("Secondo.Host"))
        {
            try
            {
                if (process.SessionId != sessionId
                    || !string.Equals(
                        process.MainModule?.FileName,
                        hostPath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(1000);
                }
            }
            catch (SystemException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    private static async Task RemoveAdbForwardAsync(
        string deviceSerial,
        int adbPort)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ToolLocator.FindAdb(),
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            AddArguments(
                startInfo,
                "-s",
                deviceSerial,
                "forward",
                "--remove",
                $"tcp:{adbPort}");
            using Process? process = Process.Start(startInfo);
            if (process == null)
            {
                return;
            }
            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (IOException)
        {
        }
        catch (SystemException)
        {
        }
    }

    private static DiagnosticLogContext CreateLogContext(
        StreamProcessState state)
    {
        return new DiagnosticLogContext
        {
            SessionId = state.SessionId,
            DisplaySlot = state.DisplayDeviceName,
            DeviceIdHash = DiagnosticLog.HashIdentifier(
                state.DeviceAssignmentKey),
            Transport = state.Transport == DeviceTransport.Usb
                ? "USB"
                : "Wi-Fi",
        };
    }

    private void Process_OutputDataReceived(
        StreamProcessState state,
        DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not string outputData)
        {
            return;
        }
        HostEvent? hostEvent = HostEvent.TryParse(outputData);
        if (hostEvent == null)
        {
            DiagnosticLog.Debug(
                "HostOutput",
                outputData,
                CreateLogContext(state));
            return;
        }
        if (hostEvent.Event == HostEvent.ReadyEvent
            && state.DisplayDeviceName.Equals(
                TouchpadSessionKey,
                StringComparison.OrdinalIgnoreCase))
        {
            state.IsReady = true;
            DiagnosticLog.Info(
                "TouchpadReady",
                "The touchpad session is ready.",
                CreateLogContext(state));
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    UpdateTouchpadCard();
                    // The open panel said Connecting until it was reopened.
                    if (_settingsMode == SettingsPanelMode.Touchpad)
                    {
                        SetStreamStatus(
                            StreamStatusKind.Live,
                            LocalizationManager.Text("已就緒", "Ready"),
                            state.DeviceDisplayName);
                    }
                    UpdateActionStates();
                }));
            return;
        }
        if (hostEvent.Event == HostEvent.ReadyEvent
            && IsMediaPanelSession(state.DisplayDeviceName))
        {
            state.IsReady = true;
            DiagnosticLog.Info(
                "MediaPanelReady",
                "The media panel session is ready.",
                CreateLogContext(state));
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    UpdateMediaPanelCards();
                    if (_settingsMode == SettingsPanelMode.MediaPanel
                        && string.Equals(
                            SelectedMediaPanelSessionKey,
                            state.DisplayDeviceName,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        SetStreamStatus(
                            StreamStatusKind.Live,
                            LocalizationManager.Text(
                                "媒體面板已就緒",
                                "Media panel ready"),
                            state.DeviceDisplayName);
                    }
                    UpdateActionStates();
                }));
            return;
        }
        if (hostEvent.Event == HostEvent.ReadyEvent
            && state.DisplayDeviceName.Equals(
                VirtualDeckSessionKey,
                StringComparison.OrdinalIgnoreCase))
        {
            state.IsReady = true;
            DiagnosticLog.Info(
                "VirtualDeckReady",
                "The Virtual Deck session is ready.",
                CreateLogContext(state));
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new Action(() =>
                {
                    UpdateVirtualDeckCard();
                    if (_settingsMode == SettingsPanelMode.VirtualDeck)
                    {
                        SetStreamStatus(
                            StreamStatusKind.Live,
                            (string)FindResource("VirtualDeck.Ready"),
                            state.DeviceDisplayName);
                    }
                    UpdateActionStates();
                }));
            return;
        }
        if (hostEvent.Event != HostEvent.MetricsEvent)
        {
            DiagnosticLog.Debug(
                "HostOutput",
                outputData,
                CreateLogContext(state));
            return;
        }
        // The host already logs each sample, and the numbers are on screen.
        // A second copy here buried every other event under metrics spam.
        StreamMetrics? metrics = ToStreamMetrics(hostEvent);
        if (metrics == null)
        {
            return;
        }
        // A display session sends no ready line: its first sample is the
        // moment frames reach the device, so the tile stops saying Connecting.
        bool firstSample = !state.IsReady;
        state.IsReady = true;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (firstSample)
                {
                    RenderDisplayTopology();
                }
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    SetStreamStatus(
                        StreamStatusKind.Live,
                        LocalizationManager.Text("串流中", "Streaming"),
                        hostEvent.ToSummary(),
                        metrics);
                }
            }));
    }

    private void Process_ErrorDataReceived(
        StreamProcessState state,
        DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not string errorData
            || string.IsNullOrWhiteSpace(errorData))
        {
            return;
        }
        string trimmedError = errorData.TrimStart();
        if (trimmedError.StartsWith(
                "at ",
                StringComparison.Ordinal)
            || trimmedError.StartsWith(
                "--- End of ",
                StringComparison.Ordinal))
        {
            return;
        }
        DiagnosticLog.Error(
            "HostError",
            errorData,
            context: CreateLogContext(state));
        string failureStatus;
        string failureDetail;
        if (errorData.Contains(
                "no devices",
                StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "找不到 Android USB 裝置",
                "Android USB device not found");
        }
        else if (errorData.Contains(
                 "unauthorized",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "請在 Android 裝置允許 USB 偵錯",
                "Allow USB debugging on the Android device");
        }
        else if (errorData.Contains(
                 "pairing",
                 StringComparison.OrdinalIgnoreCase))
        {
            failureStatus = LocalizationManager.Text(
                "串流已停止",
                "Streaming stopped");
            failureDetail = LocalizationManager.Text(
                "Android 配對已失效",
                "Android pairing is no longer valid");
        }
        else
        {
            failureStatus = LocalizationManager.Text(
                "串流錯誤",
                "Streaming error");
            failureDetail = errorData;
        }
        state.FailureStatus = failureStatus;
        state.FailureDetail = failureDetail;

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (state.DisplayDeviceName.Equals(
                        TouchpadSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    ShowCardStatus(TouchpadCardButton, StatusErrorBrush);
                    TouchpadCardButton.ToolTip = failureDetail;
                }
                if (IsMediaPanelSession(state.DisplayDeviceName)
                    && _mediaPanelCardButtons.TryGetValue(
                        state.DisplayDeviceName,
                        out Button? mediaPanelButton))
                {
                    ShowCardStatus(mediaPanelButton, StatusErrorBrush);
                    mediaPanelButton.ToolTip = failureDetail;
                }
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    SetStreamStatus(
                        StreamStatusKind.Error,
                        failureStatus,
                        failureDetail);
                }
                if (_settingsMode == SettingsPanelMode.MediaPanel
                    && string.Equals(
                        SelectedMediaPanelSessionKey,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    SetStreamStatus(
                        StreamStatusKind.Error,
                        failureStatus,
                        failureDetail);
                }
            }));
    }

    private void StreamProcess_Exited(
        StreamProcessState state,
        EventArgs eventArgs)
    {
        _ = eventArgs;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() =>
            {
                if (!_streamProcesses.TryGetValue(
                        state.DisplayDeviceName,
                        out StreamProcessState? current)
                    || !ReferenceEquals(current, state))
                {
                    return;
                }
                _streamProcesses.Remove(state.DisplayDeviceName);
                int exitCode;
                try
                {
                    exitCode = state.Process.ExitCode;
                }
                catch (InvalidOperationException)
                {
                    exitCode = -1;
                }
                if (state.FailureStatus == null && exitCode == 0)
                {
                    DiagnosticLog.Info(
                        "SessionStopped",
                        "The streaming session stopped normally.",
                        CreateLogContext(state));
                }
                else
                {
                    DiagnosticLog.Warning(
                        "SessionExited",
                        $"The streaming session exited with code {exitCode}.",
                        CreateLogContext(state));
                }
                SetDeviceStreamingState(
                    state.DeviceAssignmentKey,
                    false);
                // A session still registered here was not switched off:
                // stopping on purpose removes it first. A reported failure
                // has a cause the user can see and act on, so only a link
                // that went away by itself is worth chasing.
                if (state.FailureStatus == null)
                {
                    ScheduleResume(state.DisplayDeviceName);
                }
                if (state.DisplayDeviceName.Equals(
                        TouchpadSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    UpdateTouchpadCard();
                }
                if (IsMediaPanelSession(state.DisplayDeviceName))
                {
                    UpdateMediaPanelCards();
                }
                if (state.DisplayDeviceName.Equals(
                        VirtualDeckSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    UpdateVirtualDeckCard();
                }
                if (string.Equals(
                        _settingsDisplayDeviceName,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamButton.Content = LocalizationManager.Text(
                        "開始串流",
                        "Start streaming");
                    SetStreamStatus(
                        state.FailureStatus == null
                            ? StreamStatusKind.Idle
                            : StreamStatusKind.Error,
                        state.FailureStatus
                            ?? LocalizationManager.Text(
                                "串流已停止",
                                "Streaming stopped"),
                        state.FailureDetail ?? string.Empty);
                }
                if (_settingsMode == SettingsPanelMode.MediaPanel
                    && string.Equals(
                        SelectedMediaPanelSessionKey,
                        state.DisplayDeviceName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamButton.Content = LocalizationManager.Text(
                        "啟動媒體面板",
                        "Start media panel");
                    SetStreamStatus(
                        state.FailureStatus == null
                            ? StreamStatusKind.Idle
                            : StreamStatusKind.Error,
                        state.FailureStatus
                            ?? LocalizationManager.Text(
                                "媒體面板已停止",
                                "Media panel stopped"),
                        state.FailureDetail ?? string.Empty);
                }
                if (_settingsMode == SettingsPanelMode.VirtualDeck
                    && state.DisplayDeviceName.Equals(
                        VirtualDeckSessionKey,
                        StringComparison.OrdinalIgnoreCase))
                {
                    StreamButton.Content =
                        (string)FindResource("VirtualDeck.Start");
                    SetStreamStatus(
                        state.FailureStatus == null
                            ? StreamStatusKind.Idle
                            : StreamStatusKind.Error,
                        state.FailureStatus
                            ?? LocalizationManager.Text(
                                "虛擬控制台已停止",
                                "Virtual Deck stopped"),
                        state.FailureDetail ?? string.Empty);
                }
                state.Process.Dispose();
                RenderDisplayTopology();
                UpdateActionStates();
            }));
    }

    /// <summary>
    /// Null when the host reported a metrics event without the throughput
    /// fields, which an older host can still do.
    /// </summary>
    private static StreamMetrics? ToStreamMetrics(HostEvent sample)
    {
        if (sample.ActualFps == null
            || sample.TargetFps == null
            || sample.BitrateMbps == null)
        {
            return null;
        }
        return new StreamMetrics(
            sample.ActualFps.Value,
            sample.TargetFps.Value,
            sample.BitrateMbps.Value,
            sample.LatencyMs,
            sample.PresentLatencyMs,
            sample.JitterP95Ms,
            sample.AssemblyP95Ms,
            sample.RecoveredFragments ?? 0,
            sample.DroppedFrames ?? 0,
            sample.LatencyMs != null
                || sample.JitterP95Ms != null
                || sample.AssemblyP95Ms != null);
    }

    private static string FormatOptionalMetric(
        double? value,
        string format)
    {
        return value?.ToString(
            format,
            CultureInfo.InvariantCulture)
            ?? "—";
    }

    private static string FormatStreamMetricsToolTip(
        string state,
        StreamMetrics metrics)
    {
        var details = new List<string>
        {
            LocalizationManager.Text("幀率", "FPS")
                + " "
                + metrics.ActualFps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture)
                + "/"
                + metrics.TargetFps.ToString(
                    CultureInfo.InvariantCulture)
                + " fps",
            LocalizationManager.Text("位元率", "Bitrate")
                + " "
                + metrics.BitrateMbps.ToString(
                    "F1",
                    CultureInfo.InvariantCulture)
                + " Mbps",
        };
        if (metrics.HasNetworkMetrics)
        {
            details.Add(
                LocalizationManager.Text("延遲", "Latency")
                    + " "
                    + FormatOptionalMetric(
                        metrics.NetworkLatencyMs,
                        "F1")
                    + " ms");
            details.Add(
                LocalizationManager.Text("上屏", "Present")
                    + " "
                    + FormatOptionalMetric(
                        metrics.PresentLatencyMs,
                        "F1")
                    + " ms");
            details.Add(
                LocalizationManager.Text("抖動 P95", "Jitter P95")
                    + " "
                    + FormatOptionalMetric(
                        metrics.JitterP95Ms,
                        "F2")
                    + " ms");
            details.Add(
                LocalizationManager.Text("組幀 P95", "Frame P95")
                    + " "
                    + FormatOptionalMetric(
                        metrics.AssemblyP95Ms,
                        "F2")
                    + " ms");
            details.Add(
                LocalizationManager.Text("修復", "Recovered")
                    + " "
                    + metrics.RecoveredFragments.ToString(
                        CultureInfo.InvariantCulture)
                    + " "
                    + LocalizationManager.Text("片段", "fragments"));
            details.Add(
                LocalizationManager.Text("遺失", "Dropped")
                    + " "
                    + metrics.DroppedFrames.ToString(
                        CultureInfo.InvariantCulture)
                    + " "
                    + LocalizationManager.Text("幀", "frames"));
        }
        return state + "\n" + string.Join(" · ", details);
    }

    private static void AddArguments(
        ProcessStartInfo startInfo,
        params string[] arguments)
    {
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    /// <summary>
    /// Builds the host start info shared by every session mode. The caller
    /// appends the verb and its own arguments.
    /// </summary>
    private static ProcessStartInfo CreateHostStartInfo(out string sessionId)
    {
        string host = ToolLocator.FindHost();
        sessionId = Guid.NewGuid().ToString("N");
        var startInfo = new ProcessStartInfo
        {
            FileName = host,
            WorkingDirectory = Path.GetDirectoryName(host)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment["SECONDO_SESSION_ID"] = sessionId;
        startInfo.Environment["SECONDO_LOG_LEVEL"] = "debug";
        return startInfo;
    }

    private static void AddTransportArguments(
        ProcessStartInfo startInfo,
        AdbDeviceInfo device,
        string serial,
        int adbPort)
    {
        if (device.IsUsb)
        {
            AddArguments(
                startInfo,
                "--transport",
                "usb",
                "--adb",
                ToolLocator.FindAdb(),
                "--adb-serial",
                serial,
                "--adb-port",
                adbPort.ToString(CultureInfo.InvariantCulture));
            return;
        }
        AddArguments(
            startInfo,
            "--transport",
            "network",
            "--network-address",
            device.NetworkAddress,
            "--network-port",
            device.NetworkPort.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Starts the host, adopts it into the job object so it cannot outlive
    /// the app, and registers the session. Everything mode-specific belongs
    /// to the caller, before and after.
    /// </summary>
    private StreamProcessState StartHostSession(
        ProcessStartInfo startInfo,
        string sessionKey,
        AdbDeviceInfo device,
        string serial,
        string deviceAssignmentKey,
        int adbPort,
        string sessionId,
        string logEvent,
        string logMessage)
    {
        var process = new Process
        {
            StartInfo = startInfo,
        };
        var state = new StreamProcessState(
            sessionKey,
            device.DisplayName,
            serial,
            deviceAssignmentKey,
            adbPort,
            device.Transport,
            sessionId,
            process);
        process.OutputDataReceived += (_, eventArgs) =>
            Process_OutputDataReceived(state, eventArgs);
        process.ErrorDataReceived += (_, eventArgs) =>
            Process_ErrorDataReceived(state, eventArgs);
        process.Exited += (_, eventArgs) =>
            StreamProcess_Exited(state, eventArgs);
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException(
                LocalizationManager.Text(
                    "無法啟動 Secondo Host。",
                    "Unable to start Secondo Host."));
        }
        try
        {
            _hostProcessJob.Assign(process);
        }
        catch
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
            throw;
        }

        _streamProcesses[sessionKey] = state;
        DiagnosticLog.Info(logEvent, logMessage, CreateLogContext(state));
        SetDeviceStreamingState(deviceAssignmentKey, true);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.EnableRaisingEvents = true;
        return state;
    }

    private static void StopBundledAdbServer()
    {
        try
        {
            string adbPath = ToolLocator.FindAdb();
            Process[] adbProcesses = Process.GetProcessesByName("adb");
            bool bundledServerIsRunning = false;
            try
            {
                foreach (Process process in adbProcesses)
                {
                    try
                    {
                        if (string.Equals(
                                process.MainModule?.FileName,
                                adbPath,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            bundledServerIsRunning = true;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (SystemException)
                    {
                    }
                }
            }
            finally
            {
                foreach (Process process in adbProcesses)
                {
                    process.Dispose();
                }
            }
            if (!bundledServerIsRunning)
            {
                return;
            }

            using var stopProcess = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = adbPath,
                    WorkingDirectory = Path.GetDirectoryName(adbPath)!,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            stopProcess.StartInfo.ArgumentList.Add("kill-server");
            if (!stopProcess.Start())
            {
                return;
            }
            if (!stopProcess.WaitForExit(3000))
            {
                stopProcess.Kill(entireProcessTree: true);
                stopProcess.WaitForExit();
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (SystemException)
        {
        }
    }
}
