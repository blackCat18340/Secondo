using System.Diagnostics;
using System.IO.Pipes;
using ScreenBridge.Windows.Display;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Video;

internal sealed class NativeCaptureSource : IAsyncDisposable
{
    private static readonly DiagnosticLogContext CaptureLogContext = new()
    {
        Component = "Capture",
    };
    private const int CapturePipeBufferSize = 64 * 1024;

    /// <summary>
    /// How many times a dead capture is relaunched before the session gives
    /// up. A driver reset costs one; a loop of them means something is
    /// actually broken and hiding it would be worse than stopping.
    /// </summary>
    private const int MaximumRestarts = 5;

    /// <summary>
    /// Streaming for this long without trouble clears the restart budget,
    /// so a machine that hiccups once an hour never exhausts it.
    /// </summary>
    private static readonly TimeSpan HealthyRun = TimeSpan.FromMinutes(2);

    private readonly HostOptions _options;
    private readonly string _monitorDevicePath;
    private readonly object _errorGate = new();
    private readonly object _controlGate = new();
    private readonly Queue<string> _errorTail = new();

    private Process _process = null!;
    private NamedPipeServerStream _pipe = null!;
    private EventWaitHandle _keyFrameEvent = null!;
    private int _bitrateMbps;
    private int _restarts;

    internal NativeCaptureSource(HostOptions options)
    {
        var layout = new DisplayLayoutService();
        DisplayInfo? display =
            layout.FindDisplayByMonitorDevicePath(
                options.MonitorDevicePath);
        if (display == null || !display.IsScreenBridge)
        {
            throw new InvalidOperationException(
                "The selected ScreenBridge monitor is not active.");
        }

        _options = options;
        _monitorDevicePath = display.MonitorDevicePath;
        _bitrateMbps = options.BitrateMbps;
        Launch();
    }

    /// <summary>
    /// Starts a capture process with its own pipe and key-frame event. Each
    /// attempt gets fresh names, because the old ones may still be held by
    /// the process that just died.
    /// </summary>
    private void Launch()
    {
        HostOptions options = _options;
        var startInfo = new ProcessStartInfo
        {
            FileName = options.CapturePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        string pipeName =
            $"ScreenBridge.Capture.{Environment.ProcessId}.{Guid.NewGuid():N}";
        string keyFrameEventName =
            $@"Local\ScreenBridge.KeyFrame.{Environment.ProcessId}.{Guid.NewGuid():N}";
        _pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            CapturePipeBufferSize,
            0);
        _keyFrameEvent = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            keyFrameEventName);
        Add(
            startInfo,
            "--monitor-path",
            _monitorDevicePath,
            "--width",
            options.Width.ToString(),
            "--height",
            options.Height.ToString(),
            "--fps",
            options.Fps.ToString(),
            "--bitrate",
            _bitrateMbps.ToString(),
            "--codec",
            options.Codec == VideoCodec.Hevc
                ? "hevc"
                : "h264",
            "--pipe",
            $@"\\.\pipe\{pipeName}",
            "--keyframe-event",
            keyFrameEventName);

