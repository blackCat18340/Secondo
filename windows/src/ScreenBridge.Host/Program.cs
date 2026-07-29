namespace ScreenBridge.Host;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            HostOptions options = HostOptions.Parse(args);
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
