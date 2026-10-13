using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

/// <summary>Counts HTTP attempts, not polling ticks, cache hits or local IPC.</summary>
internal static class SpotifyUsage
{
    internal sealed record Request(string Id, DateTimeOffset At, string Client, string Kind,
        string Method, string Endpoint, int? Status = null, string Outcome = "pending",
        string OperationId = "", string Trigger = "");
    internal sealed record Endpoint(string Kind, string Method, string Path, long Requests,
        long Successful, long Rejected429, long NoResponse, long Pending);
    internal sealed record Attribution(string Trigger, long WebApi, long OAuth, long Images);
    internal sealed record Window(long WebApi, long OAuth, long Images, Endpoint[] Endpoints,
        Attribution[] Triggers);
    internal sealed record Report(DateTimeOffset GeneratedAt, DateTimeOffset? RecordedSince,
        string Scope, Window Last30Seconds, Window LastHour, Window Last24Hours, Window Today,
        string JournalError);

    internal static string? DirectoryPath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenBridge", "Spotify", "usage");
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Request> Requests = new();
    private static string? _loadedDirectory;
    private static string _journalError = "";
    internal static Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;
    private sealed record Observation(string Id, string Trigger);
    private static readonly AsyncLocal<Observation?> CurrentObservation = new();

    internal static IDisposable Observe(string trigger)
    {
        Observation? previous = CurrentObservation.Value;
        CurrentObservation.Value = new(previous?.Id ?? Guid.NewGuid().ToString("N"),
            previous == null ? trigger : previous.Trigger + "/" + trigger);
        return new ObservationLease(previous);
    }

    private sealed class ObservationLease(Observation? previous) : IDisposable
    {
        public void Dispose() => CurrentObservation.Value = previous;
    }

