using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestDesktopDeckPlacement(string output)
    {
        Directory.CreateDirectory(output);
        var results = new List<string>();
        void Expect(bool condition, string description)
        {
            if (!condition)
            {
                throw new InvalidOperationException(description);
            }
            results.Add("PASS " + description);
        }
        string path = Path.Combine(output, "history-" + Guid.NewGuid().ToString("N") + ".json");
        var history = new DesktopDeckPlacementHistory(path);
        var a = new DesktopDeckMonitor("monitor-A", new Rect(0, 0, 1920, 1040), true);
        var b = new DesktopDeckMonitor("monitor-B", new Rect(-2560, -300, 2560, 1400), false);
        var c = new DesktopDeckMonitor("monitor-C", new Rect(1920, 0, 3840, 2080), false);
        DesktopDeckMonitor[] all = [a, b, c];
        Size size = new(520, 300);
        Size minimum = new(260, 190);
        Rect aBounds = new(55, 85, 520, 300);
        Rect bBounds = new(-2500, -225, 780, 450);
        Rect cBounds = new(2050, 180, 1040, 600);
        Expect(history.SelectMonitor(all) == a, "First launch selects the primary monitor.");
        Expect(history.SelectMonitor([]) == null, "An empty desktop does not invent a monitor.");
        history.Remember(a, aBounds, 1, true);
        history.Remember(b, bBounds, 1.5, true);
        history.Remember(c, cBounds, 2, true);
        Expect(history.SelectMonitor(all) == c, "The last explicitly used monitor is preferred.");
        Expect(history.RestoreBounds(a, 1, size, minimum) == aBounds,
            "Each monitor keeps its own position and size.");
        Expect(history.RestoreBounds(b, 1.5, size, minimum) == bBounds,
            "Negative desktop coordinates and 150% DPI round-trip.");
        Expect(history.RestoreBounds(c, 2, size, minimum) == cBounds,
            "A 200% DPI monitor restores native pixel bounds.");
        history = new DesktopDeckPlacementHistory(path);
        Expect(history.SelectMonitor([b, a, c]) == c,
            "Restarting and reordering display enumeration preserve preference.");
        Expect(history.SelectMonitor([a, b]) == b, "Missing the latest monitor falls back to the previous one.");
        Expect(history.SelectMonitor([a]) == a, "Multiple missing monitors fall back through the full history.");
        string beforeFallback = File.ReadAllText(path);
        history.RestoreBounds(b, 1.5, size, minimum);
        Expect(File.ReadAllText(path) == beforeFallback, "Resolving a fallback does not rewrite saved history.");
        history.Remember(b, bBounds, 1.5, false);
        Expect(history.SelectMonitor(all) == c, "Automatic fallback cannot replace the preferred monitor.");
        Expect(history.RestoreBounds(c, 2, size, minimum) == cBounds,
            "Reconnected monitors retain their original positions.");
        var d = new DesktopDeckMonitor("monitor-D", new Rect(0, 0, 1280, 720), true);
        Rect dBounds = history.RestoreBounds(d, 1, size, minimum);
        history.Remember(d, dBounds, 1, false);
        Expect(history.SelectMonitor([d]) == d && history.SelectMonitor([a, d]) == a
            && history.SelectMonitor(all) == c, "A new fallback monitor is appended, without removing absent monitors.");
        history.Remember(b, new Rect(-2400, -150, 780, 450), 1.5, true);
        Expect(new DesktopDeckPlacementHistory(path).SelectMonitor(all) == b,
            "Manually moving a fallback deck makes that monitor the new preference.");
        var movedB = b with { WorkArea = new Rect(0, 1040, 2560, 1400), IsPrimary = true };
        Expect(history.RestoreBounds(movedB, 1.5, size, minimum) == new Rect(160, 1190, 780, 450),
            "Moving a monitor in Windows preserves monitor-relative position.");
        Expect(history.RestoreBounds(movedB, 2, size, minimum) == new Rect(213, 1240, 1040, 600),
            "Changing DPI keeps logical offsets and size.");
        var smallB = b with { WorkArea = new Rect(-800, 0, 800, 480) };
        Expect(smallB.WorkArea.Contains(history.RestoreBounds(smallB, 2, size, minimum)),
            "A reduced work area clamps the entire deck on screen.");
        var tinyB = b with { WorkArea = new Rect(0, 0, 160, 100) };
        Expect(history.RestoreBounds(tinyB, 2, size, minimum) == tinyB.WorkArea,
            "A work area smaller than the minimum size remains reachable.");
        Expect(history.RestoreBounds(b, 1.5, size, minimum) == new Rect(-2400, -150, 780, 450),
            "Temporary clamping never overwrites the original stored geometry.");
        Expect(history.SelectMonitor([b with { Id = "MONITOR-B" }, a])?.Id == "MONITOR-B",
            "Monitor identity matching is case-insensitive.");
        string badPath = Path.Combine(output, "invalid-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(badPath, "{\"Version\":1,\"Monitors\":[null,"
            + "{\"MonitorId\":\"\",\"Width\":300,\"Height\":200},"
            + "{\"MonitorId\":\"monitor-B\",\"X\":8,\"Y\":12,\"Width\":400,\"Height\":250},"
            + "{\"MonitorId\":\"MONITOR-B\",\"Width\":800,\"Height\":500},"
            + "{\"MonitorId\":\"monitor-C\",\"Width\":-1,\"Height\":500}]}");
        var sanitized = new DesktopDeckPlacementHistory(badPath);
        Expect(sanitized.SelectMonitor(all) == b
            && sanitized.RestoreBounds(b, 1, size, minimum) == new Rect(-2552, -288, 400, 250),
            "Invalid and duplicate records are ignored without losing valid positions.");
        File.WriteAllText(badPath, "{\"Version\":1,\"Monitors\":null}");
        Expect(new DesktopDeckPlacementHistory(badPath).SelectMonitor(all) == a,
            "An invalid monitor collection recovers safely.");
        sanitized.Remember(c, cBounds, 0, true);
        Expect(!sanitized.HasPosition(c.Id), "Invalid scale cannot write non-finite positions.");

        string gridPath = Path.Combine(output, "grid-sizes-" + Guid.NewGuid().ToString("N") + ".json");
        var grids = new DesktopDeckPlacementHistory(gridPath);
        grids.Remember(a, new Rect(25, 30, 900, 700), 1, true);
        Expect(grids.RestoreBounds(a, 1, new Size(350, 950), minimum, 3, 8).Size == new Size(350, 950),
            "Legacy placement keeps its position but does not force another grid's size.");
        grids.Remember(a, new Rect(25, 30, 350, 950), 1, true, 3, 8);
        grids.Remember(a, new Rect(25, 30, 1600, 950), 1, true, 25, 25);
        grids = new DesktopDeckPlacementHistory(gridPath);
        Expect(grids.RestoreBounds(a, 1, size, minimum, 3, 8).Size == new Size(350, 950)
            && grids.RestoreBounds(a, 1, size, minimum, 25, 25).Size == new Size(1600, 950),
            "Each grid restores its own viewport dimensions after restart.");
        Expect(grids.RestoreBounds(a, 1, size, minimum, 8, 3).Size == size,
            "A previously unused grid starts with its content size.");
        Expect(grids.RestoreBounds(a, 1, new Size(300, 650), minimum, 3, 8, .64).Size == new Size(300, 650),
            "Changing key size does not reuse a viewport saved at 100 percent.");
        grids.Remember(a, new Rect(25, 30, 300, 650), 1, true, 3, 8, .64);
        grids = new DesktopDeckPlacementHistory(gridPath);
        Expect(grids.RestoreBounds(a, 1, size, minimum, 3, 8, .64).Size == new Size(300, 650)
            && grids.RestoreBounds(a, 1, size, minimum, 3, 8, 1).Size == new Size(350, 950),
            "Each key size retains its own saved viewport after restart.");

        TestNativeDesktopDeckPlacement(output, results);
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
    }

    private static void TestNativeDesktopDeckPlacement(string output, List<string> results)
    {
        void Expect(bool condition, string description)
        {
            if (!condition)
            {
                throw new InvalidOperationException(description);
            }
            results.Add("PASS " + description);
        }
        DesktopDeckMonitor[] actual = VirtualDeckOverlayWindow.ReadDesktopMonitors().ToArray();
        Expect(actual.Length > 0, "Native monitor enumeration returns a working desktop.");
        File.WriteAllText(Path.Combine(output, "connected-monitors.json"), JsonSerializer.Serialize(actual));
        var first = actual.FirstOrDefault(monitor => monitor.IsPrimary) ?? actual[0];
        var second = actual.FirstOrDefault(monitor => monitor.Id != first.Id);
        string path = Path.Combine(output, "native-" + Guid.NewGuid().ToString("N") + ".json");
        var history = new DesktopDeckPlacementHistory(path);
        history.Remember(first, new Rect(first.WorkArea.Left + 55, first.WorkArea.Top + 65, 380, 240), 1, true, 3, 2);
        if (second != null)
        {
            history.Remember(second, new Rect(second.WorkArea.Left + 35, second.WorkArea.Top + 45, 420, 260), 1, true, 3, 2);
        }
        IReadOnlyList<DesktopDeckMonitor> connected = actual;
        var layout = new VirtualDeckLayout { Columns = 3, Rows = 2,
            Pages = [new() { Buttons = [new() { Icon = "home", Action = "home" }] }] };
        VirtualDeckOverlayWindow Create()
        {
            var deck = new VirtualDeckOverlayWindow(layout);
            deck.EnablePlacementTracking(new DesktopDeckPlacementHistory(path), () => connected);
            return deck;
        }
        Rect Expected(VirtualDeckOverlayWindow deck)
        {
            var saved = new DesktopDeckPlacementHistory(path);
            nint handle = new WindowInteropHelper(deck).Handle;
            double scale = Math.Max(96, PlacementGetDpiForWindow(handle)) / 96.0;
            return saved.RestoreBounds(saved.SelectMonitor(connected)!, scale,
                new Size(deck.Width, deck.Height), new Size(deck.MinWidth, deck.MinHeight), 3, 2);
        }
        VirtualDeckOverlayWindow window = Create();
        try
        {
            window.ShowDesktopDeck(); Pump();
            Expect(PlacementBounds(window) == Expected(window),
                "First native Show restores saved placement before display.");
            var preferred = history.SelectMonitor(actual)!;
            string original = File.ReadAllText(path);
            window.HideDesktopDeck(); window.ShowDesktopDeck(); Pump();
            Expect(PlacementBounds(window) == Expected(window) && File.ReadAllText(path) == original,
                "Repeated hide/show neither moves toward the cursor nor rewrites preference.");
            if (second != null)
            {
                connected = [first];
                PlacementSendMessage(new WindowInteropHelper(window).Handle, 0x007E, 32, 0);
                WaitPlacementTimer();
                Expect(PlacementBounds(window) == Expected(window)
                    && new DesktopDeckPlacementHistory(path).SelectMonitor(actual)?.Id == preferred.Id,
                    "A live display-disconnect message restores the previous monitor without promoting it.");
                connected = actual;
                PlacementSendMessage(new WindowInteropHelper(window).Handle, 0x007E, 32, 0);
                WaitPlacementTimer();
                Expect(PlacementBounds(window) == Expected(window) && File.ReadAllText(path) == original,
                    "A live display-reconnect message restores the preferred monitor's exact saved position.");
                window.HideDesktopDeck(); connected = [first];
                PlacementSendMessage(new WindowInteropHelper(window).Handle, 0x007E, 32, 0);
                WaitPlacementTimer();
                Expect(!window.IsVisible, "Display changes never open a hidden deck.");
                window.ShowDesktopDeck(); Pump();
                Expect(PlacementBounds(window) == Expected(window), "A hidden deck uses fallback placement when reopened.");
                connected = actual;
                PlacementSendMessage(new WindowInteropHelper(window).Handle, 0x007E, 32, 0);
                WaitPlacementTimer();
            }
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (second != null)
            {
                Rect previous = PlacementBounds(window);
                PlacementSetWindowPos(hwnd, 0, (int)first.WorkArea.Left + 90,
                    (int)first.WorkArea.Top + 90, (int)previous.Width, (int)previous.Height, 0x0014);
                typeof(VirtualDeckOverlayWindow).GetMethod("PlacementWindowHook",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window,
                    [hwnd, 0x02E0, (nint)0, (nint)0, false]);
                Rect keyboardMove = PlacementBounds(window);
                WaitPlacementTimer();
                Expect(PlacementBounds(window) == keyboardMove
                    && new DesktopDeckPlacementHistory(path).SelectMonitor(actual)?.Id == first.Id,
                    "Keyboard-style cross-monitor moves with DPI notifications are remembered, not undone.");
                preferred = first;
            }
            Rect beforeDrag = PlacementBounds(window);
            Rect work = preferred.WorkArea;
            int x = (int)Math.Round(Math.Clamp(beforeDrag.Left + 40, work.Left, work.Right - beforeDrag.Width));
            int y = (int)Math.Round(Math.Clamp(beforeDrag.Top + 40, work.Top, work.Bottom - beforeDrag.Height));
            PlacementSendMessage(hwnd, 0x0231, 0, 0);
            PlacementSetWindowPos(hwnd, 0, x, y, 0, 0, 0x0015);
            PlacementSendMessage(hwnd, 0x0232, 0, 0);
            Pump();
            Rect afterDrag = PlacementBounds(window);
            Expect(afterDrag != beforeDrag && afterDrag == Expected(window),
                "Native move-loop completion persists the user's new position immediately.");
            double scale = Math.Max(96, PlacementGetDpiForWindow(hwnd)) / 96.0;
            PlacementSetWindowPos(hwnd, 0, x + 10, y + 10,
                (int)Math.Round(440 * scale), (int)Math.Round(280 * scale), 0x0014);
            window.HideDesktopDeck();
            Rect beforeShutdown = PlacementBounds(window);
            window.Shutdown(); window = Create();
            window.ShowDesktopDeck(); Pump();
            Expect(PlacementBounds(window) == beforeShutdown && PlacementBounds(window) == Expected(window),
                "Closing and recreating the actual WPF deck preserves unscheduled position and size changes.");
            SaveAuditBitmap(Path.Combine(output, "desktop-restored.png"), CaptureAuditElement(window,
                (int)Math.Round(window.ActualWidth), (int)Math.Round(window.ActualHeight)));
        }
        finally
        {
            window.Shutdown();
        }
    }

    private static void WaitPlacementTimer()
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(420);
        while (DateTime.UtcNow < deadline)
        {
            Pump();
            Thread.Sleep(10);
        }
        Pump();
    }

    private static Rect PlacementBounds(Window window)
    {
        if (!PlacementGetWindowRect(new WindowInteropHelper(window).Handle, out PlacementTestRect bounds))
        {
            throw new InvalidOperationException("Unable to read native deck bounds.");
        }
        return new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PlacementTestRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlacementGetWindowRect(nint hwnd, out PlacementTestRect bounds);

    [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    private static extern uint PlacementGetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlacementSetWindowPos(nint hwnd, nint insertAfter,
        int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint PlacementSendMessage(nint hwnd, int message, nint wParam, nint lParam);
}
