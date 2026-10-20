using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// How long a bulb ignores you after its socket is switched on.
/// </summary>
/// <remarks>
/// Switching the socket is instant; the bulb behind it has to boot, join the
/// network and start listening. Anything sent during that window is dropped
/// without a word, which from a deck key looks like the bulb deciding not to
/// answer. This measures the window against the real hardware: it switches
/// the socket on, then asks the bulb to change colour until it does.
/// </remarks>
internal static class LampWakeProbe
{
    /// <summary>Send one command to a bulb that is already on, and say what happened.</summary>
    internal static async Task PokeAsync(string bulbName, CancellationToken cancellationToken)
    {
        var devices = (await SmartHome.ScanAsync(cancellationToken).ConfigureAwait(false)).ToList();
        SmartHomeDevice? bulb = Find(devices, bulbName);
        if (bulb == null) { Console.WriteLine($"找不到「{bulbName}」"); return; }
        Console.WriteLine($"{bulb.Name} · {bulb.Id} · {bulb.Address}");
        Console.WriteLine($"  Readiness={bulb.Readiness} Offline={bulb.Offline} LocalAvailable={bulb.XiaomiLocalAvailable}");
        Console.WriteLine($"  IsOn={bulb.IsOn} LightMode={bulb.CurrentLightMode} Note={bulb.Note ?? "(無)"}");
        foreach (SmartHomeCapability capability in bulb.AvailableCapabilities)
        {
            VirtualDeckState state = SmartHome.State(bulb, capability);
            Console.WriteLine($"  - {capability.Name} [{capability.Control}] Enabled={state.Enabled}");
        }
        SmartHomeCapability bright = bulb.AvailableCapabilities.First(
            capability => capability.Id == "brightness"
                || capability.Control == SmartHomeControl.Level && capability.Unit == "%");
        var clock = Stopwatch.StartNew();
        SmartHomeDevice? answered = await SmartHomeCommands.ApplyAsync(
            bulb, new SmartHomeRequest(bright, Level: 40), cancellationToken).ConfigureAwait(false);
        Console.WriteLine();
        Console.WriteLine($"亮度設 40%：{(answered != null ? "成功" : "失敗")}，花了 {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>Listen to a real bulb and report what it announces.</summary>
    internal static async Task ListenAsync(string bulbName, CancellationToken cancellationToken)
    {
        var devices = (await SmartHome.ScanAsync(cancellationToken).ConfigureAwait(false)).ToList();
        SmartHomeDevice? bulb = Find(devices, bulbName);
        if (bulb == null) { Console.WriteLine($"找不到「{bulbName}」"); return; }
        Console.WriteLine($"連到 {bulb.Name} {bulb.Address}:55443，聽它自己報狀態…");
        var clock = Stopwatch.StartNew();
        int heard = 0;
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(TimeSpan.FromSeconds(25));
        Task listening = YeelightNotifications.WatchAsync(
            bulb.Id,
            () => bulb,
            device =>
            {
                Interlocked.Increment(ref heard);
                Console.WriteLine($"[{clock.ElapsedMilliseconds,6} ms] 推播：開={device.IsOn} 亮度={device.Brightness} 模式={device.LightMode} 離線={device.Offline}");
            },
            window.Token);

        // Change it from here; the bulb should announce each change itself.
        SmartHomeCapability bright = bulb.AvailableCapabilities.First(
            capability => capability.Id == "brightness"
                || capability.Control == SmartHomeControl.Level && capability.Unit == "%");
        foreach (int level in new[] { 30, 70, 50 })
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"[{clock.ElapsedMilliseconds,6} ms] 送出：亮度 {level}%");
            await SmartHomeCommands.ApplyAsync(
                bulb, new SmartHomeRequest(bright, Level: level), cancellationToken)
                .ConfigureAwait(false);
        }
        try { await listening.WaitAsync(TimeSpan.FromSeconds(12), cancellationToken); }
        catch (Exception) { }
        window.Cancel();
        Console.WriteLine();
        Console.WriteLine($"收到 {Volatile.Read(ref heard)} 則推播");
    }

