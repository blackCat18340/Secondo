using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestLayoutPanelUi(string output)
    {
        Directory.CreateDirectory(output);
        var results = new List<string>();
        var states = new List<object>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (int width in new[] { 1120, 1380 })
        {
            var layout = Layout();
            layout.Rows = 4;
            var editor = new VirtualDeckEditor(layout, "Desktop", 1920, 1080,
                new VirtualDeckStorage(Path.Combine(output, "isolated-store-" + width)))
                { Width = width, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
            try
            {
                editor.Show(); Pump();
                Check("editor has no machine-wide audio selectors or virtual-cable installation notice",
                    editor.FindName("SoundRoutingPanel") == null && editor.FindName("SoundOutputComboBox") == null
                    && editor.FindName("SoundMicrophoneComboBox") == null && editor.FindName("SoundCableNotice") == null);
                // Stopping everything is reached from the sounds section,
                // where someone already is when they want it. Categories
                // start shut but the selected key's, so open it first.
                ((StackPanel)editor.FindName("SoundLibraryGroup")).Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single().IsChecked = true;
                Pump();
                var stop = (ItemsControl)editor.FindName("SoundStopItems");
                Check("the sounds section carries the stop-everything component",
                    stop.IsVisible
                    && stop.Items.Cast<object>().Count() == 1
                    && (string)stop.Items[0]!.GetType().GetProperty("Id")!.GetValue(stop.Items[0])! == "soundboard.stop");
                var sounds = (ItemsControl)editor.FindName("SoundLibraryItems");
                var group = (StackPanel)editor.FindName("SoundLibraryGroup");
                var import = (Button)editor.FindName("ImportSoundButton");
                Check("stop all sounds remains available before importing a sound", sounds.Items.Count == 0 && stop.Items.Count == 1);
                var workingLayout = (VirtualDeckLayout)typeof(VirtualDeckEditor).GetField("_layout", flags)!.GetValue(editor)!;
                workingLayout.Assets.AddRange(new[] { "Air horn", "Notification" }.Select(name =>
                    new VirtualDeckAsset { DisplayName = name, Mime = "audio/wav", Path = name + ".wav", Length = 24576 }));
                typeof(VirtualDeckEditor).GetMethod("RefreshSoundLibrary", flags)!.Invoke(editor, null);
                Pump(); group.BringIntoView(); Pump();
                // Heading, the sounds, stop-everything, then importing more.
                Check("Sounds retains its list and import action", ReferenceEquals(import.Parent, group)
                    && group.Children.IndexOf(sounds) < group.Children.IndexOf(stop)
                    && group.Children.IndexOf(stop) < group.Children.IndexOf(import)
                    && group.Children.Count == 4);
                // Render the window first: rendering a nested visual at its
                // own size retains its window offset and can produce a blank.
                BitmapSource window = CaptureAuditElement(editor, width, 840);
                Point origin = group.TranslatePoint(new Point(), editor);
                SaveAuditBitmap(Path.Combine(output, $"sounds-section-{width}.png"), new CroppedBitmap(window,
                    new Int32Rect((int)origin.X, (int)origin.Y,
                        Math.Min((int)Math.Ceiling(group.ActualWidth), width - (int)origin.X),
                        Math.Min((int)Math.Ceiling(group.ActualHeight), 840 - (int)origin.Y))));
                SaveAuditBitmap(Path.Combine(output, $"sounds-editor-{width}.png"), window);
                Check("sound tiles retain visible vector icons", AuditChildren(sounds)
                    .OfType<System.Windows.Shapes.Path>().Count(path => path.Data != null && !path.Data.Bounds.IsEmpty) == 2);
                var heading = (ToggleButton)editor.FindName("SoundLibraryHeading");
                heading.IsChecked = false; Pump();
                Check("collapsing Sounds hides its stop component and import action", !stop.IsVisible && !import.IsVisible);
                var search = (TextBox)editor.FindName("ActionSearchTextBox");
                search.Text = (string)editor.FindResource("VirtualDeck.SoundboardStop"); Pump();
                Check("searching the stop action opens Sounds without needing a matching file",
                    stop.IsVisible && stop.Items.Count == 1 && sounds.Items.Count == 0);
                search.Text = "Air horn"; Pump();
                Check("searching a sound filters the stop component independently", sounds.Items.Count == 1 && stop.Items.Count == 0);
                search.Text = string.Empty; Pump();
                Check("clearing search restores the collapsed Sounds category", !stop.IsVisible && !sounds.IsVisible);
                heading.IsChecked = true; Pump(); group.BringIntoView(); Pump();
                var stopButton = AuditChildren(stop).OfType<Button>().Single();
                Check("stop component has its visible name and accessible label",
                    AutomationProperties.GetName(stopButton) == (string)editor.FindResource("VirtualDeck.SoundboardStop")
                    && AuditChildren(stopButton).OfType<TextBlock>().Any(text => text.Text == AutomationProperties.GetName(stopButton)));
                var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
                int keysBefore = page.Buttons.Count;
                stopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Check("the Sounds stop component adds a stop-all key without a sound file",
                    page.Buttons.Count == keysBefore + 1 && page.Buttons[^1].EffectiveActions() is [var stopAction]
                    && stopAction.Type == "soundboard" && stopAction.Value == "stop" && stopAction.GetSetting("file").Length == 0);
                ((Button)editor.FindName("DeckSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                var settings = (Grid)editor.FindName("DeckSettingsOverlay");
                Check("layout settings still open independently", settings.IsVisible);
                var picker = (ComboBox)editor.FindName("DeckAudioMicrophoneComboBox");
                typeof(VirtualDeckEditor).GetField("_loadingDeckAudioDevices", flags)!.SetValue(editor, true);
                picker.ItemsSource = new[] { new AudioEndpointChoice("", "Windows 預設麥克風"),
                    new AudioEndpointChoice("fixture-fifine", "Microphone (fifine Microphone)") };
                picker.SelectedValue = "fixture-fifine";
                var status = (TextBlock)editor.FindName("DeckAudioStatusText");
                status.Text = "已設定：Microphone (fifine Microphone)";
                Pump(); picker.BringIntoView(); Pump();
                // Choosing where the soundboard plays belongs with the deck's
                // own settings, beside the sound library it plays from. It
                // spent one build in the main window; this is the place.
                Check("original microphone setting belongs to the deck settings sheet",
                    picker.IsVisible && settings.IsAncestorOf(picker) && settings.IsAncestorOf(status));
                Check("microphone picker has an accessible label",
                    AutomationProperties.GetLabeledBy(picker) == editor.FindName("DeckAudioMicrophoneLabel"));
                Check("microphone target and service state are visible",
                    picker.IsVisible && picker.ActualHeight >= 32 && status.IsVisible);
                SaveAuditBitmap(Path.Combine(output, $"soundboard-deck-settings-{width}.png"),
                    CaptureAuditElement(editor, width, 840));
                var elements = new List<object>();
                foreach (FrameworkElement element in AuditChildren(settings).Prepend(settings).OfType<FrameworkElement>()
                    .Where(element => element.IsVisible && element.Name.StartsWith("DeckAudio", StringComparison.Ordinal)))
                {
                    Point elementOrigin = element.TranslatePoint(new Point(), editor);
                    string label = element is TextBlock text ? text.Text
                        : element is ComboBox ? "Microphone (fifine Microphone)" : "音效板設定";
                    elements.Add(new { id = element.Name, parentId = "DeckSettingsOverlay",
                        tag = element.GetType().Name, label, interactive = element is ComboBox or Button,
                        role = element is ComboBox ? "combobox" : element is Button ? "button" : "text",
                        rect = new { x = elementOrigin.X, y = elementOrigin.Y, width = element.ActualWidth, height = element.ActualHeight } });
                    Check("soundboard elements fit inside the editor viewport: " + element.GetType().Name + " " + element.Name,
                        elementOrigin.X >= -1 && elementOrigin.Y >= -1 && elementOrigin.X + element.ActualWidth <= width + 1
                        && elementOrigin.Y + element.ActualHeight <= 841);
                }
                states.Add(new { name = "native-wpf-" + width, title = "ScreenBridge 原麥克風音效設定",
                    viewport = new { width, height = 840, devicePixelRatio = 1 }, elements });
                ((Button)editor.FindName("CloseDeckSettingsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check("layout settings can close", !settings.IsVisible);
            }
            finally { editor.Close(); }

            void Check(string name, bool pass)
            {
                if (!pass) throw new InvalidOperationException(name + $" (width {width})");
                results.Add("PASS " + name + $" (width {width})");
            }
        }
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        File.WriteAllText(Path.Combine(output, "native-layout.json"), JsonSerializer.Serialize(states,
            new JsonSerializerOptions { WriteIndented = true }));
    }
}