        _process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true,
        };
        _process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (string.IsNullOrWhiteSpace(eventArgs.Data))
            {
                return;
            }
            // The capture process reports its own timings this way: they
            // belong in the log next to the receiver's counters, not in the
            // tail kept for explaining a crash.
            if (eventArgs.Data.StartsWith("stats ", StringComparison.Ordinal))
            {
                DiagnosticLog.Debug(
                    "CaptureStats",
                    eventArgs.Data["stats ".Length..],
                    CaptureLogContext);
                return;
            }
            lock (_errorGate)
            {
                _errorTail.Enqueue(eventArgs.Data);
                while (_errorTail.Count > 16)
                {
                    _errorTail.Dequeue();
                }
            }
        };

        try
        {
            DiagnosticLog.Info(
                "CaptureStarting",
                $"Starting native capture for {options.Width}x"
                    + $"{options.Height} @ {options.Fps} FPS using "
                    + $"{options.Codec} at {options.BitrateMbps} Mbps.",
                CaptureLogContext);
            if (!_process.Start())
            {
                throw new InvalidOperationException(
                    "The native capture process did not start.");
            }
            _process.BeginErrorReadLine();
            _process.StandardInput.AutoFlush = true;
            DiagnosticLog.Info(
                "CaptureStarted",
                $"Native capture started with process ID {_process.Id}.",
                CaptureLogContext);
        }
        catch (Exception error)
        {
            _keyFrameEvent.Dispose();
            _pipe.Dispose();
            _process.Dispose();
            DiagnosticLog.Error(
                "CaptureStartFailed",
                "The native capture process could not be started.",
                error,
                CaptureLogContext);
            throw new InvalidOperationException(
                $"Unable to start native capture at '{options.CapturePath}'.",
                error);
        }
    }

    internal void RequestKeyFrame()
    {
        _keyFrameEvent.Set();
    }

    internal void SetBitrateMbps(int bitrateMbps)
    {
        if (bitrateMbps < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(bitrateMbps));
        }
        lock (_controlGate)
        {
            if (_bitrateMbps == bitrateMbps || _process.HasExited)
            {
                return;
            }
            try
            {
                _process.StandardInput.WriteLine(
                    $"bitrate {bitrateMbps}");
                _process.StandardInput.Flush();
                _bitrateMbps = bitrateMbps;
                DiagnosticLog.Debug(
                    "CaptureBitrateChanged",
                    $"Native encoder bitrate changed to {bitrateMbps} Mbps.",
                    CaptureLogContext);
            }
            catch (IOException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    internal async IAsyncEnumerable<EncodedAccessUnit> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken)
    {
        while (true)
        {
            DateTime started = DateTime.UtcNow;
            bool ended = false;
            await foreach (EncodedAccessUnit accessUnit in ReadAttemptAsync(
                    result => ended = result,
                    cancellationToken)
                .ConfigureAwait(false))
            {
                yield return accessUnit;
            }
            if (ended)
            {
                yield break;
            }

            // A capture that ran for a while before dying is a hiccup, not
            // a broken configuration, so it does not count against the
            // budget.
            if (DateTime.UtcNow - started >= HealthyRun)
            {
                _restarts = 0;
            }
            if (++_restarts > MaximumRestarts)
            {
                throw CreateProcessFailure();
            }
            // Backing off rather than retrying at a fixed interval: a display
            // that has just been created or had its mode changed reports
            // E_ACCESSDENIED to Desktop Duplication until it settles, and a
            // flat 200 ms burned the whole budget inside a fifth of a second.
            // Doubling spreads the same five attempts over about six seconds.
            TimeSpan backoff = TimeSpan.FromMilliseconds(
                200 * Math.Pow(2, _restarts - 1));
            DiagnosticLog.Warning(
                "CaptureRestarting",
                $"Native capture exited with code {_process.ExitCode}; "
                    + $"restarting in {backoff.TotalMilliseconds:F0} ms "
                    + $"(attempt {_restarts} of {MaximumRestarts}).",
                CaptureLogContext);
            await DisposeAttemptAsync().ConfigureAwait(false);
            await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            Launch();
        }
    }

    /// <summary>
    /// One capture process, from connection to exit. Sets
    /// <paramref name="reportEnded"/> when the process finished on purpose,
    /// which is the only case the caller must not restart.
    /// </summary>
    private async IAsyncEnumerable<EncodedAccessUnit> ReadAttemptAsync(
        Action<bool> reportEnded,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken)
    {
        Task connection = _pipe.WaitForConnectionAsync(cancellationToken);
        Task processExit = _process.WaitForExitAsync(cancellationToken);
        Task completed = await Task
            .WhenAny(connection, processExit)
            .ConfigureAwait(false);
        if (completed != processExit)
        {
            await connection.ConfigureAwait(false);
            var reader = new NativeAccessUnitReader(_pipe);
            await foreach (EncodedAccessUnit accessUnit in reader
                .ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return accessUnit;
            }
        }

        if (!_process.HasExited)
        {
            await _process.WaitForExitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        reportEnded(_process.ExitCode == 0);
    }

    private static void Add(
        ProcessStartInfo info,
        params string[] arguments)
    {
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
    }

    private InvalidOperationException CreateProcessFailure()
    {
        string details;
        lock (_errorGate)
        {
            details = string.Join(Environment.NewLine, _errorTail);
        }
        var error = new InvalidOperationException(
            $"Native capture exited with code {_process.ExitCode}."
            + (details.Length == 0
                ? string.Empty
                : $"{Environment.NewLine}{details}"));
        DiagnosticLog.Error(
            "CaptureExited",
            $"Native capture exited with code {_process.ExitCode}.",
            error,
            CaptureLogContext);
        return error;
    }

    private async ValueTask DisposeAttemptAsync()
    {
        lock (_controlGate)
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch (InvalidOperationException)
            {
            }
            catch (IOException)
            {
            }
        }
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync().ConfigureAwait(false);
        }
        await _pipe.DisposeAsync().ConfigureAwait(false);
        _keyFrameEvent.Dispose();
        _process.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeAttemptAsync().ConfigureAwait(false);
        DiagnosticLog.Info(
            "CaptureStopped",
            "Native capture stopped.",
            CaptureLogContext);
    }
}
