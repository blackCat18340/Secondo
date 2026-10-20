using System;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.SpotifyCheck;

/// <summary>
/// What Spotify is actually telling us about volume right now.
/// </summary>
/// <remarks>
/// Volume is the one reading that comes from a device rather than from a
/// track, so when it is missing the question is which device is playing and
/// what it says about itself. This prints that, rather than guessing.
///
/// It reads twice, in the order the deck observer reads: first the plain
/// snapshot it sends every poll, then the metadata snapshot it only fetches
/// when a volume control is on screen. A fader shows whatever the first one
/// carries, so the two readings disagreeing is the whole defect.
/// </remarks>
internal static class LiveVolumeProbe
{
    internal static async Task RunAsync()
    {
        ScreenBridge.Windows.Diagnostics.DiagnosticLog.Initialize("SpotifyCheck",
            ScreenBridge.Windows.Diagnostics.DiagnosticLogLevel.Debug);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Console.WriteLine("Spotify 桌面程式執行中：" + SpotifyClient.DesktopApp.IsRunning);
        Console.WriteLine("這台電腦的名字：" + SpotifyClient.DesktopApp.DeviceName);

        // The deck does not read Spotify itself: it asks the one process
        // that owns the API over a pipe, and that reply is JSON. Anything
        // the round trip drops is a reading the deck never sees, however
        // correctly this process read it.
        Console.WriteLine();
        Console.WriteLine("── 先驗證 pipe 上的 JSON 來回有沒有漏欄位 ──");
        var sample = new SpotifyClient.SpotifySnapshot(
            true, "歌", "人", "", 0.5, false, false, "track",
            Volume: 72, VolumeQuality: "confirmed", VolumeSupported: true,
            VolumeObservedAt: DateTimeOffset.UtcNow);
        byte[] wire = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sample);
        Console.WriteLine(System.Text.Encoding.UTF8.GetString(wire));
        var back = System.Text.Json.JsonSerializer
            .Deserialize<SpotifyClient.SpotifySnapshot>(wire);
        Console.WriteLine($"來回後：音量={back!.Volume}  音量品質={back.VolumeQuality}  "
            + $"可設定={back.VolumeSupported}  標題={back.Title}");

        Console.WriteLine();
        Console.WriteLine("── 第一次讀取：控制台每輪都做的那個（不要求音量）──");
        SpotifyClient.SpotifySnapshot? plain = await SpotifyClient
            .ReadSnapshotAsync(timeout.Token, includeArtwork: false)
            .ConfigureAwait(false);
        Report(plain);

        Console.WriteLine();
        Console.WriteLine("── 第二次讀取：有音量鍵時才做的那個（要求音量）──");
        SpotifyClient.SpotifySnapshot? full = await SpotifyClient
            .ReadSnapshotAsync(timeout.Token, includeArtwork: false,
                requireApiMetadata: true, requireVolume: true)
            .ConfigureAwait(false);
        Report(full);

        Console.WriteLine();
        Console.WriteLine("── 再做一次第一次那個讀取（看音量有沒有留下來）──");
        Report(await SpotifyClient
            .ReadSnapshotAsync(timeout.Token, includeArtwork: false)
            .ConfigureAwait(false));

        if (full == null) return;
        var key = new VirtualDeckButton
        {
            Id = "probe",
            Title = "volume",
            Control = "fader",
            Actions = { new VirtualDeckAction { Type = "spotify", Value = "volume" } },
        };
        Console.WriteLine();
        Console.WriteLine("── 推桿實際會收到的狀態（暫停中）──");
        Describe(key, plain);
        Describe(key, full);

        // Reading correctly is not the same as publishing. The deck does not
        // call the reads above -- it runs the observer, which decides per
        // poll which keys get a state at all, and the volume key's state is
        // published inside a gate the track list's is not. So run the real
        // observer and watch what it actually sends.
        Console.WriteLine();
        Console.WriteLine("── 跑真正的控制台觀察器，印出它實際送出的每個狀態 ──");
        using var watching = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var order = new VirtualDeckStateOrder();
        var flow = new VirtualDeckStateFlow();
        int published = 0;
        try
        {
            await SpotifyClient.ObserveDeckAsync([key], state =>
            {
                published++;
                bool stamped = flow.Stamp(state, flow.BeginRead(state.ButtonId), "desktop");
                bool accepted = stamped && order.Accept(state);
                Console.WriteLine($"第 {published} 筆：Level={state.Level}  Enabled={state.Enabled}"
                    + $"  StateKnown={state.StateKnown}  Quality={state.Quality}"
                    + $"  來源={state.Source}  →  {(accepted ? "畫上去" : stamped ? "被排序擋掉" : "被 Stamp 擋掉")}");
                return Task.CompletedTask;
            }, watching.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        Console.WriteLine($"（25 秒內總共送出 {published} 筆）");
    }

    private static void Describe(VirtualDeckButton key, SpotifyClient.SpotifySnapshot? snapshot)
    {
        if (snapshot == null) { Console.WriteLine("（沒有快照）"); return; }
        VirtualDeckState state = SpotifyClient.StateForButton(key, snapshot, false);
        Console.WriteLine($"Level={state.Level}  Enabled={state.Enabled}  "
            + $"StateKnown={state.StateKnown}  Quality={state.Quality}");
    }

    private static void Report(SpotifyClient.SpotifySnapshot? snapshot)
    {
        if (snapshot == null) { Console.WriteLine("讀不到任何播放狀態。"); return; }
        SpotifyClient.SpotifySnapshot state = snapshot;
        Console.WriteLine($"正在播放：{state.Title} — {state.Artist}");
        Console.WriteLine($"播放中：{state.Playing}   品質：{state.Quality}   來源：{state.Source}");
        Console.WriteLine($"音量：{state.Volume}   音量品質：{state.VolumeQuality ?? "(無)"}");
        Console.WriteLine($"音量可設定：{state.VolumeSupported}");
        Console.WriteLine($"音量觀測時間：{state.VolumeObservedAt?.ToString() ?? "(無)"}");
        Console.WriteLine($"播放來源（context）：'{state.Context}'   context 可信：{state.ContextKnown}");
    }
}
