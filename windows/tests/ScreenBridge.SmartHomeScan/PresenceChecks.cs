using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ScreenBridge.Host.SmartHome;

internal static class PresenceChecks
{
    internal static async Task RunAsync()
    {
        var bulb = SmartHomeFixtures.SwitchBot("Color Bulb") with
        {
            Address = "127.0.0.1", IsOn = true, Offline = false,
        };
        int updates = 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        using (var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
        {
            try
            {
                await YeelightNotifications.WatchAsync(bulb.Id, () => bulb,
                    updated => { bulb = updated; updates++; }, stop.Token, port);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Check(updates == 0 && !bulb.Offline,
            "refused optional notification connection preserves miIO availability");

        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task watch = YeelightNotifications.WatchAsync(bulb.Id, () => bulb,
            updated => { bulb = updated; Interlocked.Increment(ref updates); announced.TrySetResult(); },
            lifetime.Token, port);
        try
        {
            using (TcpClient client = await listener.AcceptTcpClientAsync(lifetime.Token))
            {
                await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(
                    "{\"method\":\"props\",\"params\":{\"power\":\"on\",\"bright\":\"42\"}}\r\n"), lifetime.Token);
                await announced.Task.WaitAsync(lifetime.Token);
            }
            await Task.Delay(100, lifetime.Token);
            Check(updates == 1 && !bulb.Offline && bulb.IsOn == true && bulb.Brightness == 42,
                "valid notification updates state and EOF does not disable controls");
        }
        finally
        {
            lifetime.Cancel();
            try { await watch; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
        Check(!bulb.Offline, "closing an observer does not mark the bulb offline");
        Console.WriteLine("PASS notification refusal, state update, disconnect and observer cancellation");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
