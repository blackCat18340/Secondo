using System.Diagnostics;
using System.IO.Pipes;
using ScreenBridge.Windows.Display;

namespace ScreenBridge.Host.Video;

internal sealed class NativeCaptureSource : IAsyncDisposable
{
    private const int CapturePipeBufferSize = 64 * 1024;

    private readonly Process _process;
    private readonly NamedPipeServerStream _pipe;
    private readonly EventWaitHandle _keyFrameEvent;
    private readonly object _errorGate = new();
    private readonly object _controlGate = new();
    private readonly Queue<string> _errorTail = new();
    private int _bitrateMbps;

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
            display.MonitorDevicePath,
            "--width",
            options.Width.ToString(),
            "--height",
            options.Height.ToString(),
            "--fps",
            options.Fps.ToString(),
            "--bitrate",
            options.BitrateMbps.ToString(),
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
        _bitrateMbps = options.BitrateMbps;
        _process.ErrorDataReceived += (_, eventArgs) =>
        {
            if (string.IsNullOrWhiteSpace(eventArgs.Data))
            {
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
            if (!_process.Start())
            {
                throw new InvalidOperationException(
                    "The native capture process did not start.");
            }
            _process.BeginErrorReadLine();
            _process.StandardInput.AutoFlush = true;
        }
        catch (Exception error)
        {
            _keyFrameEvent.Dispose();
            _pipe.Dispose();
            _process.Dispose();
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
        Task connection = _pipe.WaitForConnectionAsync(cancellationToken);
        Task processExit = _process.WaitForExitAsync(cancellationToken);
        Task completed = await Task
            .WhenAny(connection, processExit)
            .ConfigureAwait(false);
        if (completed == processExit)
        {
            await processExit.ConfigureAwait(false);
            throw CreateProcessFailure();
        }
        await connection.ConfigureAwait(false);

        var reader = new NativeAccessUnitReader(_pipe);
        await foreach (EncodedAccessUnit accessUnit in reader
            .ReadAllAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return accessUnit;
        }

        if (!_process.HasExited)
        {
            await _process.WaitForExitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        if (_process.ExitCode == 0)
        {
            yield break;
        }

        throw CreateProcessFailure();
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
        return new InvalidOperationException(
            $"Native capture exited with code {_process.ExitCode}."
            + (details.Length == 0
                ? string.Empty
                : $"{Environment.NewLine}{details}"));
    }

    public async ValueTask DisposeAsync()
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
}
