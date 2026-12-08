using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Secondo.Windows.Diagnostics;

namespace Secondo.Monitoring;

public sealed class HardwareMetricsSession : IAsyncDisposable
{
    private readonly HardwareMetricsCollector? _collector;
    private readonly NamedPipeServerStream? _pipe;
    private readonly Process? _agent;
    private readonly HashSet<string>? _requested;
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private bool _disposed;
    private bool _shared;
    private int _faulted;

    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private static HardwareMetricsSession? _sharedAgent;
    private static HashSet<string>? _sharedMetrics;

    internal bool Alive => !_disposed && Volatile.Read(ref _faulted) == 0
        && (_agent is null || !_agent.HasExited)
        && (_pipe is null || _pipe.IsConnected);

    private HardwareMetricsSession(HardwareMetricsCollector collector) => _collector = collector;
    private HardwareMetricsSession(NamedPipeServerStream pipe, Process agent, string[] requested)
    {
        _pipe = pipe;
        _agent = agent;
        _requested = requested.ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<HardwareMetricsSession> OpenAsync(
        IEnumerable<string> metrics,
        CancellationToken cancellationToken,
        bool mayElevate = true)
    {
        string[] requested = HardwareMetricKeys.Validate(metrics);
        cancellationToken.ThrowIfCancellationRequested();
        bool needsElevation = requested.Any(HardwareMetricKeys.IsDynamic)
            || requested.Any(metric => metric is
            "cpu.temperature" or "cpu.power" or "cpu.clock"
            || metric.StartsWith("storage.", StringComparison.Ordinal));
        if (needsElevation && !mayElevate
            && _sharedAgent is { Alive: true } already
            && _sharedMetrics != null
            && requested.All(metric => _sharedMetrics.Contains(metric)))
        {
            return already;
        }
        if (!needsElevation || !mayElevate)
        {
            return new HardwareMetricsSession(new HardwareMetricsCollector(requested));
        }
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Elevated hardware monitoring requires Windows.");
        }
        string[] everything = requested
            .Concat(HardwareMetricKeys.All)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        await SharedGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sharedAgent is { Alive: true } running
                && _sharedMetrics != null
                && requested.All(metric => _sharedMetrics.Contains(metric)))
            {
                return running;
            }
            if (_sharedAgent is { Alive: false } dead)
            {
                _sharedAgent = null;
                _sharedMetrics = null;
                dead._shared = false;
                try { await dead.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) when (error is not OperationCanceledException) { }
            }
            HardwareMetricsSession started = await StartAgentAsync(everything, cancellationToken)
                .ConfigureAwait(false);
            if (_sharedAgent is { } previous)
            {
                previous._shared = false;
                await previous.DisposeAsync().ConfigureAwait(false);
            }
            started._shared = true;
            _sharedAgent = started;
            _sharedMetrics = [.. everything];
            return started;
        }
        finally
        {
            SharedGate.Release();
        }
    }

    private static async Task<HardwareMetricsSession> StartAgentAsync(
        string[] requested,
        CancellationToken cancellationToken)
    {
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
            if (!Alive) throw new IOException("The monitoring agent is disconnected. Reopen monitoring to reconnect.");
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
        catch
        {
            if (_pipe != null) InvalidateAgent();
            throw;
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
            if (!Alive) throw new IOException("The monitoring agent is disconnected. Reopen monitoring to reconnect.");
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
        catch
        {
            InvalidateAgent();
            throw;
        }
        finally
        {
            _readLock.Release();
        }
    }

    private void InvalidateAgent()
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0) return;
        _pipe?.Dispose();
        DiagnosticLog.Warning("MonitoringAgentDisconnected",
            "The monitoring connection was interrupted; the next open will reconnect.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_shared) return;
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
            Path.Combine(AppContext.BaseDirectory, "monitor-agent", "Secondo.MonitorAgent.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "monitor-agent", "Secondo.MonitorAgent.exe")),
        ];
        return paths.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException("The Secondo monitoring agent is missing from the installation.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);
}
