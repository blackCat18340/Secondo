using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using ScreenBridge.Monitoring;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.MonitorAgent;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        DiagnosticLog.Initialize("MonitorAgent");
        try
        {
            if (args.Length != 3 || args[0] != "--collect"
                || !args[1].StartsWith(HardwareMetricsProtocol.PipePrefix, StringComparison.Ordinal)
                || !Guid.TryParseExact(args[1][HardwareMetricsProtocol.PipePrefix.Length..], "N", out _)
                || !int.TryParse(args[2], out int parentId) || parentId <= 0)
            {
                return 2;
            }
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                throw new UnauthorizedAccessException("The monitoring agent requires administrator permission.");
            }
            using var lifetime = new CancellationTokenSource();
            using var parent = Process.GetProcessById(parentId);
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) => lifetime.Cancel();
            if (parent.HasExited) return 0;
            using var pipe = new NamedPipeClientStream(".", args[1], PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(30000, lifetime.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint serverId) || serverId != parentId)
            {
                throw new IOException("The monitoring client identity could not be verified.");
            }
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(10));
            string[] metrics = HardwareMetricKeys.Validate(await HardwareMetricsProtocol.ReadAsync<string[]>(
                pipe, handshake.Token).ConfigureAwait(false));
            using var collector = new HardwareMetricsCollector(metrics);
            DiagnosticLog.Info("MonitoringAgentStarted", $"Monitoring {metrics.Length} sensor metrics for process {parentId}.");
            byte[] request = new byte[1];
            while (!lifetime.IsCancellationRequested)
            {
                await pipe.ReadExactlyAsync(request, lifetime.Token).ConfigureAwait(false);
                if (request[0] == HardwareMetricsProtocol.SampleRequest)
                {
                    await HardwareMetricsProtocol.WriteAsync(
                        pipe,
                        collector.Sample(),
                        lifetime.Token).ConfigureAwait(false);
                    continue;
                }
                if (request[0] == HardwareMetricsProtocol.CatalogRequest)
                {
                    await HardwareMetricsProtocol.WriteAsync(
                        pipe,
                        collector.Catalog(),
                        lifetime.Token).ConfigureAwait(false);
                    continue;
                }
                throw new InvalidDataException("The monitoring command is invalid.");
            }
            return 0;
        }
        catch (OperationCanceledException) { return 0; }
        catch (EndOfStreamException) { return 0; }
        catch (IOException error)
        {
            DiagnosticLog.Debug("MonitoringAgentDisconnected", error.Message);
            return 1;
        }
        catch (Exception error)
        {
            DiagnosticLog.Error("MonitoringAgentFailed", "Hardware monitoring failed.", error);
            return 1;
        }
        finally { await DiagnosticLog.ShutdownAsync().ConfigureAwait(false); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);
}
