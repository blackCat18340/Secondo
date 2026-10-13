using System.Net;
using System.Text.Json;
using ScreenBridge.Windows.Diagnostics;

namespace ScreenBridge.Host.Input;

internal sealed record SpotifyApiLimit(
    string Kind, string Method, string Endpoint, string Reason,
    string ServerMessage, DateTimeOffset ObservedAt, DateTimeOffset RetryAt,
    double? RetryAfterSeconds, int RequestsInLast30Seconds, string RequestId = "")
{
    internal TimeSpan Remaining => RetryAt > DateTimeOffset.UtcNow
        ? RetryAt - DateTimeOffset.UtcNow : TimeSpan.Zero;
    internal string Description => Kind switch
    {
        "quotaExceeded" => "Spotify's developer API quota is exhausted (QUOTA_EXCEEDED). Local playback controls remain available."
            + (RetryAfterSeconds.HasValue ? $" Retry after {Math.Ceiling(Remaining.TotalSeconds)} seconds."
                : " Spotify did not provide a reset time; ScreenBridge will check again later."),
        "unknown429" => "Spotify returned 429 without a reason or Retry-After. The reset time is unknown; ScreenBridge is backing off.",
        _ => $"Spotify is temporarily rate limiting ScreenBridge. Try again in {Math.Max(1, Math.Ceiling(Remaining.TotalSeconds))} seconds.",
    };
    internal string UserMessage(bool english) => english ? Description : Kind switch
    {
        "quotaExceeded" => "Spotify API 配額已用完（QUOTA_EXCEEDED）。本機播放控制仍可使用。"
            + (RetryAfterSeconds.HasValue ? $"請於 {Math.Max(1, Math.Ceiling(Remaining.TotalSeconds))} 秒後重試。"
                : "Spotify 未提供配額重設時間；ScreenBridge 將稍後再次確認。"),
        "unknown429" => "Spotify 回傳 429，但未提供原因與冷卻時間。ScreenBridge 已暫緩請求，稍後重試。",
        _ => $"Spotify 暫時限制 API 請求。請於 {Math.Max(1, Math.Ceiling(Remaining.TotalSeconds))} 秒後重試；本機播放控制仍可使用。",
    };
}

internal static partial class SpotifyClient
{
    private static SpotifyApiLimit? _apiLimit;
    private static readonly Queue<DateTimeOffset> ApiRequestTimes = new();
    private static readonly object ApiDiagnosticsGate = new();
    private static int _lastApiHttpStatus;
    internal static string? LimitStatePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ScreenBridge", "Spotify", "api-limit.json");
    internal static SpotifyApiLimit? ApiLimit => SpotifyBroker.UseRemote ? SpotifyBroker.Limit : Volatile.Read(ref _apiLimit);

    private static void RecordApiRequest()
    {
        lock (ApiDiagnosticsGate)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            while (ApiRequestTimes.TryPeek(out var at) && now - at > TimeSpan.FromSeconds(30))
                ApiRequestTimes.Dequeue();
            ApiRequestTimes.Enqueue(now);
        }
    }

    internal static void RecordRateLimit(HttpResponseMessage response, string body = "")
    {
        if (response.StatusCode != HttpStatusCode.TooManyRequests) return;
        string reason = "", message = "";
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                reason = String(error, "reason");
                message = String(error, "message");
            }
        }
        catch (JsonException) { }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        double? seconds = response.Headers.RetryAfter?.Delta?.TotalSeconds
            ?? (response.Headers.RetryAfter?.Date is { } date ? Math.Max(0, (date - now).TotalSeconds) : null);
        string kind = reason.Equals("QUOTA_EXCEEDED", StringComparison.OrdinalIgnoreCase)
            ? "quotaExceeded" : seconds.HasValue ? "rateLimited" : "unknown429";
        // An absent header is not a server-provided reset time. Slow retries
        // further for an exhausted quota instead of promising a 30s recovery.
        TimeSpan backoff = TimeSpan.FromSeconds(seconds ?? (kind == "quotaExceeded" ? 900 : 30));
        int count;
        lock (ApiDiagnosticsGate)
        {
            while (ApiRequestTimes.TryPeek(out var at) && now - at > TimeSpan.FromSeconds(30)) ApiRequestTimes.Dequeue();
            count = ApiRequestTimes.Count;
        }
        var limit = new SpotifyApiLimit(kind,
            response.RequestMessage?.Method.Method ?? "", response.RequestMessage?.RequestUri?.AbsolutePath ?? "",
            reason, message.Length > 500 ? message[..500] : message, now, now + backoff, seconds, count,
            response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() ?? "" : "");
        if (ApiLimit is { } previous && previous.RetryAt > limit.RetryAt)
            limit = limit with { RetryAt = previous.RetryAt };
        ApplyApiLimit(limit);
        PersistApiLimit(limit);
        DiagnosticLog.Warning("SpotifyApi429",
            $"HTTP 429: kind={limit.Kind}; method={limit.Method}; endpoint={limit.Endpoint}; "
            + $"reason={limit.Reason}; Retry-After={seconds?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not supplied"}; "
            + $"retryAt={limit.RetryAt:O}; brokerRequests30s={count}; requestId={limit.RequestId}. "
            + "The broker request count excludes other users and other applications.");
    }

    internal static void ApplyApiLimit(SpotifyApiLimit? limit)
    {
        Volatile.Write(ref _apiLimit, limit);
    }

    internal static void RestoreApiLimit()
    {
        if (LimitStatePath == null) return;
        try
        {
            var saved = JsonSerializer.Deserialize<PersistedLimit>(File.ReadAllText(LimitStatePath));
            string client = SpotifyStore.Load().ClientId;
            if (IsUserClientId(client) && saved != null
                && saved.ClientId == client && saved.Limit.Remaining > TimeSpan.Zero)
                ApplyApiLimit(saved.Limit);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private sealed record PersistedLimit(string ClientId, SpotifyApiLimit Limit);
    private static void PersistApiLimit(SpotifyApiLimit limit)
    {
        if (LimitStatePath == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LimitStatePath)!);
            string temp = LimitStatePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new PersistedLimit(SpotifyStore.Load().ClientId, limit)));
            File.Move(temp, LimitStatePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal sealed record SpotifyDiagnosticResult(int? HttpStatus, SpotifyApiLimit? Limit,
        bool Connected, bool LocalSessionAvailable, string Detail);

    internal static async Task<SpotifyDiagnosticResult> DiagnoseAsync(CancellationToken cancellationToken)
    {
        if (SpotifyBroker.UseRemote)
            return await SpotifyBroker.CallAsync<SpotifyDiagnosticResult>("diagnose", null, cancellationToken).ConfigureAwait(false);
        using var usage = SpotifyUsage.Observe("diagnostic:account");
        if (!IsConnected) return new(null, ApiLimit, false, false, "Spotify is not connected.");
        bool local = await LocalMedia.ReadAsync(cancellationToken).ConfigureAwait(false) != null;
        if (RateLimitRemaining > TimeSpan.Zero)
            return new(429, ApiLimit, true, local, "Using the recorded 429; no request sent during cooldown.");
        try
        {
            string token = await TokenAsync(cancellationToken).ConfigureAwait(false);
            _ = await GetUncachedAsync("me/player", token, cancellationToken).ConfigureAwait(false);
            return new(_lastApiHttpStatus, ApiLimit, true, local, "The current playback request succeeded. Historical 429 responses cannot be reconstructed if they were not recorded.");
        }
        catch (SpotifyRateLimitException) { return new(429, ApiLimit, true, local, ApiLimit?.Description ?? "HTTP 429"); }
    }
}
