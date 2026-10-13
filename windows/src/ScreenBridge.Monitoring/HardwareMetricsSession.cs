using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Monitoring;

public sealed class HardwareMetricsSession : IAsyncDisposable
{
    private readonly HardwareMetricsCollector? _collector;
    private readonly NamedPipeServerStream? _pipe;
    private readonly Process? _agent;
    private readonly HashSet<string>? _requested;
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private bool _disposed;

    private HardwareMetricsSession(HardwareMetricsCollector collector) => _collector = collector;
    private HardwareMetricsSession(NamedPipeServerStream pipe, Process agent, string[] requested)
    {
        _pipe = pipe;
        _agent = agent;
        _requested = requested.ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<HardwareMetricsSession> OpenAsync(
        IEnumerable<string> metrics, CancellationToken cancellationToken)
    {
        string[] requested = HardwareMetricKeys.Validate(metrics);
        cancellationToken.ThrowIfCancellationRequested();
        bool needsElevation = requested.Any(HardwareMetricKeys.IsDynamic)
            || requested.Any(metric => metric is
            "cpu.temperature" or "cpu.power" or "cpu.clock"
            || metric.StartsWith("storage.", StringComparison.Ordinal));
        if (!needsElevation)
        {
            return new HardwareMetricsSession(new HardwareMetricsCollector(requested));
        }
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Elevated hardware monitoring requires Windows.");
        }
        string pipeName = HardwareMetricsProtocol.PipePrefix + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Process? agent = null;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = ResolveAgentPath(),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"--collect {pipeName} {Environment.ProcessId}",
            };
            agent = Process.Start(start) ?? throw new IOException("The monitoring agent did not start.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint clientId)
                || clientId != agent.Id)
            {
                throw new IOException("The monitoring agent identity could not be verified.");
            }
            await HardwareMetricsProtocol.WriteAsync(pipe, requested, timeout.Token).ConfigureAwait(false);
            DiagnosticLog.Info("MonitoringAgentConnected", "The elevated monitoring agent is connected.");
            return new HardwareMetricsSession(pipe, agent, requested);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            pipe.Dispose();
            agent?.Dispose();
            throw new IOException("Hardware monitoring permission was declined.", error);
        }
        catch
        {
            pipe.Dispose();
            agent?.Dispose();
            throw;
        }
    }

    public static async Task<IReadOnlyList<HardwareSensorDescriptor>> DiscoverAsync(
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return HardwareMetricsCollector.Discover();
        }
        await using HardwareMetricsSession session = await OpenAsync(
            [HardwareMetricKeys.ForSensor("catalog")],
            cancellationToken).ConfigureAwait(false);
        return await session.ReadCatalogAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, double>> ReadAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _readLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_collector != null)
            {
                return _collector.Sample();
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await _pipe!.WriteAsync(new byte[] { HardwareMetricsProtocol.SampleRequest }, timeout.Token)
                .ConfigureAwait(false);
            var values = await HardwareMetricsProtocol.ReadAsync<Dictionary<string, double>>(
                _pipe, timeout.Token).ConfigureAwait(false);
            if (values.Keys.Any(key => !_requested!.Contains(key))
                || values.Values.Any(value => !double.IsFinite(value)))
            {
                throw new InvalidDataException("The monitoring agent returned invalid sensor data.");
            }
            return values;
        }
        finally
        {
            _readLock.Release();
        }
    }

    private async Task<IReadOnlyList<HardwareSensorDescriptor>> ReadCatalogAsync(
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pipe == null)
        {
            return _collector!.Catalog();
        }
        await _readLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            await _pipe.WriteAsync(
                new byte[] { HardwareMetricsProtocol.CatalogRequest },
                timeout.Token).ConfigureAwait(false);
            IReadOnlyList<HardwareSensorDescriptor> sensors =
                await HardwareMetricsProtocol.ReadAsync<List<HardwareSensorDescriptor>>(
                    _pipe,
                    timeout.Token).ConfigureAwait(false);
            if (sensors.Count > 4096 || sensors.Any(sensor =>
                    !HardwareMetricKeys.IsSupported(sensor.Key)
                    || sensor.Name.Length > 256
                    || sensor.Hardware.Length > 256
                    || sensor.Group.Length > 64
                    || sensor.Type.Length > 64
                    || sensor.Unit.Length > 32
                    || !double.IsFinite(sensor.Minimum)
                    || !double.IsFinite(sensor.Maximum)))
            {
                throw new InvalidDataException(
                    "The monitoring agent returned an invalid sensor catalog.");
            }
            return sensors;
        }
        finally
        {
            _readLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _collector?.Dispose();
        _pipe?.Dispose();
        if (_agent != null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await _agent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                DiagnosticLog.Warning("MonitoringAgentExitDelayed", "The monitoring agent did not exit within five seconds.");
            }
            finally { _agent.Dispose(); }
        }
    }

    private static string ResolveAgentPath()
    {
        string[] paths = [
            Path.Combine(AppContext.BaseDirectory, "monitor-agent", "ScreenBridge.MonitorAgent.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "monitor-agent", "ScreenBridge.MonitorAgent.exe")),
        ];
        return paths.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("The ScreenBridge monitoring agent is missing from the installation.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);
}
