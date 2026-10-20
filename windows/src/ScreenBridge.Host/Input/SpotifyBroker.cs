using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ScreenBridge.Protocol;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

/// <summary>One API/cache/command owner per user session. No client HTTP fallback.</summary>
internal static class SpotifyBroker
{
    private const int MaximumMessageBytes = 8 * 1024 * 1024;
    private static readonly AsyncLocal<bool> InsideRequest = new();
    private static readonly SemaphoreSlim ElectionGate = new(1, 1);
    private static readonly CancellationTokenSource Lifetime = new();
    private static bool _enabled;
    private static bool _owner;
    private static int _watching;
    private static IDisposable? _localObservation;
    private static long _revision;
    private static bool _commandPending;
    private static readonly object ObservationGate = new();
    private static readonly object ReplyGate = new();
    private static readonly string OwnerId = Guid.NewGuid().ToString("N");
    private static readonly HashSet<string> RetiredOwners = [];
    private static string _observedOwner = "";
    private static long _observedSequence, _replySequence;
    internal static SpotifyApiLimit? Limit { get; private set; }
    internal static long Revision => Interlocked.Read(ref _revision);
    internal static string PipeName { get; set; } = CreatePipeName();
    internal static bool UseRemote => _enabled && !InsideRequest.Value;
    internal static bool CommandPending => UseRemote ? _commandPending : SpotifyClient.LocalCommandPending;
    internal static void Enable() => _enabled = true;
    internal static void Stop() { Lifetime.Cancel(); _localObservation?.Dispose(); }

