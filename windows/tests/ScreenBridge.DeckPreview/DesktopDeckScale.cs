using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.Json;
using System.Threading;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// A key on the desktop deck is the same size whatever the grid.
    /// </summary>
    private static void CheckDesktopDeckScale(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var checks = new List<string>();
        var sizes = new Dictionary<string, Size>();
        var measurements = new List<object>();

        foreach ((int columns, int rows) in new[] { (3, 8), (8, 3), (25, 25), (1, 1) })
        {
            var page = new VirtualDeckPage { Name = "Main" };
            var first = new VirtualDeckButton { Column = 0, Row = 0, Title = "Desktop", Icon = "desktop" };
            page.Buttons.Add(first);
            var last = first;
            if (columns > 1 || rows > 1)
            {
                last = new VirtualDeckButton { Column = columns - 1, Row = rows - 1, Title = "Last", Icon = "home" };
                page.Buttons.Add(last);
            }
            var deck = new VirtualDeckOverlayWindow(
                new VirtualDeckLayout { Columns = columns, Rows = rows, Pages = [page] });
            try
            {
                ((System.Windows.Threading.DispatcherTimer)typeof(VirtualDeckOverlayWindow)
                    .GetField("_profileTimer", flags)!.GetValue(deck)!).Stop();
                ((CancellationTokenSource)typeof(VirtualDeckOverlayWindow)
                    .GetField("_monitorLifetime", flags)!.GetValue(deck)!).Cancel();
                deck.Left = -6000; deck.Top = -6000; deck.ShowInTaskbar = false;
                deck.Show(); Pump(); deck.UpdateLayout(); Pump();

                var panel = (Border)deck.FindName("PanelFrame");
                var host = (Grid)deck.FindName("DeckHost");
                var viewport = (ScrollViewer)deck.FindName("KeysViewport");
                var grid = (Grid)deck.FindName("KeysGrid");
                Button View(VirtualDeckButton key) => grid.Children.OfType<Button>()
                    .First(button => button.Tag is VirtualDeckButton item && item.Id == key.Id);
                Rect Bounds(Button view) => view.TransformToAncestor(deck)
                    .TransformBounds(new Rect(0, 0, view.ActualWidth, view.ActualHeight));
                Rect drawn = Bounds(View(first));
                double expected = VirtualDeckStyle.DesktopCell;
                Check($"{columns}x{rows}: rendered buttons stay 96 by 96 DIPs",
                    Math.Abs(drawn.Width - expected) < .01 && Math.Abs(drawn.Height - expected) < .01);
                Check($"{columns}x{rows}: the frame fills the viewport without scaling",
                    Math.Abs(panel.ActualWidth - host.ActualWidth) < 1
                    && Math.Abs(panel.ActualHeight - host.ActualHeight) < 1);
                Check($"{columns}x{rows}: the window was measured for the grid it holds",
                    ((ValueTuple<int, int>)typeof(VirtualDeckOverlayWindow)
                        .GetField("_sizedForGrid", flags)!.GetValue(deck)!) == (columns, rows));

                SaveAuditBitmap(Path.Combine(output, $"desktop-{columns}x{rows}.png"),
                    CaptureAuditElement(deck, (int)deck.ActualWidth, (int)deck.ActualHeight));
                sizes[$"{columns}x{rows}"] = new Size(deck.Width, deck.Height);

                if (columns == 25)
                {
                    Check("25x25: overflow is scrollable on both axes",
                        viewport.ScrollableWidth > 0 && viewport.ScrollableHeight > 0);
                    viewport.ScrollToRightEnd(); viewport.ScrollToBottom();
                    deck.UpdateLayout(); Pump();
                    var end = View(last);
                    Point center = end.TranslatePoint(new Point(end.ActualWidth / 2, end.ActualHeight / 2), viewport);
                    Check("25x25: the final key can be reached and hit after scrolling",
                        center.X > 0 && center.X < viewport.ViewportWidth
                        && center.Y > 0 && center.Y < viewport.ViewportHeight
                        && end.InputHitTest(new Point(end.ActualWidth / 2, end.ActualHeight / 2)) != null);
                    Rect toolbar = ((Grid)deck.FindName("DragBar")).TransformToAncestor(deck)
                        .TransformBounds(new Rect(0, 0, ((Grid)deck.FindName("DragBar")).ActualWidth, 32));
                    Check("25x25: scrolling leaves the toolbar visible", toolbar.Top >= 0 && toolbar.Bottom <= deck.ActualHeight);
                    SaveAuditBitmap(Path.Combine(output, "desktop-25x25-end.png"),
                        CaptureAuditElement(deck, (int)deck.ActualWidth, (int)deck.ActualHeight));
                }
                measurements.Add(new { columns, rows, windowWidth = deck.ActualWidth,
                    windowHeight = deck.ActualHeight, keyWidth = drawn.Width, keyHeight = drawn.Height,
                    viewport.ExtentWidth, viewport.ExtentHeight, viewport.ViewportWidth, viewport.ViewportHeight });
                deck.Width = 300; deck.Height = 230;
                deck.UpdateLayout(); Pump();
                drawn = Bounds(View(first));
                Check($"{columns}x{rows}: manual window resizing preserves button size",
                    Math.Abs(drawn.Width - expected) < .01 && Math.Abs(drawn.Height - expected) < .01);
                viewport.ScrollToRightEnd(); viewport.ScrollToBottom(); deck.UpdateLayout(); Pump();
                Point resizedEnd = View(last).TranslatePoint(new Point(48, 48), viewport);
                Check($"{columns}x{rows}: resized windows retain access to the last key",
                    resizedEnd.X >= 0 && resizedEnd.X <= viewport.ActualWidth
                    && resizedEnd.Y >= 0 && resizedEnd.Y <= viewport.ActualHeight);
            }
            finally { deck.Shutdown(); Pump(); }
        }

        Check("25x25 and 3x8 open at different window sizes", sizes["25x25"] != sizes["3x8"]);
        Check("8x3 opens wider and shorter than 3x8", sizes["8x3"].Width > sizes["3x8"].Width
            && sizes["8x3"].Height < sizes["3x8"].Height);
        File.WriteAllText(Path.Combine(output, "measurements.json"), JsonSerializer.Serialize(measurements,
            new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllLines(Path.Combine(output, "result.txt"), checks);
        Console.WriteLine($"Desktop deck scale: {checks.Count} checks passed.");

        void Check(string name, bool pass)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks.Add("PASS " + name);
        }
    }

    private static void CheckDesktopKeySizes(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var checks = new List<string>();
        var measurements = new List<object>();
        void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
            checks.Add("PASS " + message);
        }
        void StopObservers(VirtualDeckOverlayWindow deck)
        {
            ((CancellationTokenSource)typeof(VirtualDeckOverlayWindow).GetField("_monitorLifetime", flags)!.GetValue(deck)!).Cancel();
            ((System.Windows.Threading.DispatcherTimer)typeof(VirtualDeckOverlayWindow).GetField("_profileTimer", flags)!.GetValue(deck)!).Stop();
        }
        foreach (var dimensions in new[] { (Columns: 3, Rows: 8), (Columns: 25, Rows: 25) })
        {
            Size? fullPanel = null, fullWindow = null;
            foreach (double scale in new[] { 1, .8, .64 })
            {
                var first = new VirtualDeckButton { Icon = "desktop" };
                var wide = new VirtualDeckButton { Icon = "home", Row = 1, ColumnSpan = 2 };
                var layout = new VirtualDeckLayout { Columns = dimensions.Columns, Rows = dimensions.Rows, KeyScale = scale,
                    Pages = [new VirtualDeckPage { Buttons = [first, wide] }] };
                var deck = new VirtualDeckOverlayWindow(layout) { Left = -6000, Top = -6000, ShowInTaskbar = false };
                try
                {
                    StopObservers(deck);
                    deck.Show(); Pump(); deck.UpdateLayout(); Pump();
                    var grid = (Grid)deck.FindName("KeysGrid");
                    var viewport = (ScrollViewer)deck.FindName("KeysViewport");
                    Button View(string id) => grid.Children.OfType<Button>().First(view => view.Tag is VirtualDeckButton key && key.Id == id);
                    Rect KeyBounds(Button view) => view.TransformToAncestor(deck)
                        .TransformBounds(new Rect(0, 0, view.ActualWidth, view.ActualHeight));
                    Rect actual = KeyBounds(View(first.Id));
                    Size panel = new(grid.Width + viewport.Padding.Left + viewport.Padding.Right,
                        grid.Height + viewport.Padding.Top + viewport.Padding.Bottom);
                    fullPanel ??= panel; fullWindow ??= new Size(deck.Width, deck.Height);
                    Check(Math.Abs(actual.Width - 96 * scale) < .01 && Math.Abs(actual.Height - 96 * scale) < .01,
                        $"{dimensions} {scale:P0}: actual key size follows the setting");
                    Check(Math.Abs(panel.Width / fullPanel.Value.Width - scale) < .001
                        && Math.Abs(panel.Height / fullPanel.Value.Height - scale) < .001,
                        $"{dimensions} {scale:P0}: the entire content area scales with the keys");
                    Rect span = KeyBounds(View(wide.Id));
                    Check(Math.Abs(span.Width / actual.Width - (2 + VirtualDeckStyle.GapRatio)) < .001,
                        $"{dimensions} {scale:P0}: spanning keys and gaps scale together");
                    if (dimensions.Columns == 3)
                        Check(viewport.ScrollableWidth < 1 && viewport.ScrollableHeight < 1,
                            $"3x8 {scale:P0}: a fitting layout has no unexpected scrollbars");
                    if (dimensions.Columns == 3 && scale < 1)
                        Check(deck.Width < fullWindow.Value.Width && deck.Height < fullWindow.Value.Height,
                            $"3x8 {scale:P0}: the natural window shrinks with the layout");
                    measurements.Add(new { dimensions.Columns, dimensions.Rows, scale, keyWidth = actual.Width,
                        keyHeight = actual.Height, contentWidth = panel.Width, contentHeight = panel.Height,
                        windowWidth = deck.Width, windowHeight = deck.Height });
                    SaveAuditBitmap(Path.Combine(output, $"desktop-{dimensions.Columns}x{dimensions.Rows}-{scale * 100:F0}.png"),
                        CaptureAuditElement(deck, (int)Math.Ceiling(deck.ActualWidth), (int)Math.Ceiling(deck.ActualHeight)));
                    deck.Width = 300; deck.Height = 230; deck.UpdateLayout(); Pump();
                    Check(Math.Abs(KeyBounds(View(first.Id)).Width - 96 * scale) < .01,
                        $"{dimensions} {scale:P0}: manual resizing changes the viewport only");
                }
                finally { deck.Shutdown(); Pump(); }
            }
        }

        var source = new VirtualDeckLayout { Columns = 3, Rows = 8, Pages = [new VirtualDeckPage
            { Buttons = [new VirtualDeckButton { Icon = "desktop" }] }] };
        var editor = new VirtualDeckEditor(source, "Key size audit", 2400, 1080)
            { Width = 1380, Height = 840, ShowInTaskbar = false, Left = -6000, Top = -6000 };
        try
        {
            editor.Show(); Pump();
            var slider = (Slider)editor.FindName("DeckKeyScaleSlider");
            Size Panel() => (Size)typeof(VirtualDeckEditor).GetField("_deckPanelSize", flags)!.GetValue(editor)!;
            var drawnScale = typeof(VirtualDeckEditor).GetProperty("DrawnScale", flags)!;
            var frame = (Border)editor.FindName("DevicePreviewFrame");
            var canvas = (Canvas)editor.FindName("DeckCanvas");
            var preview = (Grid)editor.FindName("KeyPreviewHost");
            var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
            typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, page.Buttons[0]);
            var previewKey = typeof(VirtualDeckEditor).GetMethod("ShowKeyPreview", flags)!;
            Border KeyView() => canvas.Children.OfType<Border>().First(view =>
                view.Tag is VirtualDeckButton button && button.Id == page.Buttons[0].Id);
            foreach (bool phoneFrame in new[] { false, true })
            {
                ((CheckBox)editor.FindName("PhoneFrameCheckBox")).IsChecked = phoneFrame;
                slider.Value = 100; Pump(); editor.UpdateLayout(); Pump();
                previewKey.Invoke(editor, null); Pump();
                Size originalPanel = Panel(), originalFrame = new(frame.Width, frame.Height);
                Size originalKey = new(KeyView().ActualWidth, KeyView().ActualHeight);
                Size originalPreview = new(preview.Width, preview.Height);
                double camera = (double)drawnScale.GetValue(editor)!;
                foreach (int percent in new[] { 64, 80, 100 })
                {
                    slider.Value = percent;
                    // Force the same rebuilds used after loading or resizing
                    // the editor, not only the immediate slider callback.
                    typeof(VirtualDeckEditor).GetMethod("UpdateDevicePreview", flags)!.Invoke(editor, null);
                    Pump(); editor.UpdateLayout(); Pump();
                    typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!.Invoke(editor, null);
                    previewKey.Invoke(editor, null); Pump();
                    Check(Math.Abs(editor.Layout.KeyScale - percent / 100.0) < .001,
                        $"editor {phoneFrame} {percent}%: stores the desktop size preference");
                    Check(Math.Abs(Panel().Width - originalPanel.Width) < .01
                        && Math.Abs(Panel().Height - originalPanel.Height) < .01
                        && new Size(frame.Width, frame.Height) == originalFrame,
                        $"editor {phoneFrame} {percent}%: canvas and phone frame dimensions stay unchanged");
                    Check(Math.Abs(KeyView().ActualWidth - originalKey.Width) < .01
                        && Math.Abs(KeyView().ActualHeight - originalKey.Height) < .01,
                        $"editor {phoneFrame} {percent}%: editing keys do not change size");
                    Check(new Size(preview.Width, preview.Height) == originalPreview
                        && Math.Abs((double)drawnScale.GetValue(editor)! - camera) < .001,
                        $"editor {phoneFrame} {percent}%: appearance preview and zoom stay unchanged");
                    if (percent == 64 || percent == 100)
                        SaveAuditBitmap(Path.Combine(output, $"editor-phone-{phoneFrame}-{percent}.png"),
                            CaptureAuditElement(editor, 1380, 840));
                }
            }
        }
        finally { editor.Close(); Pump(); }
        File.WriteAllText(Path.Combine(output, "measurements.json"), JsonSerializer.Serialize(measurements,
            new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllLines(Path.Combine(output, "result.txt"), checks);
    }
}