    internal static string ClientKey(string clientId) => clientId.Length == 0 ? "unconnected"
        : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientId.ToLowerInvariant())))[..12];

    private static string EndpointPath(string address)
    {
        string path = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsolutePath : address.Split('?')[0];
        string[] pieces = path.Split('/');
        for (int index = 0; index + 1 < pieces.Length; index++)
            if (pieces[index] is "playlists" or "albums" or "artists" or "tracks" or "shows" or "episodes"
                && pieces[index + 1].Length > 0) { pieces[index + 1] = "{id}"; index++; }
        return string.Join('/', pieces);
    }

    internal sealed class Attempt(Request request) : IDisposable
    {
        private int _finished;
        internal void Complete(int status) => Finish(status, "response");
        internal void Fail(string outcome) => Finish(null, outcome);
        private void Finish(int? status, string outcome)
        {
            if (Interlocked.Exchange(ref _finished, 1) == 0)
                Record(request with { Status = status, Outcome = outcome });
        }
        public void Dispose() => Fail("noResponse");
    }

    internal static Attempt Begin(string kind, string method, string endpoint, string clientId)
    {
        Observation? observation = CurrentObservation.Value;
        var request = new Request(Guid.NewGuid().ToString("N"), Clock(), ClientKey(clientId), kind,
            method, kind == "image" ? "/artwork" : EndpointPath(endpoint),
            OperationId: observation?.Id ?? "", Trigger: observation?.Trigger ?? "unattributed");
        Record(request);
        return new(request);
    }

    private static void Load()
    {
        if (_loadedDirectory == DirectoryPath) return;
        Requests.Clear();
        _loadedDirectory = DirectoryPath;
        _journalError = "";
        if (DirectoryPath == null || !Directory.Exists(DirectoryPath)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(DirectoryPath, "http-*.jsonl").OrderDescending().Take(14))
                foreach (string line in File.ReadLines(file))
                {
                    try
                    {
                        var request = JsonSerializer.Deserialize<Request>(line);
                        if (request != null && request.At >= Clock().AddDays(-14)) Requests[request.Id] = request;
                    }
                    catch (JsonException) { _journalError = "Some journal records were unreadable; totals may be incomplete."; }
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { _journalError = "The usage journal could not be read; totals may be incomplete."; }
    }

    private static void Record(Request request)
    {
        lock (Sync)
        {
            Load();
            Requests[request.Id] = request;
            foreach (string expired in Requests.Where(pair => pair.Value.At < Clock().AddDays(-14)).Select(pair => pair.Key).ToArray())
                Requests.Remove(expired);
            if (DirectoryPath == null) return;
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                File.AppendAllText(Path.Combine(DirectoryPath, $"http-{request.At.UtcDateTime:yyyyMMdd}.jsonl"),
                    JsonSerializer.Serialize(request) + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (_journalError.Length == 0)
                    DiagnosticLog.Warning("SpotifyUsageJournalFailed", "HTTP counts are available in memory, but could not be persisted.");
                _journalError = "Some HTTP attempts could not be persisted; totals after restart may be incomplete.";
            }
        }
    }

    internal static Report Read(string? clientId = null)
    {
        lock (Sync)
        {
            Load();
            DateTimeOffset now = Clock();
            Request[] requests = Requests.Values.Where(item => clientId == null || item.Client == ClientKey(clientId)).ToArray();
            Window Count(DateTimeOffset since)
            {
                Request[] rows = requests.Where(item => item.At >= since && item.At <= now).ToArray();
                return new(rows.LongCount(item => item.Kind == "webApi"), rows.LongCount(item => item.Kind == "oauth"),
                    rows.LongCount(item => item.Kind == "image"), rows.GroupBy(item => (item.Kind, item.Method, item.Endpoint))
                        .OrderBy(group => group.Key.Kind).ThenBy(group => group.Key.Endpoint).ThenBy(group => group.Key.Method)
                        .Select(group => new Endpoint(group.Key.Kind, group.Key.Method, group.Key.Endpoint, group.LongCount(),
                            group.LongCount(item => item.Status is >= 200 and < 300), group.LongCount(item => item.Status == 429),
                            group.LongCount(item => item.Outcome is "noResponse" or "canceled" or "networkError"),
                            group.LongCount(item => item.Outcome == "pending"))).ToArray(),
                    rows.GroupBy(item => item.Trigger.Length == 0 ? "legacy-unattributed" : item.Trigger)
                        .OrderBy(group => group.Key).Select(group => new Attribution(group.Key,
                            group.LongCount(item => item.Kind == "webApi"), group.LongCount(item => item.Kind == "oauth"),
                            group.LongCount(item => item.Kind == "image"))).ToArray());
            }
            var local = now.ToLocalTime();
            var midnight = new DateTimeOffset(local.Date, local.Offset);
            return new(now, requests.Length == 0 ? null : requests.Min(item => item.At),
                "ScreenBridge-recorded HTTP attempts only. Not Spotify's quota total or remaining allowance. Historical calls before recording are unknown. Image counts cover SpotifyClient downloads, not direct UI thumbnail loads.",
                Count(now.AddSeconds(-30)), Count(now.AddHours(-1)), Count(now.AddHours(-24)), Count(midnight), _journalError);
        }
    }

    internal static void Reset()
    {
        lock (Sync) { Requests.Clear(); _loadedDirectory = null; _journalError = ""; }
    }
}

internal static partial class SpotifyClient
{
    private static async Task<HttpResponseMessage> SendSpotifyHttpAsync(HttpRequestMessage request,
        string kind, CancellationToken cancellationToken, string? clientId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (kind == "webApi") RecordApiRequest();
        using var attempt = SpotifyUsage.Begin(kind, request.Method.Method,
            request.RequestUri?.ToString() ?? "", clientId ?? SpotifyStore.Load().ClientId);
        try
        {
            HttpResponseMessage response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            attempt.Complete((int)response.StatusCode);
            return response;
        }
        catch (OperationCanceledException) { attempt.Fail("canceled"); throw; }
        catch (HttpRequestException) { attempt.Fail("networkError"); throw; }
    }
}
