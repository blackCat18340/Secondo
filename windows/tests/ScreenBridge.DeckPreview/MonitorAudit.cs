using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenBridge.App;
using ScreenBridge.Monitoring;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestLiveMonitoring(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var results = new List<string>();
        void Check(string name, bool passed)
        {
            if (!passed) throw new InvalidOperationException(name);
            results.Add("PASS: " + name);
        }
        T Wait<T>(Task<T> task)
        {
            var timeout = Stopwatch.StartNew();
            while (!task.IsCompleted && timeout.Elapsed.TotalSeconds < 45) { Pump(); Thread.Sleep(20); }
            if (!task.IsCompleted) throw new TimeoutException("Live hardware query timed out.");
            return task.GetAwaiter().GetResult();
        }
        bool english = LocalizationManager.IsEnglish;
        string AutoLabel(string metric) => VirtualDeckMonitorIdentity.Label(metric, !english);
        var source = new VirtualDeckLayout { Columns = 6, Rows = 4, Pages = [new VirtualDeckPage()] };
        var editor = new VirtualDeckEditor(source, "Live hardware audit", 2400, 1080)
            { Width = 1380, Height = 840, ShowInTaskbar = false, Left = -4000, Top = -4000 };
        VirtualDeckOverlayWindow? deck = null;
        try
        {
            editor.Show(); Pump();
            var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
            var selected = typeof(VirtualDeckEditor).GetField("_selected", flags)!;
            var factory = typeof(VirtualDeckEditor).GetMethod("CreateButton", flags)!;
            var inspector = typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!;
            var draw = typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!;
            var key = (VirtualDeckButton)factory.Invoke(editor, ["monitor.gpu.usage"])!;
            page.Buttons.Add(key); selected.SetValue(editor, key); inspector.Invoke(editor, null);
            var primary = (ComboBox)editor.FindName("MonitorSensorComboBox");
            var label = (TextBox)editor.FindName("MonitorLabelTextBox");
            var action = key.Actions[0];
            var visualization = (ComboBox)editor.FindName("MonitorVisualizationComboBox");
            Check("editor exposes only Text, Circle, Bar and Sparkline", visualization.Items
                .Cast<ComboBoxItem>().Select(item => item.Tag?.ToString())
                .SequenceEqual(new[] { "text", "circle", "linear-bar", "sparkline" }));
            foreach (string retired in new[] { "stacked", "dense", "dual-ring", "quad" })
            {
                action.Settings["visualization"] = retired;
                inspector.Invoke(editor, null);
                Check(retired + " saved keys remain readable as Text", ((ComboBoxItem)visualization.SelectedItem).Tag?.ToString() == "text");
            }
            foreach (string metric in HardwareMetricKeys.All)
            {
                primary.SelectedValue = metric; Pump();
                Check(metric + " selection updates label/title/legacy value", label.Text == AutoLabel(metric)
                    && key.Title == label.Text && action.Value == metric && key.Value == metric);
                string unit = action.Settings["unit"], caption = label.Text;
                foreach (var size in new[] { (1, 1), (2, 1), (1, 2), (2, 2), (3, 2) })
                {
                    ((TextBox)editor.FindName("ButtonWidthTextBox")).Text = size.Item1.ToString();
                    ((TextBox)editor.FindName("ButtonHeightTextBox")).Text = size.Item2.ToString();
                    typeof(VirtualDeckEditor).GetMethod("ApplyButtonDimensions", flags)!.Invoke(editor, null);
                    typeof(VirtualDeckEditor).GetMethod("ApplyInspector", flags)!.Invoke(editor, null);
                    Check(metric + $" {size} retains sensor, caption and unit", action.Value == metric
                        && action.Settings["label"] == caption && label.Text == caption && key.Title == caption
                        && action.Settings["unit"] == unit);
                }
            }
            label.Text = "My custom hardware";
            primary.SelectedValue = "cpu.usage"; Pump();
            Check("custom label survives changing primary sensor", label.Text == "My custom hardware"
                && action.Settings["labelMode"] == "custom");
            label.Text = ""; Pump();
            Check("clearing a custom label restores automatic sensor caption", label.Text == AutoLabel("cpu.usage"));
            primary.SelectedValue = "gpu.usage";
            typeof(VirtualDeckEditor).GetMethod("RefreshMonitorSensorChoices", flags)!.Invoke(editor, null);
            Check("refreshing sensor catalog does not clear the selection or caption", action.Value == "gpu.usage"
                && label.Text == AutoLabel("gpu.usage"));
            action.Settings.Remove("labelMode"); action.Settings["label"] = "GPU Temperature";
            action.Value = "cpu.usage"; inspector.Invoke(editor, null);
            Check("legacy incorrect GPU caption is repaired for the selected CPU sensor", label.Text == AutoLabel("cpu.usage"));
            ((TextBox)editor.FindName("ButtonTitleTextBox")).Text = "Custom CPU label";
            typeof(VirtualDeckEditor).GetMethod("ApplyInspector", flags)!.Invoke(editor, null);
            Check("general title and monitor caption stay synchronized", label.Text == "Custom CPU label"
                && action.Settings["labelMode"] == "custom");
            label.Text = "";
            primary.SelectedValue = "gpu.temperature"; Pump(); draw.Invoke(editor, null);
            SaveAuditBitmap(Path.Combine(output, "editor.png"), CaptureAuditElement(editor, 1380, 840));

            // The production elevated agent is used here, not fixed preview readings.
            IReadOnlyList<HardwareSensorDescriptor> catalog = Wait(HardwareMetricsSession.DiscoverAsync(CancellationToken.None));
            Check("production hardware agent returns a real sensor catalog", catalog.Count > 0);
            var discovered = catalog.Where(sensor => sensor.Group.Contains("CPU", StringComparison.OrdinalIgnoreCase)
                || sensor.Group.Contains("GPU", StringComparison.OrdinalIgnoreCase)
                || sensor.Group.Contains("Memory", StringComparison.OrdinalIgnoreCase)).Take(8).ToArray();
            typeof(VirtualDeckEditor).GetMethod("MergeMonitorSensors", flags)!.Invoke(editor, [catalog]);
            foreach (HardwareSensorDescriptor sensor in discovered)
            {
                primary.SelectedValue = sensor.Key; Pump();
                Check("discovered sensor " + sensor.Name + " updates selected caption/unit", action.Value == sensor.Key
                    && label.Text.Contains(sensor.Name, StringComparison.Ordinal) && action.Settings["unit"] == sensor.Unit);
                Check("discovered hardware receives a non-generic icon", VirtualDeckMonitorIdentity.Icon(sensor.Key) != "gauge");
            }
            var metrics = HardwareMetricKeys.All.Concat(discovered.Select(sensor => sensor.Key)).ToArray();
            HardwareMetricsSession session = Wait(HardwareMetricsSession.OpenAsync(metrics, CancellationToken.None));
            var samples = new List<IReadOnlyDictionary<string, double>>();
            try
            {
                for (int index = 0; index < 3; index++)
                {
                    samples.Add(Wait(session.ReadAsync(CancellationToken.None)));
                    var interval = Stopwatch.StartNew();
                    while (interval.ElapsedMilliseconds < 550) { Pump(); Thread.Sleep(20); }
                }
            }
            finally { Wait(session.DisposeAsync().AsTask().ContinueWith(_ => true)); }
            var actual = samples[^1];
            Check("real CPU, GPU and RAM values are available after sampling", actual.ContainsKey("cpu.usage")
                && actual.ContainsKey("gpu.usage") && actual.ContainsKey("memory.usage"));
            File.WriteAllText(Path.Combine(output, "live-samples.json"), JsonSerializer.Serialize(new
            {
                sampledAt = DateTimeOffset.Now, samples,
                missing = metrics.Where(metric => !actual.ContainsKey(metric)),
                catalog = catalog.Select(sensor => new { sensor.Key, sensor.Name, sensor.Hardware, sensor.Group, sensor.Unit }),
            }, new JsonSerializerOptions { WriteIndented = true }));

            var liveKeys = new[] { "cpu.usage", "gpu.usage", "memory.usage", "gpu.temperature", "gpu.memory.usage" }
                .Select((metric, index) => new VirtualDeckButton { Column = index, Title = AutoLabel(metric),
                    Action = "monitor", Value = metric, Actions = [new VirtualDeckAction { Type = "monitor", Value = metric,
                        Settings = new() { ["label"] = AutoLabel(metric), ["unit"] = metric.EndsWith("temperature") ? "°C" : "%",
                            ["visualization"] = new[] { "text", "circle", "linear-bar", "sparkline", "text" }[index] } }] }).ToList();
            // Include the user's saved monitor keys (only monitoring actions),
            // including the stale captions reproduced in the reported bug.
            string settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenBridge", "virtual-deck-settings.json");
            if (File.Exists(settingsPath))
            {
                using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(settingsPath));
                var savedLayout = JsonSerializer.Deserialize<VirtualDeckLayout>(saved.RootElement.GetProperty("Layout").GetRawText())!;
                IEnumerable<VirtualDeckPage> savedPages = savedLayout.Profiles.Count > 0
                    ? savedLayout.Profiles.SelectMany(profile => profile.Pages) : savedLayout.Pages;
                foreach (var original in savedPages.SelectMany(savedPage => savedPage.Buttons))
                {
                    var monitoring = original.Actions.FirstOrDefault(item => item.Type == "monitor");
                    if (monitoring == null) continue;
                    liveKeys.Add(new VirtualDeckButton { Column = liveKeys.Count, Title = original.Title,
                        Action = "monitor", Value = monitoring.Value, Actions = [monitoring] });
                }
            }
            for (int index = 0; index < liveKeys.Count; index++)
            { liveKeys[index].Column = index % 5; liveKeys[index].Row = index / 5; }
            var liveLayout = new VirtualDeckLayout { DisplayLanguage = LocalizationManager.CurrentLanguage,
                Columns = 5, Rows = (liveKeys.Count + 4) / 5, Pages = [new VirtualDeckPage { Buttons = liveKeys }] };
            deck = new VirtualDeckOverlayWindow(liveLayout) { Width = 1050, Height = 560, ShowInTaskbar = false, Left = -4000, Top = -4000 };
            deck.Show(); Pump();
            var states = (Dictionary<string, VirtualDeckState>)typeof(VirtualDeckOverlayWindow).GetField("_states", flags)!.GetValue(deck)!;
            var started = Stopwatch.StartNew();
            while (started.Elapsed.TotalSeconds < 35 && liveKeys.Any(button => !states.ContainsKey(button.Id))) { Pump(); Thread.Sleep(25); }
            Check("Desktop Deck's own live monitor loop publishes all keys", liveKeys.All(button => states.ContainsKey(button.Id)));
            foreach (var button in liveKeys)
            {
                VirtualDeckMonitorState state = states[button.Id].Monitor!;
                Check(button.Value + " runtime state uses the correct sensor caption/icon/unit", state.Metric == button.Value
                    && state.Label == VirtualDeckMonitorIdentity.ResolveLabel(button.Actions[0], button.Title, !english)
                    && state.HardwareIcon == VirtualDeckMonitorIdentity.Icon(button.Value)
                    && state.Unit == button.Actions[0].Settings["unit"]);
            }
            SaveAuditBitmap(Path.Combine(output, "desktop-live.png"), CaptureAuditElement(deck, 1050, 560));
            // Also sample the Host's own packet producer, so Android is tested
            // against transmitted production state, not a constructed preview.
            var hostAssembly = Assembly.Load("ScreenBridge.Host");
            object hostOptions = hostAssembly.GetType("ScreenBridge.Host.HostOptions")!
                .GetMethod("Defaults", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
            using var packets = new MemoryStream();
            using var writer = new PacketWriter(packets);
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            Task producer = (Task)hostAssembly.GetType("ScreenBridge.Host.ScreenBridgeSession")!
                .GetMethod("PushVirtualDeckStateAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [writer, liveKeys, liveLayout, hostOptions, lifetime.Token])!;
            bool samplingStarted = false;
            while (!producer.IsCompleted)
            {
                if (!samplingStarted && packets.Length > 0)
                {
                    samplingStarted = true;
                    lifetime.CancelAfter(TimeSpan.FromSeconds(2));
                }
                Pump(); Thread.Sleep(20);
            }
            try { producer.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            packets.Position = 0;
            using var reader = new PacketReader(packets);
            var hostStates = new Dictionary<string, VirtualDeckState>();
            while (packets.Position < packets.Length)
            {
                Packet packet = Wait(reader.ReadAsync(CancellationToken.None).AsTask());
                if (packet.Type == PacketType.VirtualDeckState)
                {
                    var state = JsonSerializer.Deserialize<VirtualDeckState>(packet.Payload.AsSpan())!;
                    if (state.Monitor != null) hostStates[state.ButtonId] = state;
                }
            }
            Check("Host actually transmits live monitor readings for every key (received " + hostStates.Count + "/" + liveKeys.Count + ")",
                liveKeys.All(button => hostStates.ContainsKey(button.Id)));
            foreach (var button in liveKeys)
                Check(button.Value + " transmitted Host label/icon/unit matches Desktop Deck",
                    hostStates[button.Id].Monitor!.Label == states[button.Id].Monitor!.Label
                    && hostStates[button.Id].Monitor!.HardwareIcon == states[button.Id].Monitor!.HardwareIcon
                    && hostStates[button.Id].Monitor!.Unit == states[button.Id].Monitor!.Unit);
            File.WriteAllText(Path.Combine(output, "android-live.json"), JsonSerializer.Serialize(new
                { layout = liveLayout, states = liveKeys.Select(button => hostStates[button.Id]).ToArray(), readings = actual },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

            var sheet = new WrapPanel { Width = 1100, Background = new SolidColorBrush(Color.FromRgb(5, 6, 7)) };
            foreach (string kind in new[] { "text", "circle", "linear-bar", "sparkline" })
                foreach (var size in new[] { (130, 130), (280, 130), (130, 280), (280, 280) })
                {
                    var state = JsonSerializer.Deserialize<VirtualDeckMonitorState>(JsonSerializer.Serialize(states[liveKeys[1].Id].Monitor))!;
                    state.Visualization = kind;
                    var view = new VirtualDeckMonitorView(state, "#63DFC9") { Width = size.Item1, Height = size.Item2 };
                    if (kind == "circle")
                    {
                        view.Measure(new Size(size.Item1, size.Item2));
                        view.Arrange(new Rect(0, 0, size.Item1, size.Item2));
                        view.UpdateLayout();
                        var bitmap = CaptureAuditElement(view, size.Item1, size.Item2);
                        byte[] pixels = new byte[size.Item1 * size.Item2 * 4];
                        bitmap.CopyPixels(pixels, size.Item1 * 4, 0);
                        int headerBottom = -1, ringTop = size.Item2;
                        for (int y = 0; y < size.Item2; y++)
                            for (int x = 0; x < size.Item1; x++)
                            {
                                int p = (y * size.Item1 + x) * 4;
                                if (pixels[p + 3] < 200) continue;
                                bool Near(int r, int g, int b) => Math.Abs(pixels[p + 2] - r) < 3
                                    && Math.Abs(pixels[p + 1] - g) < 3 && Math.Abs(pixels[p] - b) < 3;
                                if (Near(0xA8, 0xB5, 0xBC)) headerBottom = Math.Max(headerBottom, y);
                                if (Near(0x2B, 0x39, 0x3F) || Near(0x63, 0xDF, 0xC9)) ringTop = Math.Min(ringTop, y);
                            }
                        Check($"Circle {size} rendered header and ring have clear separation", headerBottom >= 0
                            && ringTop < size.Item2 && ringTop - headerBottom >= Math.Min(size.Item1, size.Item2) * .045);
                    }
                    sheet.Children.Add(new Border { Child = view, BorderThickness = new Thickness(1), BorderBrush = Brushes.DimGray, Margin = new Thickness(4) });
                    Check(kind + $" {size} preserves the live sensor identity", state.Label == AutoLabel("gpu.usage") && state.Metric == "gpu.usage");
                }
            sheet.Measure(new Size(1100, double.PositiveInfinity)); sheet.Arrange(new Rect(sheet.DesiredSize)); sheet.UpdateLayout();
            SaveAuditBitmap(Path.Combine(output, "all-sizes-live.png"), CaptureAuditElement(sheet, 1100, (int)Math.Ceiling(sheet.ActualHeight)));
            foreach (int size in new[] { 130, 280 })
            {
                var state = new VirtualDeckMonitorState { Metric = "cpu.clock", Label = AutoLabel("cpu.clock"),
                    Unit = "MHz", Value = actual["cpu.clock"], Visualization = "circle", Maximum = 6000 };
                var view = new VirtualDeckMonitorView(state, "#63DFC9") { Width = size, Height = size };
                view.Measure(new Size(size, size)); view.Arrange(new Rect(0, 0, size, size)); view.UpdateLayout();
                var bitmap = CaptureAuditElement(view, size, size);
                byte[] pixels = new byte[size * size * 4]; bitmap.CopyPixels(pixels, size * 4, 0);
                int valuePixels = 0; bool fits = true;
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    int p = (y * size + x) * 4;
                    if (pixels[p + 3] < 250 || Math.Abs(pixels[p + 2] - 0xF2) > 2
                        || Math.Abs(pixels[p + 1] - 0xF5) > 2 || Math.Abs(pixels[p] - 0xF7) > 2) continue;
                    valuePixels++;
                    double dx = x + .5 - size * .5, dy = y + .5 - size * .60;
                    fits &= dx * dx + dy * dy < Math.Pow(size * .25, 2);
                }
                Check($"Circle {size} real CPU clock and MHz fit inside the ring", valuePixels > 0 && fits);
                SaveAuditBitmap(Path.Combine(output, $"circle-clock-{size}.png"), bitmap);
            }
            File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        }
        finally { deck?.Shutdown(); editor.Close(); }
    }
}