    private static string CreatePipeName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            identity.User?.Value ?? Environment.UserName)))[..16];
        using var process = Process.GetCurrentProcess();
        return $"ScreenBridge.Spotify.v1.{hash}.{process.SessionId}";
    }

    private sealed record Request(string Operation, JsonElement Argument);
    private sealed record Reply(JsonElement Value, string Owner, long Sequence, long Revision, bool CommandPending,
        SpotifyApiLimit? Limit, string Error = "", bool Canceled = false, bool RateLimited = false);

    internal static async Task<T> CallAsync<T>(string operation, object? argument, CancellationToken cancellationToken)
    {
        using var pipe = await ConnectAsync(cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(operation == "connect" ? TimeSpan.FromMinutes(4) : TimeSpan.FromSeconds(45));
        var request = new Request(operation, JsonSerializer.SerializeToElement(argument));
        Reply reply;
        if (pipe == null) reply = await ExecuteRequestAsync(request, timeout.Token).ConfigureAwait(false);
        else
        {
            await WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
            reply = await ReadAsync<Reply>(pipe, timeout.Token).ConfigureAwait(false);
        }
        ReceiveObservation(reply.Owner, reply.Sequence, reply.Revision, reply.CommandPending, reply.Limit);
        if (reply.Canceled) throw new OperationCanceledException(cancellationToken);
        if (reply.Error.Length > 0)
        {
            if (reply.RateLimited && reply.Limit is { } limit && limit.Remaining > TimeSpan.Zero)
                throw new SpotifyRateLimitException(limit.Remaining, limit);
            throw new InvalidOperationException(reply.Error);
        }
        if (operation is not ("status" or "watch") && Interlocked.CompareExchange(ref _watching, 1, 0) == 0) _ = WatchAsync();
        return reply.Value.Deserialize<T>()!;
    }

    internal static void ReceiveObservation(string owner, long sequence, long revision, bool commandPending, SpotifyApiLimit? limit)
    {
        bool changed;
        lock (ObservationGate)
        {
            if (_observedOwner != owner)
            {
                if (RetiredOwners.Contains(owner)) return;
                if (_observedOwner.Length > 0) RetiredOwners.Add(_observedOwner);
                _observedOwner = owner;
                _observedSequence = 0;
            }
            if (sequence <= _observedSequence) return;
            _observedSequence = sequence;
            // Replies can arrive out of order. Old status reads must not erase
            // a newer command revision or its API cooldown.
            Limit = limit;
            _commandPending = commandPending;
            changed = Interlocked.Exchange(ref _revision, revision) != revision;
        }
        if (changed) SpotifyClient.ReceiveBrokerRevision();
    }

    private static async Task WatchAsync()
    {
        try
        {
            while (!Lifetime.IsCancellationRequested)
            {
                string owner;
                long revision;
                lock (ObservationGate) { owner = _observedOwner; revision = _revision; }
                // The service holds this local IPC request until a change;
                // replies wake Desktop and Android observers immediately.
                _ = await CallAsync<bool>("watch", new { owner, revision }, Lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        { DiagnosticLog.Warning("SpotifyBrokerDisconnected", "The next Spotify read will reconnect to the local service."); }
        finally { Interlocked.Exchange(ref _watching, 0); }
    }

    private static NamedPipeClientStream Client() => new(".", PipeName, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
    {
        if (_owner) return null;
        var pipe = Client();
        try { await pipe.ConnectAsync(100, ct).ConfigureAwait(false); return pipe; }
        catch (TimeoutException) { pipe.Dispose(); }
        catch { pipe.Dispose(); throw; }
        await ElectionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_owner)
            {
                try
                {
                    var first = Server(first: true);
                    _owner = true;
                    SpotifyClient.RestoreApiLimit();
                    _localObservation = SpotifyClient.ObserveLocalChanges();
                    _ = ServeAsync(first);
                    DiagnosticLog.Info("SpotifyBrokerStarted", "This process owns the shared Spotify cache and local media controls.");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally { ElectionGate.Release(); }
        // The elected owner uses its command queue directly. Other processes
        // use the pipe; none of them maintains another HTTP client/cache.
        if (_owner) return null;
        pipe = Client();
        try { await pipe.ConnectAsync(3000, ct).ConfigureAwait(false); return pipe; }
        catch { pipe.Dispose(); throw; }
    }

    private static NamedPipeServerStream Server(bool first = false) => new(PipeName, PipeDirection.InOut,
        64, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
            | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None));

    private static async Task ServeAsync(NamedPipeServerStream listener)
    {
        var handlers = new List<Task>();
        try
        {
            while (!Lifetime.IsCancellationRequested)
            {
                await listener.WaitForConnectionAsync(Lifetime.Token).ConfigureAwait(false);
                var connected = listener;
                // Retain a listener before closing any connection: no second owner.
                listener = Server();
                handlers.RemoveAll(task => task.IsCompleted);
                handlers.Add(HandleAsync(connected));
            }
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested) { }
        catch (IOException error) { DiagnosticLog.Error("SpotifyBrokerFailed", "The shared Spotify service stopped.", error); }
        finally { listener.Dispose(); await Task.WhenAll(handlers).ConfigureAwait(false); _owner = false; }
    }

    private static async Task HandleAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token))
        {
            deadline.CancelAfter(TimeSpan.FromMinutes(4));
            InsideRequest.Value = true;
            try
            {
                var request = await ReadAsync<Request>(pipe, deadline.Token).ConfigureAwait(false);
                Reply reply = await ExecuteRequestAsync(request, deadline.Token).ConfigureAwait(false);
                await WriteAsync(pipe, reply, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or JsonException) { }
            finally { InsideRequest.Value = false; }
        }
    }

    private static async Task<Reply> ExecuteRequestAsync(Request request, CancellationToken ct)
    {
        bool previous = InsideRequest.Value;
        InsideRequest.Value = true;
        try
        {
            object? value = null;
            string error = "";
            bool canceled = false;
            bool limited = false;
            try { value = await DispatchAsync(request, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { canceled = true; }
            catch (Exception failure) { error = failure.Message; limited = failure is SpotifyRateLimitException; }
            JsonElement data = JsonSerializer.SerializeToElement(value);
            lock (ReplyGate)
                return new Reply(data, OwnerId, ++_replySequence, SpotifyClient.PlaybackRevision,
                    SpotifyClient.LocalCommandPending, SpotifyClient.ApiLimit, error, canceled, limited);
        }
        finally { InsideRequest.Value = previous; }
    }

    private static async Task<object?> DispatchAsync(Request request, CancellationToken ct)
    {
        JsonElement arg = request.Argument;
        switch (request.Operation)
        {
            case "status": return true;
            case "capabilities": return await SpotifyClient.CapabilitiesAsync(ct).ConfigureAwait(false);
            case "controlInterval":
                return (await SpotifyClient.ContinuousControlIntervalAsync(arg.Deserialize<VirtualDeckButton>()!, ct).ConfigureAwait(false)).TotalMilliseconds;
            case "watch":
                return arg.GetProperty("owner").GetString() != OwnerId
                    || await SpotifyClient.WaitForPlaybackChangeAsync(arg.GetProperty("revision").GetInt64(), ct).ConfigureAwait(false);
            case "snapshot": return await SpotifyClient.ReadSnapshotAsync(ct,
                arg.GetProperty("includeArtwork").GetBoolean(), arg.GetProperty("requireApiMetadata").GetBoolean(),
                arg.TryGetProperty("requireVolume", out var requireVolume) && requireVolume.GetBoolean()).ConfigureAwait(false);
            case "execute": return await SpotifyClient.ExecuteAsync(arg.Deserialize<VirtualDeckAction>()!, ct).ConfigureAwait(false);
            case "tracks": return await SpotifyClient.ReadTrackListAsync(arg.GetProperty("key").Deserialize<VirtualDeckButton>()!, ct,
                arg.GetProperty("loadMore").GetBoolean()).ConfigureAwait(false);
            case "select": return await SpotifyClient.SelectTrackAsync(arg.GetProperty("key").Deserialize<VirtualDeckButton>()!,
                arg.GetProperty("rowId").GetString()!, ct).ConfigureAwait(false);
            case "cover": return await SpotifyClient.CoverAsync(arg.GetString()!, ct).ConfigureAwait(false);
            case "targetName": return await SpotifyClient.TargetNameAsync(arg.GetString()!, ct).ConfigureAwait(false);
            case "art": return await SpotifyClient.ReadArtworkAsync(arg.GetString()!, ct).ConfigureAwait(false);
            case "saved": return await SpotifyClient.IsSavedAsync(arg.GetString()!, ct).ConfigureAwait(false);
            case "library": return await SpotifyClient.LibraryAsync(ct).ConfigureAwait(false);
            case "diagnose": return await SpotifyClient.DiagnoseAsync(ct).ConfigureAwait(false);
            case "connect":
                var settings = await SpotifyClient.ConnectAsync(arg.GetString() ?? "", ct).ConfigureAwait(false);
                return new SpotifySettings { ClientId = settings.ClientId, Scope = settings.Scope, ExpiresAt = settings.ExpiresAt };
            default: throw new InvalidOperationException("Unknown Spotify service operation.");
        }
    }

    private static async Task WriteAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value);
        if (payload.Length > MaximumMessageBytes) throw new InvalidDataException("Spotify service reply is too large.");
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
        await stream.WriteAsync(length, ct).ConfigureAwait(false);
        await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaximumMessageBytes) throw new InvalidDataException("Invalid Spotify service message size.");
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload) ?? throw new InvalidDataException("Empty Spotify service message.");
    }
}
