using System.Diagnostics;
using System.Text.Json;
using ScreenBridge.Host.Input;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    private static async Task<int> RunLiveLocalAsync(string output)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        Directory.CreateDirectory(directory);
        SpotifyUsage.DirectoryPath = Path.Combine(directory, "live-usage");
        var before = SpotifyUsage.Read();
        var checks = new List<object>();
        SpotifyLocalReading? original = null;
        bool launched = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
            if (!SpotifyClient.DesktopApp.IsRunning)
            {
                SpotifyClient.DesktopApp.Start();
                launched = true;
            }
            for (int attempt = 0; attempt < 60; attempt++)
            {
                SpotifyClient.LocalMedia.Invalidate();
                original = await SpotifyClient.LocalMedia.ReadAsync(timeout.Token);
                if (original is { Title.Length: > 0 }) break;
                await Task.Delay(250, timeout.Token);
            }
            checks.Add(new { Test = "desktop-start", Status = SpotifyClient.DesktopApp.IsRunning ? "PASS" : "BLOCKED" });
            if (original is not { Title.Length: > 0 })
                checks.Add(new { Test = "native-media-session", Status = "BLOCKED", Reason = "No playable Spotify Windows media session is exposed in this execution session." });
            else
            {
                checks.Add(new { Test = "native-media-session", Status = "PASS", original.CanSeek,
                    original.CanPlay, original.CanPause, original.CanShuffle, original.CanRepeat });
                if (original.CanPlay && original.CanPause)
                {
                    await Verify("pause", 2, 0, state => !state.Playing);
                    await Verify("resume", 1, 0, state => state.Playing);
                }
                if (original.CanSeek && original.DurationTicks > TimeSpan.FromSeconds(15).Ticks)
                {
                    long target = Math.Min(original.DurationTicks / 3, TimeSpan.FromSeconds(30).Ticks);
                    await Verify("seek", 5, target, state => Math.Abs(state.PositionTicks - target) < TimeSpan.FromSeconds(2).Ticks);
                }
                if (original.CanShuffle && original.Shuffle.HasValue)
                    await Verify("shuffle", 6, original.Shuffle.Value ? 0 : 1, state => state.Shuffle == !original.Shuffle.Value);
                if (original.CanRepeat && original.RepeatMode != null)
                {
                    await Verify("repeat-context", 7, 1, state => state.RepeatMode == "context");
                    await Verify("repeat-track", 7, 2, state => state.RepeatMode == "track");
                    await Verify("repeat-off", 7, 0, state => state.RepeatMode == "off");
                }

                async Task Verify(string name, int operation, long argument, Func<SpotifyLocalReading, bool> confirms)
                {
                    var timer = Stopwatch.StartNew();
                    bool accepted = await SpotifyClient.LocalMedia.ExecuteAsync(operation, argument, timeout.Token);
                    bool confirmed = false;
                    while (accepted && timer.Elapsed < TimeSpan.FromSeconds(3))
                    {
                        SpotifyClient.LocalMedia.Invalidate();
                        var state = await SpotifyClient.LocalMedia.ReadAsync(timeout.Token);
                        if (state != null && confirms(state)) { confirmed = true; break; }
                        await Task.Delay(100, timeout.Token);
                    }
                    checks.Add(new { Test = name, Status = confirmed ? "PASS" : "FAIL", Accepted = accepted,
                        Confirmed = confirmed, ElapsedMs = timer.Elapsed.TotalMilliseconds });
                }
            }
        }
        catch (Exception error)
        {
            Exception cause = error.GetBaseException();
            checks.Add(new { Test = "native-suite", Status = "BLOCKED", Error = error.GetType().Name,
                Detail = error.Message, Cause = cause.GetType().Name,
                NativeErrorCode = cause is System.ComponentModel.Win32Exception native ? (int?)native.NativeErrorCode : null });
        }
        finally
        {
            // Restore user playback settings through the same local-only path.
            if (original is { Title.Length: > 0 })
            {
                using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                try
                {
                    if (original.CanShuffle && original.Shuffle.HasValue)
                        await SpotifyClient.LocalMedia.ExecuteAsync(6, original.Shuffle.Value ? 1 : 0, restore.Token);
                    if (original.CanRepeat && original.RepeatMode != null)
                        await SpotifyClient.LocalMedia.ExecuteAsync(7, original.RepeatMode switch { "context" => 1, "track" => 2, _ => 0 }, restore.Token);
                    if (original.CanSeek && original.DurationTicks > 0)
                        await SpotifyClient.LocalMedia.ExecuteAsync(5, original.PositionTicks, restore.Token);
                    if (original.Playing ? original.CanPlay : original.CanPause)
                        await SpotifyClient.LocalMedia.ExecuteAsync(original.Playing ? 1 : 2, 0, restore.Token);
                }
                catch (Exception error)
                { checks.Add(new { Test = "restore-local-state", Status = "FAIL", Error = error.GetType().Name }); }
            }
        }
        var after = SpotifyUsage.Read();
        var report = new { Schema = 1, Scope = "real-desktop-native-only-no-cloud-fallback", RealAccount = true,
            LaunchedSpotify = launched, Checks = checks,
            WebApiRequests = after.Last24Hours.WebApi - before.Last24Hours.WebApi,
            OAuthRequests = after.Last24Hours.OAuth - before.Last24Hours.OAuth,
            CompletedAt = DateTimeOffset.UtcNow };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(output, json);
        Console.WriteLine(json);
        return checks.Any(check => JsonSerializer.Serialize(check).Contains("\"FAIL\"", StringComparison.Ordinal)) ? 1
            : checks.Any(check => JsonSerializer.Serialize(check).Contains("\"BLOCKED\"", StringComparison.Ordinal)) ? 2 : 0;
    }

    // Opt-in real-account diagnostics, before the fake-account setup in Main.
    // It never elects an existing/possibly older app's broker or clears a limit.
    private static async Task<int> RunLiveProbeAsync(string output)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        Directory.CreateDirectory(directory);
        SpotifyClient.RestoreApiLimit();
        var recordedLimit = SpotifyClient.ApiLimit;
        SpotifyClient.LimitStatePath = Path.Combine(directory, "live-api-limit.json");
        SpotifyClient.RestoreApiLimit();
        SpotifyUsage.DirectoryPath = Path.Combine(directory, "live-usage");
        var before = SpotifyUsage.Read();
        var timer = Stopwatch.StartNew();
        object result;
        int exitCode;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var diagnostic = await SpotifyClient.DiagnoseAsync(timeout.Token);
            result = diagnostic;
            exitCode = diagnostic.HttpStatus is >= 200 and < 300 ? 0 : 2;
        }
        catch (Exception error)
        {
            // Do not include HTTP request headers or credentials in reports.
            result = new { Error = error.GetType().Name, Detail = error.Message };
            exitCode = 2;
        }
        var after = SpotifyUsage.Read();
        var report = new
        {
            Schema = 1, Scope = "real-account-single-read-probe", RealAccount = true,
            Binary = typeof(SpotifyClient).Assembly.Location,
            RecordedLimit = recordedLimit, Result = result, ElapsedMs = timer.Elapsed.TotalMilliseconds,
            Requests = new { WebApi = after.Last24Hours.WebApi - before.Last24Hours.WebApi,
                OAuth = after.Last24Hours.OAuth - before.Last24Hours.OAuth,
                Images = after.Last24Hours.Images - before.Last24Hours.Images },
            Usage = after, CompletedAt = DateTimeOffset.UtcNow,
        };
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(output, json);
        Console.WriteLine(json);
        return exitCode;
    }
}
