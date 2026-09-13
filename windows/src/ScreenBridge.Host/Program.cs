using System.Text.Json;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "selfcheck")
        {
            return SelfCheck();
        }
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

    /// <summary>
    /// Checks the host/app event contract without a test project. The app
    /// reads these lines to decide when a session is live, so a silent
    /// regression here would look like a session that never starts.
    /// Run with: ScreenBridge.Host.exe selfcheck
    /// </summary>
    private static int SelfCheck()
    {
        var failures = new List<string>();
        void Check(string name, bool condition)
        {
            if (!condition)
            {
                failures.Add(name);
            }
        }

        var ready = new HostEvent { Event = HostEvent.ReadyEvent };
        HostEvent? parsedReady = HostEvent.TryParse(ready.ToLine());
        Check("ready round-trips", parsedReady == ready);

        var metrics = new HostEvent
        {
            Event = HostEvent.MetricsEvent,
            ActualFps = 59.5,
            TargetFps = 60,
            BitrateMbps = 11.25,
            JitterP95Ms = 1.5,
            DroppedFrames = 3,
        };
        string line = metrics.ToLine();
        Console.WriteLine(line);
        Check("metrics round-trip", HostEvent.TryParse(line) == metrics);
        Check("present field is written",
            line.Contains("\"jitterP95Ms\":1.5", StringComparison.Ordinal));
        Check("absent field is omitted",
            !line.Contains("latencyMs", StringComparison.OrdinalIgnoreCase));
        string summary = metrics.ToSummary();
        Console.WriteLine(summary);
        Check("summary is readable, not escaped json",
            summary == "59.5/60 fps · 11.2 Mbps · jitter P95 1.50 ms "
                + "· dropped 3");
        Check("summary omits absent fields",
            !summary.Contains("ready", StringComparison.Ordinal));
        Check("plain output is not an event",
            HostEvent.TryParse("59.5/60 fps, 11.2 Mbps") == null);
        Check("empty event rejected",
            HostEvent.TryParse(HostEvent.LinePrefix + "{}") == null);
        Check("malformed json rejected",
            HostEvent.TryParse(HostEvent.LinePrefix + "{oops") == null);

        CheckMediaLayout(Check);

        foreach (string failure in failures)
        {
            Console.Error.WriteLine("FAIL " + failure);
        }
        Console.WriteLine(failures.Count == 0
            ? "selfcheck: ok"
            : $"selfcheck: {failures.Count} failed");
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The layout file is the contract between the app and this process. A
    /// silent change to it looks like a panel showing the wrong thing in the
    /// wrong place, which no build error would catch.
    /// </summary>
    private static void CheckMediaLayout(Action<string, bool> check)
    {
        // The smallest valid PNG, so the check needs no fixture on disk.
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8"
            + "z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        string directory = Path.Combine(
            Path.GetTempPath(),
            "screenbridge-selfcheck");
        Directory.CreateDirectory(directory);
        string asset = Path.Combine(directory, "dot.png");
        string layoutPath = Path.Combine(directory, "layout.json");
        try
        {
            File.WriteAllBytes(asset, png);
            File.WriteAllText(layoutPath, $$"""
                {
                  "orientation": "reverse-landscape",
                  "layers": [
                    { "path": {{JsonSerializer.Serialize(asset)}},
                      "centerX": 0.25, "centerY": 0.75,
                      "width": 0.4, "cover": false },
                    { "path": {{JsonSerializer.Serialize(asset)}},
                      "centerX": 0.5, "centerY": 0.5,
                      "width": 9.0, "cover": true }
                  ]
                }
                """);

            MediaLayoutFile layout = MediaLayoutFile.Load(layoutPath);
            check("layout keeps its orientation",
                layout.Orientation == "reverse-landscape");
            check("layout keeps every layer", layout.Layers.Count == 2);
            check("layer geometry survives the round trip",
                layout.Layers[0].CenterX == 0.25
                    && layout.Layers[0].CenterY == 0.75
                    && layout.Layers[0].Width == 0.4
                    && !layout.Layers[0].Cover);
            check("an absurd width is clamped",
                layout.Layers[1].Width == 4.0 && layout.Layers[1].Cover);
            check("the asset is hashed and typed",
                layout.Layers[0].Mime == "image/png"
                    && layout.Layers[0].Length == png.Length
                    && layout.Layers[0].Sha256.Length == 64);
            check("both layers share one hash",
                layout.Layers[0].Sha256 == layout.Layers[1].Sha256);

            File.WriteAllText(layoutPath, """
                { "orientation": "sideways", "layers": [] }
                """);
            bool refused = false;
            try
            {
                MediaLayoutFile.Load(layoutPath);
            }
            catch (ArgumentException)
            {
                refused = true;
            }
            check("an empty layout is refused", refused);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
