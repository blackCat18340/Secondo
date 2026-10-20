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
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestLayoutPanelUi(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var results = new List<string>();
        foreach (int width in new[] { 1120, 1380 })
        {
            var editor = new VirtualDeckEditor(Layout(), "Desktop", 1920, 1080,
                new VirtualDeckStorage(Path.Combine(output, "isolated-store-" + width)))
                { Width = width, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
            try
            {
                editor.Show(); Pump();
                Check("components no longer require a workspace tab", editor.FindName("WorkspaceTabs") == null);
                var settings = (Grid)editor.FindName("DeckSettingsOverlay");
                Check("deck settings are a separate closed sheet", settings.Visibility == Visibility.Collapsed);

                var group = (StackPanel)editor.FindName("SoundLibraryGroup");
                var import = (Button)editor.FindName("ImportSoundButton");
                var card = (Border)editor.FindName("DeckSettingsCard");
                var audioHeading = (TextBlock)editor.FindName("SoundOutputSectionHeading");
                var open = (Button)editor.FindName("DeckSettingsButton");
                var close = (Button)editor.FindName("CloseDeckSettingsButton");
                var panel = (StackPanel)editor.FindName("SoundRoutingPanel");
                var settingsScroll = ((DockPanel)card.Child).Children.OfType<ScrollViewer>().Single();
                var sounds = (ItemsControl)editor.FindName("SoundLibraryItems");
                // Render production sound tiles without importing files or
                // writing anything to the user's sound library.
                var buildTile = typeof(VirtualDeckEditor).GetMethod("BuildSoundTile", flags)!;
                sounds.ItemsSource = new[] { "Air horn", "Notification" }.Select(name =>
                    (SoundTile)buildTile.Invoke(editor, [new VirtualDeckAsset
                    { DisplayName = name, Mime = "audio/wav", Path = name + ".wav", Length = 24576 }])!).ToArray();
                Pump(); group.BringIntoView(); Pump();
                Check("sound tiles use visible vector icons", AuditChildren(sounds)
                    .OfType<System.Windows.Shapes.Path>().Count(path => path.Data != null && !path.Data.Bounds.IsEmpty) == 2);
                Check("audio settings live directly in deck settings while import stays in Sounds",
                    ReferenceEquals(panel.Parent, settingsScroll.Content) && !group.IsAncestorOf(panel)
                    && ReferenceEquals(import.Parent, group) && editor.FindName("SoundOutputExpander") == null);
                var heading = (ToggleButton)editor.FindName("SoundLibraryHeading");
                Check("Sounds heading precedes the list, followed only by import",
                    heading.TranslatePoint(new Point(0, heading.ActualHeight), group).Y
                        <= sounds.TranslatePoint(new Point(), group).Y
                    && sounds.TranslatePoint(new Point(0, sounds.ActualHeight), group).Y
                        <= import.TranslatePoint(new Point(), group).Y
                    && group.Children.IndexOf(sounds) < group.Children.IndexOf(import)
                    && group.Children.Count == 3);
                Check("import is a quiet link, not a filled square",
                    ReferenceEquals(import.Style, editor.FindResource("EditorQuietLink"))
                    && import.ActualHeight < 32
                    && AutomationProperties.GetName(import) is "Import sound" or "匯入音效");
                Check("output uses the settings sheet's section heading",
                    ReferenceEquals(audioHeading.Style, editor.FindResource("SettingsSectionTitle")));
                SaveAuditBitmap(Path.Combine(output, $"sound-library-{width}.png"),
                    PanelBitmap(group, (int)Math.Ceiling(group.ActualWidth), (int)Math.Ceiling(group.ActualHeight)));

                void OpenAudioSettings()
                {
                    open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(); panel.BringIntoView(); Settle();
                }
                void CloseAudioSettings() { close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(); }

                var outputPicker = (ComboBox)editor.FindName("SoundOutputComboBox");
                Check("monitoring follows Windows without a separate device selector",
                    editor.FindName("SoundMonitorComboBox") == null && editor.FindName("SoundMonitorLabel") == null);
                var micPicker = (ComboBox)editor.FindName("SoundMicrophoneComboBox");
                var mix = (CheckBox)editor.FindName("SoundMixMicrophoneCheckBox");
                var stateField = typeof(VirtualDeckEditor).GetField("_soundDevices", flags)!;
                string before = JsonSerializer.Serialize(stateField.GetValue(editor));
                var guard = typeof(VirtualDeckEditor).GetField("_updatingInspector", flags)!;
                guard.SetValue(editor, true);
                try
                {
                    Fill(outputPicker, "CABLE Input (VB-Audio Virtual Cable)");
                    Fill(micPicker, "Microphone (FIFINE USB Audio Device)");
                    mix.IsChecked = true; micPicker.IsEnabled = true;
                }
                finally { guard.SetValue(editor, false); }
                OpenAudioSettings();
                Check("opening deck settings shows audio controls without navigating to the library",
                    settings.IsVisible && panel.IsVisible && card.IsAncestorOf(panel)
                    && audioHeading.TranslatePoint(new Point(0, audioHeading.ActualHeight), card).Y
                        <= panel.TranslatePoint(new Point(), card).Y);
                CloseAudioSettings();
                Check("closing deck settings hides the audio controls instead of leaving them in the library",
                    !settings.IsVisible && !panel.IsVisible);
                OpenAudioSettings(); CloseAudioSettings(); OpenAudioSettings();
                Check("reopening settings reuses the same audio controls",
                    ReferenceEquals(editor.FindName("SoundOutputComboBox"), outputPicker) && panel.IsVisible);
                foreach (var pair in new[] { (outputPicker, "SoundOutputLabel") })
                {
                    var label = (TextBlock)editor.FindName(pair.Item2);
                    Point labelOrigin = label.TranslatePoint(new Point(), panel);
                    Point pickerOrigin = pair.Item1.TranslatePoint(new Point(), panel);
                    Check("audio labels are above their full-width selector", labelOrigin.Y + label.ActualHeight <= pickerOrigin.Y
                        && Math.Abs(labelOrigin.X - pickerOrigin.X) < 1 && pair.Item1.ActualWidth >= 190);
                    Check("audio labels do not break words into multiple lines", label.TextWrapping == TextWrapping.NoWrap
                        && label.ActualHeight < label.FontSize * 1.8);
                    Check("audio selectors have an accessible associated label", ReferenceEquals(AutomationProperties.GetLabeledBy(pair.Item1), label));
                }
                foreach (var picker in new[] { outputPicker, micPicker })
                {
                    var choice = (AudioEndpointChoice)picker.SelectedItem;
                    var name = AuditChildren(picker).OfType<TextBlock>().First(text => text.Text == choice.DisplayName);
                    var description = AuditChildren(picker).OfType<TextBlock>().First(text => text.Text == choice.Description);
                    Check("device label and hardware description are separate, readable lines",
                        name.FontWeight == FontWeights.SemiBold && description.FontSize >= 12
                        && description.TranslatePoint(new Point(), picker).Y >= name.TranslatePoint(new Point(0, name.ActualHeight), picker).Y);
                    Check("device text uses wrapping without ellipsis: " + picker.Name,
                        name.TextWrapping == TextWrapping.Wrap && description.TextWrapping == TextWrapping.Wrap
                        && name.TextTrimming == TextTrimming.None && description.TextTrimming == TextTrimming.None);
                    Check("device text fits its selector: " + picker.Name,
                        name.ActualHeight + name.Margin.Top + name.Margin.Bottom + 1 >= name.DesiredSize.Height
                        && description.ActualHeight + description.Margin.Top + description.Margin.Bottom + 1 >= description.DesiredSize.Height);
                    Check("full device name remains available as tooltip and accessible help: " + picker.Name,
                        picker.ToolTip as string == choice.Name && AutomationProperties.GetHelpText(picker) == choice.Name);
                    picker.IsDropDownOpen = true; Pump();
                    Check("device menu renders real choices and preserves the selection", picker.IsDropDownOpen
                        && picker.ItemContainerGenerator.ContainerFromIndex(0) is ComboBoxItem item
                        && AuditChildren(item).OfType<TextBlock>().Any(text => text.Text == choice.DisplayName)
                        && AutomationProperties.GetName(item) == choice.Name && TextSearch.GetTextPath(picker) == "Name"
                        && picker.SelectedValue as string == choice.Id);
                    picker.IsDropDownOpen = false; Pump();
                }
                Check("endpoint formatting also preserves defaults and nested hardware descriptions",
                    new AudioEndpointChoice("", "System default output").DisplayName == "System default output"
                    && new AudioEndpointChoice("", "System default output").Description == ""
                    && new AudioEndpointChoice("test", "Speakers (Display (NVIDIA Audio))").Description == "Display (NVIDIA Audio)"
                    && new AudioEndpointChoice("test", "(device unavailable)").DisplayName == "(device unavailable)");
                Check("the microphone switch has a single-line label", ((TextBlock)editor.FindName("SoundMixMicrophoneLabel")).ActualHeight < 24
                    && AutomationProperties.GetLabeledBy(mix) != null
                    && ReferenceEquals(AutomationProperties.GetLabeledBy(micPicker), AutomationProperties.GetLabeledBy(mix)));
                Check("closing and reopening settings preserves the selected audio endpoints", RetainsSelections());
                Check("render fixtures do not change the actual sound routing settings",
                    JsonSerializer.Serialize(stateField.GetValue(editor)) == before);
                Check("routing scope is available without two paragraphs of persistent copy",
                    audioHeading.ToolTip is string && panel.Children.OfType<TextBlock>().Count() == 1);
                SaveAuditBitmap(Path.Combine(output, $"sound-output-{width}.png"),
                    PanelBitmap(card, (int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight)));
                SaveAuditBitmap(Path.Combine(output, $"deck-settings-{width}.png"), CaptureAuditElement(editor, width, 840));
                double expandedHeight = panel.ActualHeight;
                guard.SetValue(editor, true);
                try { mix.IsChecked = false; micPicker.IsEnabled = false; }
                finally { guard.SetValue(editor, false); }
                Pump();
                Check("microphone-off state hides its device and preserves its selected endpoint", !micPicker.IsEnabled
                    && !micPicker.IsVisible && panel.ActualHeight < expandedHeight - 40
                    && micPicker.SelectedValue as string == "preview-Microphone (FIFINE USB Audio Device)");
                SaveAuditBitmap(Path.Combine(output, $"sound-output-mic-off-{width}.png"),
                    PanelBitmap(card, (int)Math.Ceiling(card.ActualWidth), (int)Math.Ceiling(card.ActualHeight)));
                guard.SetValue(editor, true);
                try { mix.IsChecked = true; micPicker.IsEnabled = true; }
                finally { guard.SetValue(editor, false); }
                Pump();
                Check("re-enabling microphone restores its device without a routing write", micPicker.IsVisible
                    && micPicker.SelectedValue as string == "preview-Microphone (FIFINE USB Audio Device)"
                    && JsonSerializer.Serialize(stateField.GetValue(editor)) == before);

                editor.Height = editor.MinHeight; Pump(); micPicker.BringIntoView(); Pump();
                var scroll = ((DockPanel)card.Child).Children.OfType<ScrollViewer>().Single();
                Point micTop = micPicker.TranslatePoint(new Point(), scroll);
                Point cardTop = card.TranslatePoint(new Point(), editor);
                Point closeTop = close.TranslatePoint(new Point(), editor);
                Check("short windows keep audio settings reachable by scrolling and retain the close button",
                    scroll.ScrollableHeight > 0 && micTop.Y >= -1
                    && micTop.Y + micPicker.ActualHeight <= scroll.ActualHeight + 1 && close.IsVisible
                    && cardTop.Y >= 0 && cardTop.Y + card.ActualHeight <= editor.ActualHeight + 1
                    && closeTop.Y >= 0 && closeTop.Y + close.ActualHeight <= editor.ActualHeight + 1);
                SaveAuditBitmap(Path.Combine(output, $"deck-settings-short-{width}.png"),
                    CaptureAuditElement(editor, (int)Math.Ceiling(editor.ActualWidth), (int)Math.Ceiling(editor.ActualHeight)));

                void Settle()
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    while (watch.ElapsedMilliseconds < 190) Pump();
                    editor.UpdateLayout();
                }

                System.Windows.Media.Imaging.BitmapSource PanelBitmap(FrameworkElement element, int imageWidth, int imageHeight)
                {
                    // A scrolled child inherits its ancestor's clip. Capture
                    // its actual window viewport rather than a blank child.
                    var origin = element.TranslatePoint(new Point(), editor);
                    int x = Math.Max(0, (int)Math.Floor(origin.X));
                    int y = Math.Max(0, (int)Math.Floor(origin.Y));
                    var window = CaptureAuditElement(editor, (int)Math.Ceiling(editor.ActualWidth), (int)Math.Ceiling(editor.ActualHeight));
                    var bitmap = new System.Windows.Media.Imaging.CroppedBitmap(window,
                        new Int32Rect(x, y, Math.Min(imageWidth, window.PixelWidth - x), Math.Min(imageHeight, window.PixelHeight - y)));
                    var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                    bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                    Check("panel previews contain actual rendered content", pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0));
                    return bitmap;
                }

                bool RetainsSelections()
                {
                    CloseAudioSettings(); OpenAudioSettings();
                    Check("deck settings retain one copy of each audio control", settings.IsVisible
                        && settings.IsAncestorOf(panel) && !group.IsAncestorOf(panel));
                    return outputPicker.SelectedValue as string == "preview-CABLE Input (VB-Audio Virtual Cable)"
                        && micPicker.SelectedValue as string == "preview-Microphone (FIFINE USB Audio Device)"
                        && settings.IsVisible;
                }
                void Fill(ComboBox picker, string name)
                {
                    var choice = new AudioEndpointChoice("preview-" + name, name);
                    picker.ItemsSource = new[] { choice };
                    picker.SelectedValue = choice.Id;
                }
                void Check(string name, bool pass)
                {
                    if (!pass) throw new InvalidOperationException(name + $" (width {width})");
                    results.Add("PASS " + name + $" (width {width})");
                }
            }
            finally { editor.Close(); }
        }
        File.WriteAllLines(Path.Combine(output, "result.txt"), results);
    }

}
