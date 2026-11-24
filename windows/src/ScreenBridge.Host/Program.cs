using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host;

using ScreenBridge.Host.Input;
using System.Text.Json;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        DiagnosticLog.Initialize(
            "Host",
            string.Equals(
                Environment.GetEnvironmentVariable(
                    "SCREENBRIDGE_LOG_LEVEL"),
                "debug",
                StringComparison.OrdinalIgnoreCase)
                ? DiagnosticLogLevel.Debug
                : DiagnosticLogLevel.Info,
            Environment.GetEnvironmentVariable(
                "SCREENBRIDGE_SESSION_ID"));
        DiagnosticLog.Info(
            "HostStarting",
            "ScreenBridge Host is starting.");
        try
        {
            if (args.Length == 1 && args[0] == "--spotify-usage")
            {
                // Read the persisted journal only: this command sends no HTTP or IPC.
                Console.WriteLine(JsonSerializer.Serialize(SpotifyUsage.Read(), new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            if (args.Length == 1 && args[0] == "--spotify-capabilities")
            {
                // Read-only local inspection, no Web API traffic or broker election.
                Console.WriteLine(JsonSerializer.Serialize(await SpotifyClient.CapabilitiesAsync(CancellationToken.None),
                    new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            SpotifyBroker.Enable();
            if (args.Length == 1 && args[0] == "--spotify-diagnostics")
            {
                var report = await SpotifyClient.DiagnoseAsync(CancellationToken.None).ConfigureAwait(false);
                Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            HostOptions options = HostOptions.Parse(args);
            var context = new DiagnosticLogContext
            {
                Transport = options.Transport == HostTransport.Usb
                    ? "USB"
                    : "Wi-Fi",
            };
            DiagnosticLog.Info(
                "SessionConfigured",
                options.Mode switch
                {
                    HostMode.Display =>
                        $"Display session configured for {options.Width}x"
                            + $"{options.Height} @ {options.Fps} FPS, "
                            + $"{options.Codec}, {options.BitrateMbps} Mbps.",
                    HostMode.MediaPanel =>
                        $"Media panel '{options.MediaName}' configured.",
                    HostMode.VirtualDeck =>
                        $"Virtual Deck '{options.VirtualDeckName}' configured.",
                    _ => "Touchpad session configured.",
                },
                context);
            using var shutdown = new CancellationTokenSource();
            _ = MonitorControlInputAsync(shutdown);
            try
            {
                await ScreenBridgeSession
                    .RunAsync(options, shutdown.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                shutdown.Cancel();
            }
            DiagnosticLog.Info(
                "HostCompleted",
                "ScreenBridge Host completed normally.",
                context);
            return 0;
        }
        catch (OperationCanceledException)
        {
            DiagnosticLog.Info(
                "HostCancelled",
                "ScreenBridge Host was cancelled.");
            return 0;
        }
        catch (Exception error)
        {
            DiagnosticLog.Error(
                "HostFailed",
                "ScreenBridge Host stopped because of an error.",
                error);
            Console.Error.WriteLine(
                $"ScreenBridge Host: {DescribeError(error)}");
            return 1;
        }
        finally
        {
            SpotifyBroker.Stop();
            await DiagnosticLog.ShutdownAsync().ConfigureAwait(false);
        }
    }

    private static async Task MonitorControlInputAsync(
        CancellationTokenSource shutdown)
    {
        try
        {
            Stream input = Console.OpenStandardInput();
            var buffer = new byte[1];
            _ = await input
                .ReadAsync(buffer.AsMemory())
                .ConfigureAwait(false);
            shutdown.Cancel();
        }
        catch (IOException)
        {
            shutdown.Cancel();
        }
        catch (ObjectDisposedException)
        {
            shutdown.Cancel();
        }
    }

    private static string DescribeError(Exception error)
    {
        var messages = new List<string>();
        for (Exception? current = error;
             current != null;
             current = current.InnerException)
        {
            string message = string.Join(
                " ",
                current.Message.Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries));
            if (message.Length > 0
                && !messages.Contains(
                    message,
                    StringComparer.OrdinalIgnoreCase))
            {
                messages.Add(message);
            }
        }
        return messages.Count == 0
            ? error.GetType().Name
            : string.Join(" → ", messages);
    }
}
