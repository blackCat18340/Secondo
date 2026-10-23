using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ScreenBridge.App;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    // A render-only review of production WPF controls. Nothing is applied to
    // a real panel, imported into the library or saved to user preferences.
    private static void RenderMediaStyleReview(string output)
    {
        Directory.CreateDirectory(output);
        var states = new List<object>();
        var checks = new List<object>();
        foreach (var size in new[] { (1080, 660), (1380, 840), (1030, 600) })
        {
            var layout = new MediaLayout
            {
                BackgroundColor = "#26304A",
                Widgets = [new MediaWidget
                {
                    Id = "review-gpu", Kind = "dual-ring", Metric = "gpu.usage",
                    SecondaryMetric = "cpu.usage", Title = "GPU", SecondaryTitle = "CPU",
                    Width = .7, Height = .7,
                }],
            };
            var editor = new MediaLayoutEditor(new MediaLibraryStore(), layout, 1080, 2400,
                new VirtualDeckStorage(Path.Combine(output, "preview-store")))
            {
                Width = size.Item1, Height = size.Item2,
                Left = -4000, Top = -4000, ShowInTaskbar = false,
            };
            try
            {
                editor.Show(); Pump();
                var widgets = (List<MediaWidget>)typeof(MediaLayoutEditor).GetField("_widgets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
                Invoke(editor, "SelectOnlyWidget", widgets[0]);
                typeof(MediaLayoutEditor).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!.Invoke(editor, null); Pump();
                editor.UpdateLayout(); Pump();
                Capture("editor");
                var strip = (Border)editor.FindName("LayerTools");
                SaveAuditBitmap(Path.Combine(output, $"inspector-{size.Item1}.png"),
                    CaptureAuditElement(strip, (int)Math.Ceiling(strip.ActualWidth), (int)Math.Ceiling(strip.ActualHeight)));
                Record("inspector", strip);
                var bench = (Border)editor.FindName("StagePane");
                Point benchOrigin = bench.TranslatePoint(new Point(), editor);
                foreach (var point in new[]
                {
                    new Point(benchOrigin.X + 42, benchOrigin.Y + 24),
                    new Point(benchOrigin.X + bench.ActualWidth - 8, benchOrigin.Y + 24),
                    new Point(benchOrigin.X + bench.ActualWidth - 8, benchOrigin.Y + bench.ActualHeight - 8),
                })
                {
                    Invoke(editor, "SelectOnlyWidget", widgets[0]);
                    typeof(MediaLayoutEditor).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!.Invoke(editor, null);
                    editor.UpdateLayout(); Pump();
                    var blank = (UIElement)editor.InputHitTest(point)!;
                    blank.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                        { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                    editor.UpdateLayout(); Pump();
                    Check($"blank workbench hit at {point.X:0},{point.Y:0} clears selection",
                        ((Button)editor.FindName("PanelSettingsButton")).IsVisible && !strip.IsVisible);
                }
                Capture("unselected");
                Point triggerOrigin = ((Button)editor.FindName("PanelSettingsButton")).TranslatePoint(new Point(), editor);
                Point canvasOrigin = ((Border)editor.FindName("CanvasFrame")).TranslatePoint(new Point(), editor);
                Check("panel settings stays below the device",
                    triggerOrigin.Y >= canvasOrigin.Y + ((Border)editor.FindName("CanvasFrame")).ActualHeight);
                ((Button)editor.FindName("PanelSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Capture("settings");
                Record("settings", editor);
                var hex = (TextBox)editor.FindName("PanelBackgroundHexTextBox");
                Check("hex text has room for a complete text line",
                    Descendants(hex).First(element => element.GetType().Name == "TextBoxView").ActualHeight >= 16);
                hex.Text = "#32465A"; Pump();
                Check("typed color updates the composition", ((MediaLayout)Invoke(editor, "Current")!).BackgroundColor == "#32465A");
                hex.Text = "#26304A"; Pump();
                ((Button)editor.FindName("LandscapeButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("orientation preserves the selected widget", ((MediaLayout)Invoke(editor, "Current")!).Orientation == "landscape" && widgets.Count == 1);
                ((Button)editor.FindName("PortraitButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Invoke(editor, "ClosePanelSettings_Click", editor, new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("closing settings restores the settings trigger focus", ((Button)editor.FindName("PanelSettingsButton")).IsKeyboardFocused);
                var row = ((StackPanel)editor.FindName("LayerListPanel")).Children.OfType<Border>().First();
                var select = ((Panel)row.Child).Children.OfType<Button>().First(button => Equals(button.Tag, "layer-select"));
                select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("layer selection restores keyboard focus to its selection button",
                    Keyboard.FocusedElement is Button { Tag: "layer-select" });
            }
            finally { editor.Close(); Pump(); }

            void Capture(string name) => SaveAuditBitmap(
                Path.Combine(output, $"{name}-{size.Item1}.png"),
                CaptureAuditElement(editor, size.Item1, size.Item2));

            void Check(string name, bool passed)
            {
                checks.Add(new { width = size.Item1, name, passed });
                if (!passed) throw new InvalidOperationException(name);
            }

            void Record(string name, FrameworkElement root)
            {
                var elements = new List<object>();
                Walk(root, null);
                states.Add(new
                {
                    name = $"native-wpf-{name}-{size.Item1}", title = "Media panel — native WPF",
                    viewport = new { width = root.ActualWidth, height = root.ActualHeight, devicePixelRatio = 1 },
                    elements,
                });
                void Walk(DependencyObject node, string? parentId)
                {
                    if (node is FrameworkElement element && element.IsVisible && element.ActualWidth > 0 && element.ActualHeight > 0)
                    {
                        string id = string.IsNullOrEmpty(element.Name) ? $"element-{elements.Count}" : element.Name;
                        Point point = element.TranslatePoint(new Point(), root);
                        string label = AutomationProperties.GetName(element);
                        if (string.IsNullOrEmpty(label)) label = element switch
                        {
                            TextBlock text => text.Text,
                            ContentControl control => control.Content as string ?? "",
                            _ => "",
                        };
                        elements.Add(new { id, parentId, tag = element.GetType().Name, label,
                            interactive = element is ButtonBase or TextBox or ComboBox or Slider,
                            rect = new { x = point.X, y = point.Y, width = element.ActualWidth, height = element.ActualHeight } });
                        parentId = id;
                    }
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i), parentId);
                }
            }
        }
        File.WriteAllText(Path.Combine(output, "native-layout.json"), JsonSerializer.Serialize(states, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(output, "interaction-checks.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
