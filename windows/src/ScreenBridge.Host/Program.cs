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
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            @"ScreenBridge Host

  stream [options]
      Capture a ScreenBridge display with DDA/NVENC and send it to Android
      through the ADB USB transport.

Options:
  --width N              default: 2560
  --height N             default: 1600
  --fps N                default: 120
  --bitrate N            Mbps, range: 1-150, default: 120
  --output N             DXGI output index
  --capture PATH         native ScreenBridge capture executable
  --adb PATH             adb executable
  --adb-serial SERIAL    required Android device serial
  --adb-port N           default: 27183
  --host-id ID           paired Windows identity
  --pairing-token TOKEN  token issued by the Android pairing flow

Press Ctrl+C to stop.");
    }
}
