using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    // Read-only integration check. It neither opens Spotify nor uses an
    // account, sends playback commands, or treats a missing DLL as a skip.
    private static async Task<int> RunNativeMediaCheckAsync(string reportPath)
    {
        string status = "Fail", detail;
        int result = 1;
        ulong revision = 0;
        var elapsed = Stopwatch.StartNew();
        try
        {
            do
            {
                result = ScreenBridgeSpotifyRevision(out revision);
                if (result < 0 || revision > 0) break;
                await Task.Delay(100);
            } while (elapsed.Elapsed < TimeSpan.FromSeconds(5));

            if (result == 0 && revision > 0)
            {
                int waitResult = ScreenBridgeSpotifyWaitForChange(0, out ulong observed);
                status = waitResult == 0 && observed >= revision ? "Pass" : "Fail";
                detail = "Windows media manager initialized and its bounded event wait observed the initial revision. "
                    + "Playback-change delivery still requires a live Spotify session.";
            }
            else if (result >= 0)
            {
                status = "Blocked";
                detail = "The Windows media manager did not initialize within five seconds in this execution context. "
                    + "No event-delivery pass is claimed; Spotify playback is not required for manager initialization.";
            }
            else
            {
                status = result == unchecked((int)0x80070005) ? "Blocked" : "Fail";
                detail = "Windows media manager initialization returned an explicit HRESULT.";
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            result = error.HResult;
            detail = "Required native media bridge could not load: " + error.GetType().Name;
        }

        var report = new
        {
            Schema = 1, Scope = "native-windows-media-manager-read-only", Status = status,
            Detail = detail, HResult = $"0x{result:X8}", Revision = revision,
            ElapsedMs = elapsed.ElapsedMilliseconds, PlaybackCommands = 0, WebApiRequests = 0,
            SessionId = Process.GetCurrentProcess().SessionId, CompletedAt = DateTimeOffset.UtcNow,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(reportPath, json);
        Console.WriteLine(json);
        return status == "Pass" ? 0 : status == "Blocked" ? 2 : 1;
    }

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyRevision(out ulong revision);

    [DllImport("ScreenBridge.Native.dll", ExactSpelling = true)]
    private static extern int ScreenBridgeSpotifyWaitForChange(ulong previous, out ulong revision);
}
