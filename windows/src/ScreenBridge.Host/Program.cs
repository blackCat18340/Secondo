namespace ScreenBridge.Host;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            HostOptions options = HostOptions.Parse(args);
            if (options.Command == HostCommand.Help)
            {
                PrintHelp();
                return 0;
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };

            await ScreenBridgeSession
                .RunAsync(options, cancellation.Token)
                .ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(
                $"ScreenBridge Host: {DescribeError(error)}");
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            @"ScreenBridge Host

  stream [options]
      Capture a ScreenBridge display with DDA/NVENC and send it to Android
      through USB or the native low-latency network transport.

Options:
  --width N              default: 2560
  --height N             default: 1600
  --fps N                default: 120
  --bitrate N            Mbps, range: 1-150, default: 120
  --monitor-path PATH    stable Windows monitor interface path
  --capture PATH         native ScreenBridge capture executable
  --adb PATH             adb executable
  --adb-serial SERIAL    required Android device serial
  --adb-port N           default: 27183
  --transport MODE       usb or network, default: usb
  --network-address IP   Android IPv4 address for network mode
  --network-port N       control port, default: 28183
  --no-network-fec       disable adaptive Reed-Solomon UDP recovery
  --touch                enable Android-to-Windows touch input
  --host-id ID           paired Windows identity
  --pairing-token TOKEN  token issued by the Android pairing flow

  Press Ctrl+C to stop.");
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
