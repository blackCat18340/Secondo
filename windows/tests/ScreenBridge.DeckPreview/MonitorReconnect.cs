using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.App;
using ScreenBridge.Monitoring;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestMonitoringReconnect(string output)
    {
        Directory.CreateDirectory(output);
        var checks = new List<string>();
        void Check(bool passed, string message)
        {
            if (!passed) throw new InvalidOperationException(message);
            checks.Add("PASS " + message);
        }
        void Until(Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed < TimeSpan.FromSeconds(8)) { Pump(); Thread.Sleep(10); }
            if (!done()) throw new TimeoutException("Monitoring regression timed out.");
        }
        T Wait<T>(Task<T> task) { Until(() => task.IsCompleted); return task.GetAwaiter().GetResult(); }
        void WaitTask(Task task) { Until(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags shared = BindingFlags.Static | BindingFlags.NonPublic;
        var cachedAgent = typeof(HardwareMetricsSession).GetField("_sharedAgent", shared)!;
        var cachedMetrics = typeof(HardwareMetricsSession).GetField("_sharedMetrics", shared)!;
        var alive = typeof(HardwareMetricsSession).GetProperty("Alive", instance)!;
        bool Alive(HardwareMetricsSession session) => (bool)alive.GetValue(session)!;
        void Cache(MonitorPipe fixture)
        {
            cachedAgent.SetValue(null, fixture.Session);
            cachedMetrics.SetValue(null, new HashSet<string>(["cpu.temperature"], StringComparer.Ordinal));
        }
        object? priorAgent = cachedAgent.GetValue(null), priorMetrics = cachedMetrics.GetValue(null);
        VirtualDeckOverlayWindow? deck = null;
        try
        {
            using (var interrupted = Wait(MonitorPipe.CreateAsync()))
            {
                var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var stop = new CancellationTokenSource();
                Task peer = Task.Run(async () =>
                {
                    byte[] request = new byte[1];
                    await interrupted.Client.ReadExactlyAsync(request);
                    await interrupted.Client.WriteAsync(new byte[] { 32, 0 }); // incomplete reply header
                    seen.SetResult();
                });
                Task<IReadOnlyDictionary<string, double>> read = interrupted.Session.ReadAsync(stop.Token);
                WaitTask(seen.Task);
                stop.Cancel();
                bool cancelled = false;
                try { Wait(read); } catch (OperationCanceledException) { cancelled = true; }
                WaitTask(peer);
                Check(cancelled && !Alive(interrupted.Session), "cancelling an incomplete reply invalidates the cached connection");
                bool rejected = false;
                try { Wait(interrupted.Session.ReadAsync(CancellationToken.None)); }
                catch (IOException) { rejected = true; }
                Check(rejected, "a broken connection cannot return a late reply to another reader");
            }

            using (var queued = Wait(MonitorPipe.CreateAsync()))
            {
                var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task peer = Task.Run(async () =>
                {
                    byte[] request = new byte[1];
                    await queued.Client.ReadExactlyAsync(request);
                    seen.SetResult();
                    await release.Task;
                    await HardwareMetricsProtocol.WriteAsync(queued.Client,
                        new Dictionary<string, double> { ["cpu.temperature"] = 42 }, CancellationToken.None);
                });
                Task<IReadOnlyDictionary<string, double>> first = queued.Session.ReadAsync(CancellationToken.None);
                WaitTask(seen.Task);
                using var stop = new CancellationTokenSource();
                var second = queued.Session.ReadAsync(stop.Token);
                stop.Cancel();
                bool cancelled = false;
                try { Wait(second); } catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled && Alive(queued.Session), "cancelling a queued reader preserves the active exchange");
                release.SetResult();
                Check(Wait(first)["cpu.temperature"] == 42, "the original reader still receives its sample");
                WaitTask(peer);
            }

            using var original = Wait(MonitorPipe.CreateAsync());
            Cache(original);
            original.Serve(41);
            var session = Wait(HardwareMetricsSession.OpenAsync(["cpu.temperature"], CancellationToken.None));
            WaitTask(session.DisposeAsync().AsTask());
            Check(ReferenceEquals(session, Wait(HardwareMetricsSession.OpenAsync(["cpu.temperature"], CancellationToken.None)))
                && Wait(session.ReadAsync(CancellationToken.None))["cpu.temperature"] == 41,
                "closing and reopening a consumer reuses a healthy agent");

            var key = new VirtualDeckButton { Title = "CPU", Action = "monitor", Value = "cpu.temperature",
                Actions = [new VirtualDeckAction { Type = "monitor", Value = "cpu.temperature" }] };
            deck = new VirtualDeckOverlayWindow(new VirtualDeckLayout
            {
                Columns = 2, Rows = 1, Pages = [new VirtualDeckPage { Buttons = [key] }],
            }) { ShowInTaskbar = false, Left = -4000, Top = -4000 };
            deck.EnablePlacementTracking(new DesktopDeckPlacementHistory(Path.Combine(output, "placement.json")), () => []);
            var states = (Dictionary<string, VirtualDeckState>)typeof(VirtualDeckOverlayWindow)
                .GetField("_states", instance)!.GetValue(deck)!;
            Task Observer() => (Task)typeof(VirtualDeckOverlayWindow).GetField("_monitorTask", instance)!.GetValue(deck)!;
            bool Value(double number) => states.TryGetValue(key.Id, out var state) && state.Monitor?.Value == number;
            deck.ShowDesktopDeck();
            Until(() => Value(41));
            Task running = Observer();
            deck.HideDesktopDeck();
            deck.ShowDesktopDeck();
            Check(ReferenceEquals(running, Observer()), "showing a healthy deck does not duplicate monitoring");

            original.Client.Dispose();
            Until(() => running.IsCompleted);
            Check(!Alive(session), "agent disconnect ends the observer and invalidates its shared session");
            using var replacement = Wait(MonitorPipe.CreateAsync());
            replacement.Serve(57);
            Cache(replacement); // substitute the newly authorized transport without showing UAC in a test
            deck.HideDesktopDeck();
            deck.ShowDesktopDeck();
            Until(() => Value(57));
            Check(!ReferenceEquals(running, Observer()), "reopening the same deck restarts the stopped observer with new samples");
            SaveAuditBitmap(Path.Combine(output, "reopened.png"), CaptureAuditElement(deck,
                (int)Math.Ceiling(deck.ActualWidth), (int)Math.Ceiling(deck.ActualHeight)));
            deck.Shutdown();
            deck = null;
            File.WriteAllLines(Path.Combine(output, "checks.txt"), checks);
        }
        finally
        {
            deck?.Shutdown();
            cachedAgent.SetValue(null, priorAgent);
            cachedMetrics.SetValue(null, priorMetrics);
        }
    }

    private sealed class MonitorPipe : IDisposable
    {
        internal NamedPipeClientStream Client { get; }
        internal HardwareMetricsSession Session { get; }
        private readonly NamedPipeServerStream _server;
        private readonly CancellationTokenSource _stop = new();
        private Task? _peer;

        private MonitorPipe(NamedPipeServerStream server, NamedPipeClientStream client)
        {
            _server = server;
            Client = client;
            Session = (HardwareMetricsSession)typeof(HardwareMetricsSession).GetConstructor(
                BindingFlags.NonPublic | BindingFlags.Instance, null,
                [typeof(NamedPipeServerStream), typeof(Process), typeof(string[])], null)!
                .Invoke([server, null, new[] { "cpu.temperature" }]);
            typeof(HardwareMetricsSession).GetField("_shared", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Session, true);
        }

        internal static async Task<MonitorPipe> CreateAsync()
        {
            string name = "ScreenBridge.Monitoring.Test." + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(3000));
                return new MonitorPipe(server, client);
            }
            catch { server.Dispose(); client.Dispose(); throw; }
        }

        internal void Serve(double value) => _peer = Task.Run(async () =>
        {
            try
            {
                byte[] request = new byte[1];
                while (!_stop.IsCancellationRequested)
                {
                    await Client.ReadExactlyAsync(request, _stop.Token);
                    await HardwareMetricsProtocol.WriteAsync(Client,
                        new Dictionary<string, double> { ["cpu.temperature"] = value }, _stop.Token);
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        });

        public void Dispose()
        {
            _stop.Cancel();
            Client.Dispose();
            _server.Dispose();
            _peer?.GetAwaiter().GetResult();
            _stop.Dispose();
        }
    }
}
