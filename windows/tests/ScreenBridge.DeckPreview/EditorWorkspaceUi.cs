using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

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

                var group = (StackPanel)editor.FindName("GeneralLibraryGroup");
                var category = group.Children.OfType<ToggleButton>().Single();
                category.IsChecked = false; Pump();
                var store = new VirtualDeckComponentStore(storage);
                Check("user-collapsed categories are saved", store.LoadCollapsedCategories().Contains("general"));
                var search = (TextBox)editor.FindName("ActionSearchTextBox");
                search.Text = "hotkey"; Pump();
                Check("search reveals matching closed categories without overwriting their preference",
                    category.IsChecked == true && store.LoadCollapsedCategories().Contains("general"));
                search.Clear(); Pump();
                Check("clearing search restores the saved collapsed state", category.IsChecked == false);

                var columns = (TextBox)editor.FindName("ColumnCountTextBox");
                var rows = (TextBox)editor.FindName("RowCountTextBox");
                var frame = (Border)editor.FindName("DevicePreviewFrame");
                Rect frameBounds = Bounds(frame, workspace), columnBounds = Bounds(columns, workspace), rowBounds = Bounds(rows, workspace);
                Check("column ruler is above the device, not in the library", columnBounds.Bottom <= frameBounds.Top);
                Check("row ruler is beside the device, not on top of the collapse handle",
                    rowBounds.Right <= frameBounds.Left && rowBounds.Left >= Bounds(handle, workspace).Right);
                columns.Text = "6"; rows.Text = "4";
                typeof(VirtualDeckEditor).GetMethod("ApplyTypedGridDimensions", flags)!.Invoke(editor, null); Pump();
                Check("typed ruler values update the real layout", editor.Layout.Columns == 6 && editor.Layout.Rows == 4);
                columns.Text = "0";
                typeof(VirtualDeckEditor).GetMethod("ApplyTypedGridDimensions", flags)!.Invoke(editor, null);
                Check("invalid ruler values restore the last valid layout", columns.Text == "6");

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

            // Both editors may already be open when the other writes its preference.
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
                    && media.FindName("MonitorTabButton") == null && !category.IsExpanded);
                category.IsExpanded = true; Pump();
                Check("media categories expose their count and real widget controls", Convert.ToInt32(category.Tag) > 0
                    && ((StackPanel)media.FindName("MonitorTrayPanel")).Children.Count > 0);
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
