using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Secondo.App;
using Secondo.Protocol;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    private static void TestEditorWorkspace(string output)
    {
        Directory.CreateDirectory(output);
        var checks = new List<string>();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        foreach (int width in new[] { 1120, 1380 })
        {
            var storage = new VirtualDeckStorage(Path.Combine(output, "store-" + width));
            var original = Layout();
            string untouched = JsonSerializer.Serialize(original);
            var editor = new VirtualDeckEditor(original, "Desktop", 1920, 1080, storage)
                { Width = width, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
            try
            {
                editor.Show(); Pump();
                var rail = (Border)editor.FindName("LibraryPanel");
                var handle = (Button)editor.FindName("LibraryHandle");
                var workspace = (Grid)editor.FindName("EditorWorkspace");
                var canvas = (Grid)editor.FindName("CanvasViewport");
                var offset = (TranslateTransform)editor.FindName("LibraryHandleOffset");
                double edgeY = handle.TranslatePoint(new Point(), workspace).Y;
                Check("initial library is exactly 292 DIP", Near(rail.ActualWidth, 292));
                Check("content has a fixed 292 DIP measure", rail.Child is Border content && Near(content.ActualWidth, 292));
                Click(handle); Settle(100);
                Check("the moving arrow stays attached to the library seam", Near(offset.X, rail.Width, 2));
                Check("library content does not reflow during collapse", Near(((Border)rail.Child).ActualWidth, 292));
                Settle(200);
                Check("collapse ends at zero, including the grid column", Near(rail.Width, 0)
                    && Near(workspace.ColumnDefinitions[0].ActualWidth, 0));
                Check("collapse preserves the arrow's vertical position", Near(handle.TranslatePoint(new Point(), workspace).Y, edgeY));
                Check("closed library gives the canvas the entire workspace",
                    workspace.ColumnDefinitions.Count == 2 && Near(canvas.ActualWidth, workspace.ActualWidth));
                SaveAuditBitmap(Path.Combine(output, $"deck-closed-{width}.png"), CaptureAuditElement(editor, width, 840));
                Click(handle); Settle(45); Click(handle); Settle(45); Click(handle); Settle(300);
                Check("rapid reversal finishes open with no held animation clock", Near(rail.Width, 292)
                    && Near(offset.X, 292) && !rail.HasAnimatedProperties && !offset.HasAnimatedProperties);

                ToggleButton[] headers = [.. new[] { "General", "Media", "System", "Navigation", "Monitoring", "Obs", "Spotify", "SmartHome", "Automation" }
                    .Select(name => ((StackPanel)editor.FindName(name + "LibraryGroup")).Children.OfType<ToggleButton>().Single())];
                var chosen = (VirtualDeckButton?)typeof(VirtualDeckEditor).GetField("_selected", flags)!.GetValue(editor);
                string? inUse = chosen?.Actions.FirstOrDefault() is { } first
                    ? (string)typeof(VirtualDeckEditor).GetMethod("ActionGroup", flags)!.Invoke(editor, [first])! : null;
                Check($"only the category in use starts open ({inUse ?? "none"})",
                    headers.All(header => (header.IsChecked == true) == Equals(header.DataContext, inUse)));
                var mediaHeader = headers[1];
                mediaHeader.IsChecked = !mediaHeader.IsChecked; Pump();
                bool mediaByHand = mediaHeader.IsChecked == true;
                typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null); Pump();
                Check("a category opened or shut by hand stays so while the key's category holds", (mediaHeader.IsChecked == true) == mediaByHand);
                var category = headers[0];
                category.IsChecked = false; Pump();
                var search = (TextBox)editor.FindName("ActionSearchTextBox");
                search.Text = "hotkey"; Pump();
                Check("search reveals matching closed categories", category.IsChecked == true);
                search.Clear(); Pump();
                Check("clearing search restores the closed state", category.IsChecked == false);

                var columns = (TextBox)editor.FindName("ColumnCountTextBox");
                var rows = (TextBox)editor.FindName("RowCountTextBox");
                var frame = (Border)editor.FindName("DevicePreviewFrame");
                var deck = (Canvas)editor.FindName("DeckCanvas");
                Border keyPanel = deck.Children.OfType<Border>().First(b => !b.IsHitTestVisible);
                Rect panelBounds = Bounds(keyPanel, workspace), columnBounds = Bounds(columns, workspace), rowBounds = Bounds(rows, workspace);
                Check("column ruler is above the key panel, not in the library", columnBounds.Bottom <= panelBounds.Top);
                Check("row ruler is beside the key panel, not on top of the collapse handle",
                    rowBounds.Right <= panelBounds.Left && rowBounds.Left >= Bounds(handle, workspace).Right);
                columns.Text = "6"; rows.Text = "4";
                typeof(VirtualDeckEditor).GetMethod("ApplyTypedGridDimensions", flags)!.Invoke(editor, null); Pump();
                Check("typed ruler values update the real layout", editor.Layout.Columns == 6 && editor.Layout.Rows == 4);
                columns.Text = "0";
                typeof(VirtualDeckEditor).GetMethod("ApplyTypedGridDimensions", flags)!.Invoke(editor, null);
                Check("invalid ruler values restore the last valid layout", columns.Text == "6");

                var rulerHost = (Grid)editor.FindName("DeviceRulerHost");
                var deckCanvas = (Canvas)editor.FindName("DeckCanvas");
                foreach (bool framed in new[] { true, false })
                {
                    ((CheckBox)editor.FindName("PhoneFrameCheckBox")).IsChecked = framed; Pump();
                    Border panel = deckCanvas.Children.OfType<Border>().First(b => !b.IsHitTestVisible);
                    double drawn = ((TransformGroup)frame.RenderTransform)
                        .Children.OfType<ScaleTransform>().First().ScaleX;
                    Check($"the rules bracket the key panel, not the device ({(framed ? "framed" : "bare")})",
                        Math.Abs(rulerHost.Width - panel.Width * drawn) < 1
                        && Math.Abs(rulerHost.Height - panel.Height * drawn) < 1);
                    Rect device = frame.TransformToVisual(workspace)
                        .TransformBounds(new Rect(frame.RenderSize));
                    string at = framed ? "phone frame" : "bare deck";
                    Check($"the column count clears the {at}",
                        Bounds(columns, workspace).Bottom <= device.Top);
                    Rect bench = Bounds(canvas, workspace);
                    Check($"a hundred per cent puts the whole deck on the bench ({at})",
                        device.Left >= bench.Left - 1 && device.Right <= bench.Right + 1
                        && device.Top >= bench.Top - 1 && device.Bottom <= bench.Bottom + 1);
                    Check($"a hundred per cent fills one side of the bench ({at})",
                        device.Width >= bench.Width - (124 + 44) - 1
                        || device.Height >= bench.Height - (74 + 92) - 1);
                    Check($"the row count clears the {at}",
                        Bounds(rows, workspace).Right <= device.Left);
                    SaveAuditBitmap(Path.Combine(output, $"{(framed ? "framed" : "bare")}-{width}.png"),
                        CaptureAuditElement(editor, width, 840));
                    Rect settings = Bounds((Button)editor.FindName("DeckSettingsButton"), workspace);
                    Check($"the Deck settings button clears the {at}",
                        settings.Top >= device.Bottom);
                }
                ((CheckBox)editor.FindName("PhoneFrameCheckBox")).IsChecked = true; Pump();

                var rulers = (Grid)editor.FindName("DeviceRulerHost");
                var zoom = typeof(VirtualDeckEditor).GetMethod("ApplyZoom", flags)!;
                var pan = typeof(VirtualDeckEditor).GetMethod("PanBy", flags)!;
                var centre = new Point(frame.ActualWidth / 2, frame.ActualHeight / 2);
                zoom.Invoke(editor, [2.0, centre]);
                pan.Invoke(editor, [new Vector(400, 400)]); Pump();
                Settle(320);
                Check("zooming in hides the counts that no longer line up",
                    rulers.Opacity < .01 && !rulers.IsHitTestVisible);
                zoom.Invoke(editor, [1.0, centre]); Pump();
                Settle(320);
                Check("wheeling back to 100% brings the counts and Deck settings back",
                    rulers.Opacity > .99 && rulers.IsHitTestVisible
                    && ((Button)editor.FindName("DeckSettingsButton")).Opacity > .99);
                Check("wheeling back to 100% also hides the reset button again",
                    ((Button)editor.FindName("ZoomResetButton")).Visibility != Visibility.Visible);

                var strip = (Border)editor.FindName("KeyStrip");
                Border? keyView = deck.Children.OfType<Border>().FirstOrDefault(b => b.Tag is VirtualDeckButton);
                if (keyView != null)
                {
                    typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, keyView.Tag);
                    typeof(VirtualDeckEditor).GetMethod("PositionKeyStrip", flags)!.Invoke(editor, null); Pump();
                    Check("the selected key's strip is actually on screen to be measured",
                        strip.IsVisible && strip.ActualWidth > 0);
                    Settle(80);
                    Rect docked = Bounds(strip, editor);
                    foreach ((double factor, double drag) in new[] { (2.5, 600.0), (4.0, -600.0) })
                    {
                        Rect deckBefore = Bounds(frame, editor);
                        zoom.Invoke(editor, [factor, centre]);
                        pan.Invoke(editor, [new Vector(drag, drag)]); Pump();
                        Check($"the probe really moves the deck at {factor:P0}",
                            Math.Abs(Bounds(frame, editor).Left - deckBefore.Left) > 20);
                        Rect now = Bounds(strip, editor);
                        if (factor > 2) Settle(220);
                        if (factor > 2) SaveAuditBitmap(Path.Combine(output, $"zoomed-{width}.png"),
                            CaptureAuditElement(editor, width, 840));
                        Check($"the key strip stays docked at {factor:P0} after a drag",
                            Math.Abs(now.Left - docked.Left) < 1 && Math.Abs(now.Top - docked.Top) < 1);
                    }
                    zoom.Invoke(editor, [1.0, centre]); Pump();
                    typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, null);
                    typeof(VirtualDeckEditor).GetMethod("PositionKeyStrip", flags)!.Invoke(editor, null); Pump();
                }

                var libraryActions = (StackPanel)editor.FindName("LibraryActionsBar");
                var libraryScroll = AuditChildren(rail).OfType<ScrollViewer>().First();
                foreach (var heading in AuditChildren((StackPanel)editor.FindName("ActionLibraryPanel")).OfType<ToggleButton>())
                    heading.IsChecked = true;
                Pump(); libraryScroll.UpdateLayout(); Pump();
                Check("the library list really overflows, so scrolling it means something",
                    libraryScroll.ScrollableHeight > 0);
                Rect actionsAt = Bounds(libraryActions, editor);
                Check("the library's own actions sit in the library",
                    rail.IsAncestorOf(libraryActions));
                Check("the library's actions are not part of its scrolling content",
                    !libraryScroll.IsAncestorOf(libraryActions));
                libraryScroll.ScrollToEnd(); Pump();
                Rect actionsNow = Bounds(libraryActions, editor);
                Check("the library's actions stay fixed while its list scrolls",
                    Near(actionsNow.Left, actionsAt.Left) && Near(actionsNow.Top, actionsAt.Top));
                Check("the library's actions stay reachable",
                    libraryActions.Children.OfType<Button>()
                        .Where(b => b.Visibility == Visibility.Visible)
                        .All(b => b.IsVisible && b.IsHitTestVisible));
                libraryScroll.ScrollToHome(); Pump();

                var open = (Button)editor.FindName("DeckSettingsButton");
                open.Focus(); Click(open); Pump();
                var sheet = (Grid)editor.FindName("DeckSettingsOverlay");
                Check("settings sheet opens from the canvas without moving shared controls",
                    sheet.IsVisible && ((ComboBox)editor.FindName("DeviceOrientationComboBox")).IsVisible);
                ((Slider)editor.FindName("DeckKeyScaleSlider")).Value = 80;
                ((Slider)editor.FindName("DeckOpacitySlider")).Value = 75;
                Pump();
                Check("sheet changes use the original live appearance handlers",
                    Near(editor.Layout.KeyScale, .8) && Near(editor.Layout.PanelOpacity, .75));
                Check("sheet percentage labels match the real values",
                    ((TextBlock)editor.FindName("DeckKeyScaleValueText")).Text == "80%"
                    && ((TextBlock)editor.FindName("DeckOpacityValueText")).Text == "75%");
                SaveAuditBitmap(Path.Combine(output, $"deck-settings-{width}.png"), CaptureAuditElement(editor, width, 840));
                Click((Button)editor.FindName("CloseDeckSettingsButton")); Pump();
                Check("closing settings restores focus and hides the sheet", !sheet.IsVisible && open.IsKeyboardFocused);
                Check("editing and closing do not mutate the caller's saved layout", JsonSerializer.Serialize(original) == untouched);
                SaveAuditBitmap(Path.Combine(output, $"deck-open-{width}.png"), CaptureAuditElement(editor, width, 840));
            }
            finally { editor.Close(); }

            var firstStore = new VirtualDeckComponentStore(storage);
            HashSet<string> stale = firstStore.LoadCollapsedCategories();
            firstStore.SaveCollapsedCategories(["media.widgets"], mediaCategories: true);
            firstStore.SaveCollapsedCategories(stale);
            Check("deck saves preserve media-category preferences", firstStore.LoadCollapsedCategories().Contains("media.widgets"));

            var media = new MediaLayoutEditor(new MediaLibraryStore(), new MediaLayout
                { Widgets = [new MediaWidget { Kind = "dual-ring", Metric = "gpu.usage", SecondaryMetric = "cpu.usage" }] }, 1080, 2400, storage)
                { Left = -4000, Top = -4000, ShowInTaskbar = false };
            try
            {
                media.Show(); Pump();
                var category = (Expander)media.FindName("WidgetCategory");
                Check("media uses categories, not media/widget tabs", media.FindName("MediaTabButton") == null
                    && media.FindName("MonitorTabButton") == null);
                category.IsExpanded = true; Pump();
                Check("media categories expose their count and real widget controls", Convert.ToInt32(category.Tag) > 0
                    && ((Panel)media.FindName("MonitorTrayPanel")).Children.Count > 0);
                var rail = (Border)media.FindName("DropSurface");
                var handle = (Button)media.FindName("LibraryHandle");
                Click(handle); Settle(300);
                Check("media uses the same zero-width end state", Near(rail.Width, 0)
                    && Near(((TranslateTransform)media.FindName("LibraryHandleOffset")).X, 0));
                Click(handle); Settle(300);
                Check("media restores its fixed-width library", Near(rail.Width, 292));
                SaveAuditBitmap(Path.Combine(output, $"media-library-{width}.png"), CaptureAuditElement(media, (int)media.ActualWidth, (int)media.ActualHeight));
            }
            finally { media.Close(); }
        }
        File.WriteAllLines(Path.Combine(output, "result.txt"), checks);
        Console.WriteLine($"Editor workspace: {checks.Count} checks passed. Font packaging is checked separately.");

        void Check(string name, bool pass)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks.Add("PASS " + name);
        }
        static bool Near(double a, double b, double tolerance = 1) => Math.Abs(a - b) <= tolerance;
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static Rect Bounds(FrameworkElement element, UIElement parent) => new(element.TranslatePoint(new Point(), parent), element.RenderSize);
        static void Settle(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds) { Pump(); Thread.Sleep(8); }
            Pump();
        }
    }
}
