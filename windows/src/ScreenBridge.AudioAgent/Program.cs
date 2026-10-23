using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ScreenBridge.Audio;

namespace ScreenBridge.AudioAgent;

internal static class Program
{
    private static readonly object LogGate = new();
    private static int Main(string[] args)
    {
        try
        {
            if (args.SequenceEqual(new[] { "--status" }))
            {
                Console.WriteLine(ReadStatusAsync().GetAwaiter().GetResult());
                return 0;
            }
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                throw new UnauthorizedAccessException("Audio service installation and maintenance require administrator permission.");
            if (args.SequenceEqual(new[] { "--detach" })) { new ApoAttachment().Detach(); return 0; }
            if (args.SequenceEqual(new[] { "--service" })) return WindowsService.Run(RunAsync);
            if (args.Length is 2 or 3 && args[0] == "--trial" && int.TryParse(args[1], out int seconds) && seconds is >= 1 and <= 120)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
                using EventWaitHandle? stopEvent = args.Length == 3 && args[2].StartsWith(@"Local\ScreenBridge.AudioTrial.Stop.", StringComparison.Ordinal)
                    ? EventWaitHandle.OpenExisting(args[2]) : null;
                RegisteredWaitHandle? registration = stopEvent is null ? null : ThreadPool.RegisterWaitForSingleObject(stopEvent,
                    (_, _) => { try { stop.Cancel(); } catch (ObjectDisposedException) { } }, null, Timeout.Infinite, true);
                try { RunAsync(stop.Token).GetAwaiter().GetResult(); }
                finally { registration?.Unregister(null); new ApoAttachment().Detach(); }
                return 0;
            }
            if (args.SequenceEqual(new[] { "--console" }))
            {
                using var stop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, eventArgs) => { eventArgs.Cancel = true; stop.Cancel(); };
                RunAsync(stop.Token).GetAwaiter().GetResult();
                return 0;
            }
            Console.Error.WriteLine("Use --service, --console, --detach or --status.");
            return 2;
        }
        catch (Exception error) { Log("Fatal", error.ToString()); Console.Error.WriteLine(error); return 1; }
    }

    internal static void Log(string name, string text)
    {
        lock (LogGate)
        {
            try
            {
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ScreenBridge", "Audio");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "service.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.UtcNow:o} {name}: {text}{Environment.NewLine}");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task RunAsync(CancellationToken cancellationToken)
    {
        using var single = new Mutex(true, @"Global\ScreenBridge.AudioAgent.v2", out bool created);
        if (!created) throw new InvalidOperationException("Another audio agent owns the timeline.");
        using var timeline = new InjectionTimeline();
        var attachment = new ApoAttachment();
        attachment.Maintain();
        timeline.SetTarget(attachment.Status(timeline) is { Attached: true } initial ? initial.EndpointId : "");
        Log("Started", attachment.Status(timeline).ToString());
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task maintenance = Task.Run(async () =>
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(5000, lifetime.Token).ConfigureAwait(false);
                attachment.Maintain();
                timeline.SetTarget(attachment.Status(timeline) is { Attached: true } current ? current.EndpointId : "");
            }
        }, lifetime.Token);
        var clients = new List<Task>();
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                clients.RemoveAll(task => task.IsCompleted);
                if (clients.Count >= 8) { await Task.WhenAny(clients).ConfigureAwait(false); continue; }
                NamedPipeServerStream pipe = CreatePipe();
                try
                {
                    Task connection = pipe.WaitForConnectionAsync(lifetime.Token);
                    Task completed = await Task.WhenAny(connection, maintenance, timeline.Completion).ConfigureAwait(false);
                    if (completed != connection)
                    {
                        lifetime.Cancel();
                        await completed.ConfigureAwait(false);
                        if (!cancellationToken.IsCancellationRequested)
                            throw new InvalidOperationException("The microphone audio timeline or repair loop stopped.");
                    }
                    await connection.ConfigureAwait(false);
                }
                catch { pipe.Dispose(); throw; }
                clients.Add(HandleAsync(pipe, attachment, timeline, lifetime.Token));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            try { await Task.WhenAll(clients.Append(maintenance)).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            // Persistent registration intentionally survives service restarts.
            // The installer/uninstaller calls --detach while service is stopped.
            Log("Stopped", "Timeline inactive; original microphone remains pass-through.");
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (string sid in new[] { "S-1-5-18", "S-1-5-32-544" })
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-4"), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier("S-1-5-2"), PipeAccessRights.FullControl, AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create("ScreenBridge.Audio.v2", PipeDirection.InOut, 8,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, security);
    }

    private static async Task HandleAsync(NamedPipeServerStream pipe, ApoAttachment attachment, InjectionTimeline timeline, CancellationToken cancellationToken)
    {
        using (pipe)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                byte[] header = new byte[5];
                await pipe.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
                if (BitConverter.ToInt32(header) != 0x53424132) throw new InvalidDataException("Unknown audio protocol.");
                switch (header[4])
                {
                    case 0: break;
                    case 1:
                    {
                        ApoAudioStatus ready = attachment.Status(timeline);
                        if (!ready.Attached) throw new InvalidOperationException(ready.Error ?? "The original microphone is not attached.");
                        int count = await ReadLengthAsync(pipe, timeout.Token).ConfigureAwait(false);
                        if (count <= 0 || count > 48_000 * 2 * 60 * 10 || count % 2 != 0) throw new InvalidDataException("Invalid audio length.");
                        using IDisposable reservation = timeline.Reserve(count);
                        var samples = new float[count];
                        var bytes = new byte[65536];
                        for (int offset = 0; offset < count;)
                        {
                            int batch = Math.Min(bytes.Length / 4, count - offset);
                            await pipe.ReadExactlyAsync(bytes.AsMemory(0, batch * 4), timeout.Token).ConfigureAwait(false);
                            Buffer.BlockCopy(bytes, 0, samples, offset * 4, batch * 4);
                            offset += batch;
                        }
                        if (samples.Any(value => !float.IsFinite(value))) throw new InvalidDataException("Non-finite sound samples.");
                        timeline.Add(samples);
                        break;
                    }
                    case 2: timeline.StopClips(); break;
                    case 4:
                        timeline.SetMasterVolume(await ReadLengthAsync(pipe, timeout.Token).ConfigureAwait(false));
                        break;
                    case 3:
                        int length = await ReadLengthAsync(pipe, timeout.Token).ConfigureAwait(false);
                        if (length is < 0 or > 256) throw new InvalidDataException("Invalid endpoint length.");
                        var endpoint = new byte[length];
                        await pipe.ReadExactlyAsync(endpoint, timeout.Token).ConfigureAwait(false);
                        attachment.Configure(Encoding.UTF8.GetString(endpoint));
                        timeline.SetTarget(attachment.Status(timeline) is { Attached: true } configured ? configured.EndpointId : "");
                        break;
                    default: throw new InvalidDataException("Unknown audio command.");
                }
                await ReplyAsync(pipe, attachment.Status(timeline), timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or System.Runtime.InteropServices.COMException)
            {
                Log("RequestFailed", error.Message);
                if (!timeout.IsCancellationRequested)
                {
                    try { await ReplyAsync(pipe, attachment.Status(timeline) with { Available = false, Error = error.Message }, timeout.Token).ConfigureAwait(false); }
                    catch (IOException) { }
                    catch (OperationCanceledException) { }
                }
            }
        }
    }

    private static async Task<int> ReadLengthAsync(Stream stream, CancellationToken token)
    { var bytes = new byte[4]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false); return BitConverter.ToInt32(bytes); }
    private static async Task ReplyAsync(Stream stream, ApoAudioStatus status, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(status);
        await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }
    private static async Task<string> ReadStatusAsync()
    {
        using var pipe = new NamedPipeClientStream(".", "ScreenBridge.Audio.v2", PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(3000);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        await pipe.WriteAsync(new byte[] { 0x32, 0x41, 0x42, 0x53, 0 }, timeout.Token).ConfigureAwait(false);
        int length = await ReadLengthAsync(pipe, timeout.Token).ConfigureAwait(false);
        if (length is <= 0 or > 16384) throw new InvalidDataException("Invalid service status.");
        var bytes = new byte[length];
        await pipe.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes);
    }
}
