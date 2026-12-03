using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Secondo.App;

namespace Secondo.DeckPreview;

internal static partial class Program
{
    // Every state the media panel editor can be in, captured from the real
    // window. Nothing here touches a panel, the user's library or their
    // saved layouts: the store is a throwaway folder under the output.
    private static void RenderMediaManual(string output)
    {
        Directory.CreateDirectory(output);
        const int width = 1380;
        const int height = 840;
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        var layout = new MediaLayout
        {
            BackgroundColor = "#26304A",
            Widgets =
            [
                new MediaWidget
                {
                    Id = "gpu", Kind = "dual-ring", Metric = "gpu.usage",
                    SecondaryMetric = "cpu.usage", Title = "GPU", SecondaryTitle = "CPU",
                    CenterX = .5, CenterY = .34, Width = .62, Height = .62,
                },
                new MediaWidget
                {
                    Id = "bar", Kind = "bar", Metric = "memory.usage", Title = "RAM",
                    CenterX = .5, CenterY = .62, Width = .68, Height = .1,
                },
            ],
        };
        var editor = new MediaLayoutEditor(new MediaLibraryStore(), layout, 1080, 2400,
            new VirtualDeckStorage(Path.Combine(output, "manual-store")))
        {
            Width = width, Height = height, Left = -4000, Top = -4000, ShowInTaskbar = false,
        };
        try
        {
            editor.Show(); Pump();
            var widgets = (List<MediaWidget>)typeof(MediaLayoutEditor)
                .GetField("_widgets", Hidden)!.GetValue(editor)!;
            var overlay = (Canvas)editor.FindName("OverlayCanvas");

            Deselect();
            Shot("01-nothing-selected");

            // The widget half of the library sits under the media half, so
            // the shot of it closes the one above.
            ((Expander)editor.FindName("MediaCategory")).IsExpanded = false; Pump(); Settle(120);
            Shot("02-library-widgets");
            ((Expander)editor.FindName("MediaCategory")).IsExpanded = true; Pump(); Settle(120);

            Click("LibraryHandle"); Settle(320);
            Shot("03-library-closed");
            Click("LibraryHandle"); Settle(320);

            Select(widgets[0]);
            Shot("04-widget-selected");

            foreach ((string shot, string chinese) in new[]
                     {
                         ("06-values", "數值"), ("07-position", "位置"),
                         ("08-appearance", "外觀"), ("09-type", "字體"),
                     })
            {
                // A popup is its own window, so a shot of the editor would
                // not contain it: it is captured from its own content.
                OpenSection(chinese);
                var panel = (System.Windows.Controls.Primitives.Popup)editor.FindName("WidgetSectionPopup");
                var card = (FrameworkElement)panel.Child;
                SaveAuditBitmap(Path.Combine(output, shot + ".png"), CaptureAuditElement(
                    card, (int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight)));
                if (chinese == "字體")
                {
                    // The font list, each name drawn in its own face.
                    ComboBox fonts = AuditChildren(card).OfType<ComboBox>()
                        .First(box => box.Parent is DockPanel row
                            && System.Windows.Automation.AutomationProperties.GetName(row) == "字體");
                    fonts.IsDropDownOpen = true; Settle(400);
                    var fontList = (FrameworkElement)((System.Windows.Controls.Primitives.Popup)
                        fonts.Template.FindName("PART_Popup", fonts)).Child;
                    SaveAuditBitmap(Path.Combine(output, "09b-font-list.png"), CaptureAuditElement(
                        fontList, (int)Math.Ceiling(fontList.ActualWidth), (int)Math.Ceiling(fontList.ActualHeight)));
                    fonts.IsDropDownOpen = false; Pump();
                }
                ClosePopup();
            }

            // Two widgets held at once: the strip stands down to what both
            // of them have, which is nothing but the actions.
            Select(widgets[0]);
            var selection = (HashSet<string>)typeof(MediaLayoutEditor)
                .GetField("_widgetSelection", Hidden)!.GetValue(editor)!;
            selection.Add(widgets[1].Id);
            Invoke(editor, "RefreshSelectionPrimary");
            Render();
            Shot("10-two-widgets");

            // One of the pictures already in the library, so the shots show
            // a real layer. Nothing is imported or written back.
            var assets = (Dictionary<string, MediaLibraryItem>)typeof(MediaLayoutEditor)
                .GetField("_assets", Hidden)!.GetValue(editor)!;
            MediaLibraryItem asset = assets.Values.OrderBy(item => item.Path).First();
            Invoke(editor, "AddLayer", asset, .5, .78); Settle(400);
            Shot("11-picture-layer");

            Click("CoverButton"); Pump();
            Shot("13-background");
            Click("SimpleClearButton"); Pump();

            Select(widgets[1]);
            Invoke(editor, "SetCanvasZoom", 1.6); Pump();
            Shot("15-zoomed");
            Invoke(editor, "SetCanvasZoom", 1.0); Pump();

            // A saved layout, so the picker has a row with its own delete.
            // This writes only into the throwaway store above.
            var store = (MediaLayoutStore)typeof(MediaLayoutEditor)
                .GetField("_layouts", Hidden)!.GetValue(editor)!;
            store.Save(null, LocalizationManager.Text("客廳", "Living room"),
                (MediaLayout)Invoke(editor, "Current")!);
            store.Save(null, LocalizationManager.Text("書房", "Study"),
                (MediaLayout)Invoke(editor, "Current")!);
            Invoke(editor, "RefreshLayoutPicker"); Pump();
            var picker = (ComboBox)editor.FindName("LayoutPicker");
            picker.IsDropDownOpen = true; Settle(220);
            var list = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
            var rows = (FrameworkElement)list.Child;
            SaveAuditBitmap(Path.Combine(output, "17-layout-picker.png"), CaptureAuditElement(
                rows, (int)Math.Ceiling(rows.ActualWidth), (int)Math.Ceiling(rows.ActualHeight)));
            picker.IsDropDownOpen = false; Pump();

            Click("PanelSettingsButton"); Pump();
            Shot("16-panel-settings");
            Invoke(editor, "ClosePanelSettings_Click", editor, new RoutedEventArgs(Button.ClickEvent)); Pump();
        }
        finally { editor.Close(); Pump(); }

        static void Settle(int milliseconds)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds) { Pump(); System.Threading.Thread.Sleep(8); }
            Pump();
        }

        void Shot(string name) => SaveAuditBitmap(
            Path.Combine(output, name + ".png"), CaptureAuditElement(editor, width, height));

        void Render() { typeof(MediaLayoutEditor).GetMethod("Render", Hidden, Type.EmptyTypes)!.Invoke(editor, null); Pump(); }

        void Select(MediaWidget widget) { Invoke(editor, "SelectOnlyWidget", widget); Render(); }

        void Deselect() { Invoke(editor, "ClearSelection"); Render(); }

        void Click(string name) =>
            ((Button)editor.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        void OpenSection(string chinese)
        {
            var links = (StackPanel)editor.FindName("WidgetStripLinks");
            Button link = links.Children.OfType<Button>()
                .First(button => Equals(button.Content, chinese));
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(); Settle(140);
        }

        void ClosePopup()
        {
            ((System.Windows.Controls.Primitives.Popup)editor.FindName("WidgetSectionPopup")).IsOpen = false;
            Pump();
        }
    }
}