    internal static async Task RunAsync(
        string socketName,
        string bulbName,
        CancellationToken cancellationToken)
    {
        Console.WriteLine("掃描…");
        var devices = (await SmartHome.ScanAsync(cancellationToken).ConfigureAwait(false)).ToList();
        SmartHomeDevice? socket = Find(devices, socketName);
        SmartHomeDevice? bulb = Find(devices, bulbName);
        if (socket == null) { Console.WriteLine($"找不到「{socketName}」"); return; }
        if (bulb == null) { Console.WriteLine($"找不到「{bulbName}」"); return; }
        Console.WriteLine($"插座 {socket.Name} {socket.Id} · 狀態 {(socket.IsOn == true ? "開" : "關")}");
        Console.WriteLine($"燈泡 {bulb.Name} {bulb.Id} · {bulb.Readiness}");

        SmartHomeCapability power = socket.AvailableCapabilities
            .First(capability => capability.Control == SmartHomeControl.Toggle);

        Console.WriteLine("\n--- 關閉插座，等 3 秒讓燈泡完全斷電 ---");
        await SmartHomeCommands.ApplyAsync(
            socket, new SmartHomeRequest(power, Target: false), cancellationToken)
            .ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);

        Console.WriteLine("--- 打開插座，開始對燈泡下調色指令 ---");
        var clock = Stopwatch.StartNew();
        await SmartHomeCommands.ApplyAsync(
            socket, new SmartHomeRequest(power, Target: true), cancellationToken)
            .ConfigureAwait(false);
        Console.WriteLine($"[{clock.ElapsedMilliseconds,6} ms] 插座已開");

        SmartHomeCapability? colour = bulb.AvailableCapabilities
            .FirstOrDefault(capability => capability.IsColour)
            ?? bulb.AvailableCapabilities.FirstOrDefault(
                capability => capability.Control == SmartHomeControl.Toggle);
        if (colour == null) { Console.WriteLine("這顆燈泡沒有可用的顏色或開關能力"); return; }
        Console.WriteLine($"使用能力：{colour.Id} ({colour.Control})");

        long firstAnswer = -1;
        int attempt = 0;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(90) && !cancellationToken.IsCancellationRequested)
        {
            attempt++;
            long sentAt = clock.ElapsedMilliseconds;
            // Alternate two hues so a success is visible in the room as well
            // as in the log.
            // A MIoT colour arrives as a packed RGB level, with the channel
            // string alongside it; this is what the deck itself sends.
            string hex = attempt % 2 == 0 ? "#FF2060" : "#20C0FF";
            SmartHomeRequest request;
            if (colour.IsColour && VirtualDeckColor.TryParse(hex, out int rgb))
            {
                request = new SmartHomeRequest(
                    colour,
                    Level: colour.Id.StartsWith("miot:", StringComparison.Ordinal) ? rgb : null,
                    Option: VirtualDeckColor.Channels(rgb));
            }
            else
            {
                request = new SmartHomeRequest(colour, Target: attempt % 2 == 0);
            }
            SmartHomeDevice? answered = await SmartHomeCommands
                .ApplyAsync(bulb, request, cancellationToken).ConfigureAwait(false);
            long took = clock.ElapsedMilliseconds - sentAt;
            bool ok = answered != null;
            Console.WriteLine($"[{clock.ElapsedMilliseconds,6} ms] 第 {attempt,2} 次 · {(ok ? "有回應" : "沒回應")} · 這次花 {took} ms");
            if (ok && firstAnswer < 0)
            {
                firstAnswer = clock.ElapsedMilliseconds;
                Console.WriteLine($"\n>>> 燈泡第一次接受指令：插座開啟後 {firstAnswer} ms");
                // Keep going a little, to see whether it stays reachable.
                deadline = Stopwatch.StartNew();
                if (attempt > 0) { }
            }
            if (firstAnswer >= 0 && clock.ElapsedMilliseconds - firstAnswer > 6000) break;
            await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(false);
        }

        Console.WriteLine(firstAnswer < 0
            ? "\n>>> 90 秒內燈泡始終沒有接受指令"
            : $"\n>>> 發呆時間：約 {firstAnswer} ms");
    }

    private static SmartHomeDevice? Find(
        System.Collections.Generic.IEnumerable<SmartHomeDevice> devices,
        string name) =>
        devices.FirstOrDefault(device =>
            device.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
}
