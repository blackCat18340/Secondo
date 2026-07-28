namespace ScreenBridge.Host;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        try
        {
            HostOptions options = HostOptions.Parse(args);

            await ScreenBridgeSession
                .RunAsync(options, CancellationToken.None)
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
