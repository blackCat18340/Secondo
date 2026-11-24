using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Peers;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Audio;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestEditorInteractions(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var checks = new List<string>();
        var sourceKey = new VirtualDeckButton { Id = "editable", Title = "Workspace", Icon = "folder", Color = "#DD9944", Toggle = true, Actions =
            [new() { Type = "hotkey", Value = "CTRL+1" }, new() { Type = "text", Value = "Hello", Press = "double" }, new() { Type = "hotkey", Value = "CTRL+3", Press = "long" }] };
        var page = new VirtualDeckPage { Id = "main", Name = "Main", Buttons = [sourceKey] };
        var profile = new VirtualDeckProfile { Id = "default", Name = "Default", Pages = [page] };
        var source = new VirtualDeckLayout { Columns = 6, Rows = 3, Profiles = [profile], DefaultProfileId = profile.Id };
        string original = JsonSerializer.Serialize(source);
        SoundboardDeviceStore.Save(new SoundboardDeviceSettings());
        foreach (int width in new[] { 1120, 1380 })
        {
            var masterWrites = new List<int>();
            var editor = new VirtualDeckEditor(source, "Desktop", 1920, 1080, new VirtualDeckStorage(Path.Combine(output, "store-" + width)))
                { Width = width, Height = width == 1120 ? 700 : 840, Left = -4000, Top = -4000, ShowInTaskbar = false,
                    SpotifyPreviewCoverReader = (_, _) => Task.FromResult(""),
                    SoundboardMasterVolumeWriter = (percent, cancellation) =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        SoundboardDeviceStore.SaveMasterVolume(percent);
                        masterWrites.Add(percent);
                        return Task.CompletedTask;
                    } };
            try
            {
                editor.Show(); Pump();
                VirtualDeckPage current = Field<VirtualDeckPage>(editor, "_page");
                VirtualDeckButton key = current.Buttons[0];
                Select(key);
                var strip = Find<Border>(editor, "KeyStrip");
                var viewport = Find<Grid>(editor, "CanvasViewport");
                var view = Find<Canvas>(editor, "DeckCanvas").Children.OfType<Border>().Single(v => ReferenceEquals(v.Tag, key));
                Check("no permanent inspector column", Find<Grid>(editor, "EditorWorkspace").ColumnDefinitions.Count == 2);
                Check("selecting a key reveals the contextual strip", strip.IsVisible);
                Rect stripRect = Bounds(strip, viewport), keyRect = Bounds(view, viewport);
                Check("the strip is below the actual selected key", stripRect.Top >= keyRect.Bottom);
                // The strip belongs to the workbench, not to the deck. It
                // used to be centred on how wide the deck was drawn, so
                // every zoom and drag slid it along; now it is centred on
                // the bench and the deck can move underneath it.
                var frame = Find<Border>(editor, "DevicePreviewFrame");
                Invoke(editor, "PositionKeyStrip"); Pump(); editor.UpdateLayout(); Pump();
                Rect bench = Bounds(strip, viewport);
                void CheckStripCentre(double zoom, string at)
                {
                    Invoke(editor, "ApplyZoom", zoom, new Point(frame.ActualWidth / 2, frame.ActualHeight / 2));
                    Invoke(editor, "PanBy", new Vector(500, 500));
                    Pump(); editor.UpdateLayout(); Pump();
                    Rect bar = Bounds(strip, viewport);
                    Check($"the strip stays on the bench, not on the deck, at {at}",
                        Math.Abs((bar.Left + bar.Right) / 2 - viewport.ActualWidth / 2) < 2
                        && Math.Abs(bar.Top - bench.Top) < 2);
                }
                CheckStripCentre(0.5, "half size");
                CheckStripCentre(2, "twice size");
                CheckStripCentre(1, "actual size");
                Check("the strip remains inside the canvas", stripRect.Left >= 0 && stripRect.Right <= viewport.ActualWidth + 1);
                Find<TextBox>(editor, "ButtonTitleTextBox").Text = "Edited inline"; Pump();
                Check("inline rename updates the actual layout immediately", key.Title == "Edited inline");
                Click(editor, "KeyActionsButton");
                Check("actions open in a dedicated sheet", Find<Grid>(editor, "KeyActionsOverlay").IsVisible && Find<ScrollViewer>(editor, "KeyInspectorScroll").IsVisible);
                Rect sheetBounds = Bounds(Find<Grid>(editor, "KeyActionsOverlay").Children.OfType<Border>().Single(), Find<Grid>(editor, "EditorWorkspace"));
                Check("action sheet fits inside the real window at minimum and normal sizes", sheetBounds.Top >= 0 && sheetBounds.Bottom <= Find<Grid>(editor, "EditorWorkspace").ActualHeight + 1);
                // Which press runs an action is changed where the rest of
                // the action is changed, and the groups below show the move.
                var press = Find<ComboBox>(editor, "ActionPressComboBox");
                Check("the editor says when the selected action runs", press.IsVisible);
                var list = Find<ListBox>(editor, "ActionsListBox");
                // Single, double and long press are three groups, each with
                // its own heading and its own add row, and an empty one still
                // shows so there is somewhere to put the first action.
                object[] rows = [.. list.Items.Cast<object>()];
                string[] headings = [.. rows.Where(row => row.GetType().Name == "ActionGroupRow")
                    .Select(row => (string)row.GetType().GetProperty("Name")!.GetValue(row)!)];
                Check("the list is one group per press",
                    headings.Length == 3
                    && headings[0] == LocalizationManager.Text("單擊", "Single press")
                    && headings[1] == LocalizationManager.Text("雙擊", "Double press")
                    && headings[2] == LocalizationManager.Text("長按", "Long press"));
                Check("every group can be added to, including an empty one",
                    rows.Count(row => row.GetType().Name == "ActionAddRow") == 3);
                Check("all actions and gesture labels are preserved",
                    rows.Count(row => row.GetType().Name == "ActionListEntry") == 3
                    && key.Actions[1].Press == "double" && key.Actions[2].Press == "long");
                Pump(); list.UpdateLayout();
                int FirstActionRow() => Array.FindIndex([.. list.Items.Cast<object>()],
                    row => row.GetType().Name == "ActionListEntry");
                var firstRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(FirstActionRow());
                Check("the hidden right-click trigger menu is gone from the row",
                    Descendants(firstRow).OfType<Button>().Count(button => button.Tag != null) == 3);
                // Changing the field moves the action into the other group,
                // which is the whole point of the field being there.
                list.SelectedItem = firstRow.DataContext;
                Pump();
                VirtualDeckAction picked = key.Actions.First(entry =>
                    string.IsNullOrEmpty(entry.Press) || entry.Press == "single");
                press.SelectedItem = press.Items.OfType<ComboBoxItem>()
                    .First(item => (string)item.Tag == "long");
                Pump();
                Check("changing the trigger moves the action to that group",
                    picked.Press == "long"
                    && list.Items.Cast<object>().SkipWhile(row =>
                        row.GetType().Name != "ActionGroupRow"
                        || (string)row.GetType().GetProperty("Name")!.GetValue(row)!
                            != LocalizationManager.Text("長按", "Long press"))
                        .Skip(1).First().GetType().Name == "ActionListEntry");
                press.SelectedItem = press.Items.OfType<ComboBoxItem>()
                    .First(item => (string)item.Tag == "single");
                Pump();
                // A heading is not a selection: clicking one must not blank
                // the editor above it.
                var selected = Invoke(editor, "SelectedAction");
                list.SelectedIndex = 0; Pump();
                Check($"a group heading cannot be selected (width {width})",
                    ReferenceEquals(Invoke(editor, "SelectedAction"), selected));
                typeof(VirtualDeckEditor).GetField("_updatingInspector", flags)!.SetValue(editor, true);
                try
                {
                    list.SelectedIndex = 0;
                    Check("refreshing the inspector cannot select a heading or lose its action",
                        ReferenceEquals(Invoke(editor, "SelectedAction"), selected));
                }
                finally { typeof(VirtualDeckEditor).GetField("_updatingInspector", flags)!.SetValue(editor, false); }

                list.SelectedItem = list.Items.Cast<object>()
                    .Where(row => row.GetType().Name == "ActionListEntry").ElementAt(2);
                var actionBeforeRefresh = Invoke(editor, "SelectedAction");
                Invoke(editor, "UpdateInspector"); Pump();
                Check("a background inspector refresh preserves the action being edited",
                    ReferenceEquals(Invoke(editor, "SelectedAction"), actionBeforeRefresh));
                Invoke(editor, "MoveActionUpButton_Click", editor, Event());
                Check($"action order changes the real execution sequence (width {width}: {string.Join("; ", key.Actions.Select(action => action.Press + "=" + action.Value))})", key.Actions[1].Value == "CTRL+3");
                // Dropping onto a row inside the same group reorders within
                // that group, which needs two actions sharing a trigger.
                Pump(); list.UpdateLayout();
                var moved = key.Actions[1];
                moved.Press = VirtualDeckAction.SinglePress;
                Invoke(editor, "RefreshActions", 0); Pump(); list.UpdateLayout();
                object[] singles = [.. list.Items.Cast<object>()
                    .Where(row => row.GetType().Name == "ActionListEntry")
                    .Where(row => string.IsNullOrEmpty(((VirtualDeckAction)row.GetType()
                        .GetProperty("Action", flags)!.GetValue(row)!).Press)
                        || ((VirtualDeckAction)row.GetType().GetProperty("Action", flags)!.GetValue(row)!).Press == "single")];
                Check("two actions really share the single-press group", singles.Length == 2);
                var target = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(singles[0]);
                var drop = (DragEventArgs)typeof(DragEventArgs).GetConstructors(flags).Single().Invoke([new DataObject("ScreenBridge.EditorAction", moved), DragDropKeyStates.None, DragDropEffects.Move, target, new Point(2, 2)]);
                drop.RoutedEvent = DragDrop.DropEvent;
                target.RaiseEvent(drop); Pump();
                Check("drag/drop reorders only this key's actions", ReferenceEquals(key.Actions[0], moved) && drop.Handled);
                // Dragging into another group is how an action changes when
                // it runs, which replaces the right-click menu entirely.
                Pump(); list.UpdateLayout();
                object longHeading = list.Items.Cast<object>().First(row =>
                    row.GetType().Name == "ActionGroupRow"
                    && (string)row.GetType().GetProperty("Name")!.GetValue(row)!
                        == LocalizationManager.Text("長按", "Long press"));
                var longRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(longHeading);
                VirtualDeckAction travelling = key.Actions.First(action =>
                    string.IsNullOrEmpty(action.Press) || action.Press == "single");
                var cross = (DragEventArgs)typeof(DragEventArgs).GetConstructors(flags).Single().Invoke([new DataObject("ScreenBridge.EditorAction", travelling), DragDropKeyStates.None, DragDropEffects.Move, longRow, new Point(2, 2)]);
                cross.RoutedEvent = DragDrop.DropEvent;
                longRow.RaiseEvent(cross); Pump();
                Check("dragging an action into another group changes its trigger",
                    travelling.Press == "long" && cross.Handled);
                // Adding an action the way a person does: press the row, then
                // pick an entry from the menu it opens.
                int before = key.Actions.Count;
                // Each group has its own add row, and what it adds lands on
                // that group's trigger.
                Pump(); list.UpdateLayout();
                object doubleAdd = list.Items.Cast<object>()
                    .Where(row => row.GetType().Name == "ActionAddRow")
                    .First(row => (string)row.GetType().GetProperty("Press", flags)!.GetValue(row)! == "double");
                var addRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(doubleAdd);
                var add = Descendants(addRow).OfType<Button>().First();
                add.RaiseEvent(Event()); Pump();
                Check("the add row opens a menu of what can be added",
                    add.ContextMenu is { IsOpen: true } && add.ContextMenu.Items.Count > 0);
                // A category only earns its place if its contents can be
                // reached: the template has to give a nested item somewhere
                // to put its children.
                var category = add.ContextMenu!.Items.OfType<MenuItem>().First(entry => entry.HasItems);
                category.IsSubmenuOpen = true; Pump();
                Settle(() => category.Template.FindName("PART_Popup", category) is Popup { IsOpen: true, Child: not null });
                Check("a category opens the actions inside it",
                    category.Template.FindName("PART_Popup", category) is Popup { IsOpen: true, Child: FrameworkElement }
                    && category.Items.OfType<MenuItem>().Any());
                category.IsSubmenuOpen = false; Pump();
                var leaf = add.ContextMenu!.Items.OfType<MenuItem>()
                    .SelectMany(category => category.Items.OfType<MenuItem>())
                    .FirstOrDefault(entry => entry.Tag != null);
                Check("the menu offers concrete actions, not only categories", leaf != null);
                ((IInvokeProvider)new MenuItemAutomationPeer(leaf!).GetPattern(PatternInterface.Invoke)!).Invoke();
                Pump();
                Check("picking one adds it to the group it was added from",
                    key.Actions.Count == before + 1
                    && key.Actions.Count(action => action.Press == "double") == 2);
                Save("actions", editor);
                Invoke(editor, "CloseEditorSheet_Click", editor, Event());
                Click(editor, "KeyAppearanceButton");
                Check("size and behaviour retain a new accessible home", Find<Popup>(editor, "KeyAppearancePopup").IsOpen && Find<TextBox>(editor, "ButtonWidthTextBox").IsVisible);
                Find<TextBox>(editor, "ButtonWidthTextBox").Text = "2";
                Find<TextBox>(editor, "ButtonHeightTextBox").Text = "1";
                Invoke(editor, "ApplyButtonDimensions"); Pump();
                Check("manual spans remain editable without presets", key.ColumnSpan == 2 && key.RowSpan == 1);
                SavePopup("appearance", Find<Popup>(editor, "KeyAppearancePopup"));
                Click(editor, "KeyIconButton");
                Check("icon selection uses a searchable wall, not a dropdown", Find<Popup>(editor, "KeyIconPopup").IsOpen && editor.FindName("IconComboBox") == null);
                var icons = Find<ListBox>(editor, "IconChoicesListBox");
                SavePopup("icons-all", Find<Popup>(editor, "KeyIconPopup"));
                Find<TextBox>(editor, "IconSearchTextBox").Text = "folder"; Pump();
                Check("icon search filters actual choices", icons.Items.OfType<ListBoxItem>().Any(i => i.Visibility == Visibility.Collapsed) && icons.Items.OfType<ListBoxItem>().Any(i => i.Visibility == Visibility.Visible));
                Check("icon search keeps only the heading of the group it found", icons.Items.OfType<ListBoxItem>().Count(i => i.Tag is not string && i.Visibility == Visibility.Visible) == 1);
                icons.SelectedItem = icons.Items.OfType<ListBoxItem>().Single(i => Equals(i.Tag, "folder")); Pump();
                Check("choosing an icon does not reset the key size", key.Icon == "folder" && key.ColumnSpan == 2);
                SavePopup("icons", Find<Popup>(editor, "KeyIconPopup"));
                Escape(Find<Popup>(editor, "KeyIconPopup"));
                Check("Escape dismisses the icon popover and returns keyboard focus", !Find<Popup>(editor, "KeyIconPopup").IsOpen && Find<Button>(editor, "KeyIconButton").IsKeyboardFocused);
                Click(editor, "KeyColorButton");
                var picker = Find<EditorColorPicker>(editor, "KeyColorPicker");
                picker.UpdateColor(0x8044CC);
                Invoke(editor, "KeyPicker_ColorChanged", picker, EventArgs.Empty); Pump();
                Check("the shared picker updates the key's normal colour", key.Color == "#8044CC");
                Invoke(editor, "SetColorTarget", true);
                picker.UpdateColor(0x44CC88);
                Invoke(editor, "KeyPicker_ColorChanged", picker, EventArgs.Empty); Pump();
                Check("active and normal colours are independent", key.ActiveColor == "#44CC88" && key.Color == "#8044CC");
                Invoke(editor, "ResetActiveColor_Click", editor, Event());
                Check("active colour can return to inheriting the normal colour", key.ActiveColor.Length == 0 && picker.SelectedColor == 0x8044CC);
                var hex = AuditChildren(picker).OfType<TextBox>().Single();
                hex.Focus(); hex.Text = "#aabbcc"; hex.SelectionStart = 4; picker.UpdateColor(0xAABBCC);
                Check("typing a valid hex colour keeps the caret and the exact colour", hex.SelectionStart == 4 && picker.SelectedColor == 0xAABBCC);
                SavePopup("colour", Find<Popup>(editor, "KeyColorPopup"));
                Invoke(editor, "CloseKeyPopovers");
                Invoke(editor, "DuplicateKey_Click", editor, Event()); Pump();
                VirtualDeckButton copy = current.Buttons.Single(k => k.Id != key.Id);
                Check("duplicate preserves title, appearance, spans, order and triggers", copy.Title == key.Title && copy.Icon == key.Icon && copy.Color == key.Color && copy.ColumnSpan == key.ColumnSpan && JsonSerializer.Serialize(copy.Actions) == JsonSerializer.Serialize(key.Actions));
                Check("duplicate actions do not share mutable references", !ReferenceEquals(copy.Actions[0], key.Actions[0]) && !ReferenceEquals(copy.Actions[0].Settings, key.Actions[0].Settings));
                Invoke(editor, "DeleteButton_Click", editor, Event()); Pump();
                Check("delete removes only the selected duplicate", current.Buttons.Count == 1 && ReferenceEquals(current.Buttons[0], key));
                Select(key);
                var sound = new VirtualDeckAsset { Id = "sound", Mime = "audio/wav", Path = "fixture.wav", DisplayName = "Fixture" };
                Field<VirtualDeckLayout>(editor, "_layout").Assets.Add(sound);
                Invoke(editor, "SelectSound", sound); Pump();
                Check("sound entries have their own sheet instead of sharing a hidden right rail", Find<Grid>(editor, "SoundEntryOverlay").IsVisible && !Find<ScrollViewer>(editor, "KeyInspectorScroll").IsVisible);
                var libraryPreview = (SoundboardPlaybackRequest)Invoke(editor, "SoundPreviewRequest", false)!;
                Check("library preview keeps its own file and original level", libraryPreview.FilePath == sound.Path && libraryPreview.Volume == 1);
                Invoke(editor, "CloseEditorSheet_Click", editor, Event()); Click(editor, "KeyActionsButton");
                Check("returning from sound settings restores the complete action editor", Find<ScrollViewer>(editor, "KeyInspectorScroll").IsVisible);
                key.Actions = [new() { Type = "soundboard", Value = "play", Settings = new()
                    { ["file"] = "key-fixture.wav", ["volume"] = "175" } }];
                Select(key);
                Invoke(editor, "CloseEditorSheet_Click", editor, Event()); Click(editor, "KeyActionsButton");
                var soundVolume = Find<Slider>(editor, "SoundboardVolumeSlider");
                Check("saved sound volume above 100 percent remains visible", soundVolume.Value == 175
                    && Find<TextBox>(editor, "SoundboardVolumeText").Text == "175");
                var keyPreview = (SoundboardPlaybackRequest)Invoke(editor, "SoundPreviewRequest", true)!;
                Check("key preview uses the selected key's file and volume",
                    keyPreview.FilePath == "key-fixture.wav" && keyPreview.Volume == 1.75f);
                Check("a closed library entry cannot accidentally preview the selected key", Invoke(editor, "SoundPreviewRequest", false) is null);
                soundVolume.Value = 200; Pump();
                Check("the maximum sound volume is saved to the real action", key.Actions[0].Settings["volume"] == "200");
                Select(key);
                Check("reselecting a sound key preserves 200 percent", soundVolume.Value == 200);
                var maximumPreview = (SoundboardPlaybackRequest)Invoke(editor, "SoundPreviewRequest", true)!;
                Check("key preview preserves the full 200 percent level", maximumPreview.Volume == 2);
                Check("volume exposes its full range and accessible label",
                    Find<TextBlock>(editor, "SoundboardVolumeMinimumText").Text == "0%"
                    && Find<TextBlock>(editor, "SoundboardVolumeMaximumText").Text == "200%"
                    && ReferenceEquals(AutomationProperties.GetLabeledBy(soundVolume), Find<TextBlock>(editor, "SoundboardVolumeLabel")));
                Find<TextBlock>(editor, "SoundboardVolumeMaximumText").BringIntoView(); Pump(); Save("sound-volume", editor);
                soundVolume.Value = 0; Pump();
                Check("zero volume also mutes the key preview", ((SoundboardPlaybackRequest)Invoke(editor, "SoundPreviewRequest", true)!).Volume == 0);
                var volumeInput = Find<TextBox>(editor, "SoundboardVolumeText");
                volumeInput.Text = "100"; Invoke(editor, "CommitSoundboardVolume"); Pump();
                Check("typing the original volume saves 100 percent", soundVolume.Value == 100 && key.Actions[0].Settings["volume"] == "100");
                volumeInput.Text = "999"; Invoke(editor, "CommitSoundboardVolume"); Pump();
                Check("typed volume cannot exceed the slider maximum", soundVolume.Value == 200 && volumeInput.Text == "200");
                volumeInput.Text = "NaN"; Invoke(editor, "CommitSoundboardVolume"); Pump();
                Check("invalid typed volume preserves the last valid setting", soundVolume.Value == 200 && volumeInput.Text == "200");
                volumeInput.Text = "125";
                volumeInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, System.Windows.Input.Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent }); Pump();
                Check("Enter commits the typed percentage to the real action", soundVolume.Value == 125 && key.Actions[0].Settings["volume"] == "125");
                volumeInput.Text = "150";
                volumeInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, System.Windows.Input.Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent }); Pump();
                Check("Escape discards an uncommitted percentage", soundVolume.Value == 125 && volumeInput.Text == "125");
                volumeInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, System.Windows.Input.Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent }); Pump();
                Check("Escape still closes the sheet once the percentage is restored", !Find<Grid>(editor, "KeyActionsOverlay").IsVisible);
                Click(editor, "KeyActionsButton");
                key.Actions[0].Settings["file"] = "";
                key.Actions[0].Settings["sound"] = VirtualDeckAsset.ReferenceFor(sound.Id);
                Check("key preview can resolve a referenced library sound", ((SoundboardPlaybackRequest)Invoke(editor, "SoundPreviewRequest", true)!).FilePath == sound.Path);
                key.Actions[0].Settings["volume"] = "NaN";
                Invoke(editor, "UpdateInspector");
                Check("a non-finite sound volume restores the default", soundVolume.Value == 100);
                Invoke(editor, "CloseEditorSheet_Click", editor, Event());
                Click(editor, "DeckSettingsButton");
                var audioPanel = Find<StackPanel>(editor, "DeckAudioSettingsPanel");
                audioPanel.BringIntoView(); Pump();
                var masterSlider = Find<Slider>(editor, "DeckAudioMasterVolumeSlider");
                var masterInput = Find<TextBox>(editor, "DeckAudioMasterVolumeText");
                Check("master volume has its own accessible 0 to 100 percent control", masterSlider.Minimum == 0 && masterSlider.Maximum == 100
                    && masterSlider.Value == 100 && ReferenceEquals(AutomationProperties.GetLabeledBy(masterSlider), Find<TextBlock>(editor, "DeckAudioMasterVolumeLabel")));
                string keyVolumeBeforeMaster = key.Actions[0].Settings["volume"];
                masterSlider.Value = 0; WaitMaster(0);
                Check("master mute preserves each key's own saved volume", key.Actions[0].Settings["volume"] == keyVolumeBeforeMaster);
                masterInput.Text = "75";
                masterInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, System.Windows.Input.Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent }); WaitMaster(75);
                Check("typing a master percentage updates the slider and saved setting", masterSlider.Value == 75 && masterInput.Text == "75");
                masterInput.Text = "150"; Invoke(editor, "CommitMasterVolume"); WaitMaster(100);
                Check("master input is bounded independently from the 200 percent key range", masterInput.Text == "100" && soundVolume.Maximum == 200);
                masterInput.Text = "80";
                masterInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, System.Windows.Input.Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent }); Pump();
                Check("Escape reverts master typing without closing its settings", masterInput.Text == "100" && Find<Grid>(editor, "DeckSettingsOverlay").IsVisible);
                masterSlider.Value = 80; masterSlider.Value = 20; masterSlider.Value = 50; WaitMaster(50);
                Check("rapid master changes save the final percentage", SoundboardDeviceStore.Load().MasterVolume == 50);
                var revision = typeof(VirtualDeckEditor).GetField("_deckAudioRevision", flags)!;
                revision.SetValue(editor, (int)revision.GetValue(editor)! + 1);
                Invoke(editor, "ShowDeckAudioStatus", LocalizationManager.Text("已就緒", "Ready"), null, "Microphone (fifine Microphone)");
                Pump();
                Check("ready state avoids repeating the microphone name", Find<TextBlock>(editor, "DeckAudioStatusText").Text == LocalizationManager.Text("已就緒", "Ready")
                    && audioPanel.Children.OfType<TextBlock>().Count() == 1);
                Save("audio-settings", editor);
                SaveRegion("audio-panel", audioPanel, editor);
                Invoke(editor, "ShowDeckAudioStatus", LocalizationManager.Text("未就緒", "Unavailable"),
                    LocalizationManager.Text("請連接麥克風，或使用安裝程式修復。", "Connect your microphone or repair ScreenBridge."), "Fixture: disconnected microphone");
                audioPanel.BringIntoView(); Pump();
                Check("failure keeps recovery guidance visible", Find<TextBlock>(editor, "DeckAudioHintText").Text.Contains(LocalizationManager.Text("修復", "repair"), StringComparison.Ordinal));
                SaveRegion("audio-panel-unavailable", audioPanel, editor);
                Invoke(editor, "ShowDeckAudioStatus", LocalizationManager.Text("已就緒", "Ready"), null, null);
                Check("ready state restores the localized hint after a failure", Find<TextBlock>(editor, "DeckAudioHintText").Text == (string)editor.FindResource("Audio.OriginalMicrophoneHint"));
                masterSlider.Value = 100; WaitMaster(100);
                Click(editor, "CloseDeckSettingsButton"); Click(editor, "KeyActionsButton");
                key.Actions = [new() { Type = "spotify", Value = "play", Settings = new() { ["uri"] = "spotify:playlist:focus", ["targetName"] = "Focus", ["targetNameUri"] = "spotify:playlist:focus" } }];
                Invoke(editor, "UpdateInspector");
                typeof(VirtualDeckEditor).GetField("_spotifyLibrary", flags)!.SetValue(editor, new SpotifyClient.SpotifyPlaylist[]
                    { new("Morning", "spotify:playlist:morning", "", "playlist", 12, ""), new("Focus", "spotify:playlist:focus", "", "playlist", 20, "") });
                Invoke(editor, "ShowInlineSpotifyPicker", key.Actions[0]); Pump();
                var playlists = Find<ListBox>(editor, "SpotifyInlineList");
                Check("inline picker restores the configured playlist rather than the first row", playlists.SelectedItem is VirtualDeckPlaylistWindow.Row row && row.Name == "Focus");
                Find<TextBox>(editor, "SpotifyInlineSearch").Text = "Morning"; Pump();
                Check("filtering never auto-selects the first playlist", playlists.SelectedItem == null && playlists.Items.Count == 1);
                Find<TextBox>(editor, "SpotifyInlineSearch").Clear(); Pump();
                Check("clearing search restores the saved choice", playlists.SelectedItem is VirtualDeckPlaylistWindow.Row restored && restored.Name == "Focus");
                Save("playlist-inline", editor);
                playlists.SelectedIndex = 0; Pump();
                Check("choosing a playlist stores its URI and name and closes the inline list", key.Actions[0].Settings["uri"] == "spotify:playlist:morning" && key.Actions[0].Settings["targetName"] == "Morning" && !Find<Border>(editor, "SpotifyInlinePicker").IsVisible);
                Check("editing does not mutate the caller's saved layout", JsonSerializer.Serialize(source) == original);
                // The family is a fallback list (Segoe UI for Latin, then the
                // bundled Noto Sans TC); Chinese is drawn by the first family
                // that has the glyph, so that one must be the bundled font.
                Uri? cjkFont = editor.FontFamily.Source.Split(',')
                    .Select(name => new Typeface(new FontFamily(editor.FontFamily.BaseUri ?? new Uri("pack://application:,,,/"), name.Trim()),
                        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal))
                    .Select(face => face.TryGetGlyphTypeface(out var glyphs) && glyphs.CharacterToGlyphMap.ContainsKey('中') ? glyphs.FontUri : null)
                    .FirstOrDefault(uri => uri != null);
                Check("Chinese typography resolves to a bundled resource", cjkFont?.ToString().Contains("ScreenBridge.App", StringComparison.OrdinalIgnoreCase) == true);

                void Select(VirtualDeckButton button)
                {
                    typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, button);
                    Invoke(editor, "UpdateInspector"); Invoke(editor, "RenderDeck"); Pump();
                }
                void WaitMaster(int percent)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(3);
                    while ((masterWrites.Count == 0 || masterWrites[^1] != percent) && DateTime.UtcNow < deadline)
                    { Pump(); Thread.Sleep(10); }
                    Check("master write completes with " + percent + " percent", masterWrites.Count > 0 && masterWrites[^1] == percent
                        && SoundboardDeviceStore.Load().MasterVolume == percent);
                }
            }
            finally { editor.Close(); Pump(); }
        }

        var media = new MediaLayoutEditor(new MediaLibraryStore(), new MediaLayout { Widgets = [new MediaWidget { Id = "ring", Kind = "dual-ring", Metric = "gpu.usage", SecondaryMetric = "cpu.usage", Title = "GPU", SecondaryTitle = "CPU", Width = .7, Height = .7 }] }, 1080, 2400,
            new VirtualDeckStorage(Path.Combine(output, "media-store"))) { Left = -4000, Top = -4000, ShowInTaskbar = false };
        try
        {
            media.Show(); Pump();
            Check("Media Panel retains its approved real window size", media.ActualWidth == 1080 && media.ActualHeight == 660);
            Check("Media Panel has no right column and no destructive advanced mode", Find<Grid>(media, "EditorWorkspace").ColumnDefinitions.Count == 2 && media.FindName("AdvancedButton") == null && typeof(MediaLayoutEditor).GetField("_advanced", flags) == null);
            var widgets = Field<List<MediaWidget>>(media, "_widgets");
            Invoke(media, "SelectOnlyWidget", widgets[0]); Invoke(media, "Render");
            // The strip carries the selection's own settings the way the deck's
            // key strip does: the fields you always reach for are on it, the
            // rest are named links beside them, and nothing opens first.
            Settle(() => Find<StackPanel>(media, "WidgetStripFields").Children.Count > 0);
            var stripFields = Find<StackPanel>(media, "WidgetStripFields");
            var stripLinks = Find<StackPanel>(media, "WidgetStripLinks");
            Check("selected widget settings are on the strip with nothing to open",
                media.FindName("LayerDisplayButton") == null && media.FindName("LayerDisplayPopup") == null
                && Find<Border>(media, "LayerTools").IsVisible
                && stripFields.Children.Count > 0 && stripLinks.Children.Count > 0
                && !Find<Popup>(media, "WidgetSectionPopup").IsOpen);
            // One line, like the deck's: the strip is never taller than the
            // row of controls standing in it.
            Check("the strip stays a single line", Find<Border>(media, "LayerTools").ActualHeight < 64);
            var appearance = stripLinks.Children.OfType<Button>().First(button =>
                (string)button.Content == LocalizationManager.Text("外觀", "Appearance"));
            appearance.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("a named link opens that group and nothing else",
                Find<Popup>(media, "WidgetSectionPopup").IsOpen
                && ReferenceEquals(Find<Popup>(media, "WidgetSectionPopup").PlacementTarget, appearance)
                && Find<ContentControl>(media, "WidgetSectionBody").Content is StackPanel body && body.Children.Count > 0);
            SavePopup("media-display", Find<Popup>(media, "WidgetSectionPopup"));
            Find<Popup>(media, "WidgetSectionPopup").IsOpen = false; Pump();
            // Settings and the selection strip take turns in the same place
            // under the device, and a click on the bench puts the selection
            // down so settings comes back.
            Check("the strip stands where panel settings does, one at a time",
                Find<Border>(media, "LayerTools").IsVisible
                && !Find<Button>(media, "PanelSettingsButton").IsVisible);
            Invoke(media, "Stage_MouseLeftButtonDown", media,
                new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            Pump();
            Check("a click on the bench puts the selection down",
                Field<string?>(media, "_selectedWidgetId") == null
                && !Find<Border>(media, "LayerTools").IsVisible
                && Find<Button>(media, "PanelSettingsButton").IsVisible);
            Invoke(media, "SelectOnlyWidget", widgets[0]); Invoke(media, "Render"); Pump();
            // The canvas carries no zoom readout at rest; Ctrl+wheel zooms and
            // the one quiet link puts it back, exactly as the deck does.
            Check("the canvas has no permanent zoom pill",
                media.FindName("CanvasInfo") == null && media.FindName("ZoomValueButton") == null
                && !Find<Button>(media, "ZoomResetButton").IsVisible);
            Invoke(media, "SetCanvasZoom", 1.5); Pump();
            Check("zooming reveals the reset link and its reading",
                Find<Button>(media, "ZoomResetButton").IsVisible
                && (string)Find<Button>(media, "ZoomResetButton").Content == "150%");
            Invoke(media, "ZoomFit_Click", media, Event()); Pump();
            Check("the reset link puts the view back and stands down",
                !Find<Button>(media, "ZoomResetButton").IsVisible);
            Save("media-portrait", media);
            // The Background/Elements pair is gone: it only decided whether
            // the fit controls appeared in the middle of the bottom bar, and
            // with no background layer that made it look like a dead switch.
            // Selecting a cover layer does the same job on its own.
            Check("the background and element mode buttons are gone",
                media.FindName("BackgroundModeButton") == null && media.FindName("ForegroundModeButton") == null);
            Click(media, "PanelSettingsButton");
            Check("opening panel settings never discards widgets", widgets.Count == 1 && widgets[0].Id == "ring");
            // What is in the layout is not a setting of the panel: the stack
            // lives in the rail, where it stays readable while you work, and
            // the card keeps only the shape and the colour.
            Check("panel settings hold the panel's own shape and colour",
                Find<Grid>(media, "PanelSettingsOverlay").IsVisible
                && Find<Button>(media, "PortraitButton").IsVisible
                && Find<TextBox>(media, "PanelBackgroundHexTextBox").IsVisible);
            Check("the layer list is in the rail, not inside panel settings",
                Find<Expander>(media, "LayerCategory").IsVisible
                && IsInside(Find<StackPanel>(media, "LayerListPanel"), Find<Border>(media, "LibraryContent"))
                && !IsInside(Find<StackPanel>(media, "LayerListPanel"), Find<Grid>(media, "PanelSettingsOverlay")));
            var background = Find<EditorColorPicker>(media, "PanelBackgroundPicker");
            background.UpdateColor(0x26304A); Invoke(media, "PanelBackground_Changed", background, EventArgs.Empty);
            MediaLayout current = (MediaLayout)Invoke(media, "Current")!;
            Check("panel colour persists in the composition model", current.Normalized().BackgroundColor == "#26304A");
            Check("editor paints the exact stored panel colour", Find<Border>(media, "CanvasFrame").Background is SolidColorBrush color && color.Color == Color.FromRgb(0x26, 0x30, 0x4A));
            Click(media, "LandscapeButton");
            Check("orientation changes do not alter widget contents or lose the background", ((MediaLayout)Invoke(media, "Current")!).Orientation == "landscape" && widgets[0].Id == "ring" && ((MediaLayout)Invoke(media, "Current")!).BackgroundColor == "#26304A");
            Save("media-settings", media);
            Invoke(media, "ClosePanelSettings_Click", media, Event());
            // A real PNG fixture is read directly; this does not import into the user's library.
            string image = Path.Combine(output, "sample.png");
            SaveAuditBitmap(image, CaptureAuditElement(new Border { Width = 100, Height = 100, Background = Brushes.DarkOrange }, 100, 100));
            var asset = new MediaLibraryItem(image);
            Field<Dictionary<string, MediaLibraryItem>>(media, "_assets")[image] = asset;
            Invoke(media, "AddLayer", asset, .5, .5); Pump();
            // A picture arrives as an ordinary layer and is promoted from the
            // strip. That used to need the Background mode button first, which
            // is now gone: one way in is enough.
            Settle(() => Find<Button>(media, "CoverButton").IsVisible);
            Click(media, "CoverButton"); Pump();
            Check("adding a background preserves existing widgets", widgets.Count == 1 && ((IList)Field<object>(media, "_layers")).Count == 1 && ((MediaLayout)Invoke(media, "Current")!).Layers[0].Cover);
            Invoke(media, "AddLayer", asset, .5, .5); Pump();
            Check("replacing the explicit background does not stack backgrounds or remove widgets", widgets.Count == 1 && ((MediaLayout)Invoke(media, "Current")!).Layers.Count == 1);
            // Dropping onto a selected background replaces it; let go of it
            // first and the same drop becomes a layer of its own.
            Invoke(media, "SelectOnly", new object?[] { null }); Pump();
            Invoke(media, "AddLayer", asset, .3, .4); Pump();
            current = (MediaLayout)Invoke(media, "Current")!;
            Check("adding a media element creates a movable independent layer", current.Layers.Count == 2 && !current.Layers[1].Cover && current.Widgets.Count == 1);
            // Clearing acts on the background you have hold of, which the
            // Background button used to select on the way past.
            object cover = ((IList)Field<object>(media, "_layers")).Cast<object>()
                .First(layer => (bool)layer.GetType()
                    .GetProperty("Cover", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                    .GetValue(layer)!);
            Invoke(media, "SelectOnly", cover); Pump();
            Invoke(media, "ClearBackground_Click", media, Event()); Pump();
            current = (MediaLayout)Invoke(media, "Current")!;
            Check("clear background deletes only the explicit background", current.Layers.Count == 1 && !current.Layers[0].Cover && current.Widgets.Count == 1);
            var dataType = typeof(MediaLayoutStore).GetNestedType("LayoutData", BindingFlags.NonPublic)!;
            object savedData = dataType.GetMethod("From", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [new SavedMediaLayout(Guid.NewGuid().ToString("N"), "Colour test", current)])!;
            object restoredData = JsonSerializer.Deserialize(JsonSerializer.Serialize(savedData, dataType), dataType)!;
            var savedLayout = (SavedMediaLayout)dataType.GetMethod("ToSaved", flags)!.Invoke(restoredData, null)!;
            Check("saved-layout JSON roundtrip retains background, layers and widgets", savedLayout.Layout.BackgroundColor == current.BackgroundColor && savedLayout.Layout.Layers.Count == 1 && savedLayout.Layout.Widgets.Count == 1);
            object preferenceData = typeof(MediaPanelSettingsStore).GetMethod("ToData", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [new MediaPanelPreference { Id = Guid.NewGuid().ToString("N"), Name = "Test", Layout = current }])!;
            var dataArray = Array.CreateInstance(preferenceData.GetType(), 1);
            dataArray.SetValue(JsonSerializer.Deserialize(JsonSerializer.Serialize(preferenceData, preferenceData.GetType()), preferenceData.GetType()), 0);
            var preferences = (IReadOnlyList<MediaPanelPreference>)typeof(MediaPanelSettingsStore).GetMethod("NormalizeData", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [dataArray])!;
            Check("device-preference JSON retains the chosen background", preferences[0].Layout.BackgroundColor == current.BackgroundColor);
            string session = Path.Combine(output, "host-layout.json");
            File.WriteAllText(session, JsonSerializer.Serialize(current.ToSessionData()));
            var hostLayoutType = Assembly.Load("ScreenBridge.Host").GetType("ScreenBridge.Host.MediaLayoutFile")!;
            object hostLayout = hostLayoutType.GetMethod("Load", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [session])!;
            Check("production Host reads the exact session JSON and colour", (string)hostLayoutType.GetProperty("BackgroundColor", flags)!.GetValue(hostLayout)! == current.BackgroundColor);
            Check("empty and legacy layouts default to black without data loss", new MediaLayout().Normalized().BackgroundColor == "#000000");
            Save("media-canvas", media);
        }
        finally { media.Close(); }
        File.WriteAllLines(Path.Combine(output, "result.txt"), checks);
        Console.WriteLine($"Scheme-three interactions: {checks.Count} checks passed. Native WPF, isolated edit data; no playback or device commands sent.");

        static T Find<T>(Window window, string name) where T : class => (T)window.FindName(name);
        static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, flags)!.GetValue(owner)!;
        static object? Invoke(object owner, string method, params object?[] args) => owner.GetType().GetMethods(flags).Single(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(owner, args);
        static RoutedEventArgs Event() => new(Button.ClickEvent);
        static void Click(Window window, string name) { Find<Button>(window, name).RaiseEvent(Event()); Pump(); }
        // A transparent popup is its own window: its child is laid out on a
        // later pass than the click that opened it, and how much later moved
        // when this process stopped using the GPU.
        static void Settle(Func<bool> ready)
        {
            for (int attempt = 0; attempt < 40 && !ready(); attempt++) Pump();
        }
        static void Escape(Popup popup)
        {
            var child = (FrameworkElement)popup.Child;
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(child), 0, System.Windows.Input.Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            child.RaiseEvent(args); Pump();
        }
        static Rect Bounds(FrameworkElement element, UIElement parent) => new(element.TranslatePoint(new Point(), parent), element.RenderSize);
        void Check(string label, bool passed) { if (!passed) throw new InvalidOperationException(label); checks.Add("PASS " + label); }
        void Save(string name, Window window) => SaveAuditBitmap(Path.Combine(output, name + "-" + (int)window.ActualWidth + ".png"), CaptureAuditElement(window, (int)window.ActualWidth, (int)window.ActualHeight));
        void SaveRegion(string name, FrameworkElement element, Window window)
        {
            Rect rect = Bounds(element, window);
            Check(name + " is visible within the real window", rect.Left >= 0 && rect.Top >= 0 && rect.Right <= window.ActualWidth && rect.Bottom <= window.ActualHeight);
            var screenshot = CaptureAuditElement(window, (int)window.ActualWidth, (int)window.ActualHeight);
            var crop = new Int32Rect((int)Math.Floor(rect.Left), (int)Math.Floor(rect.Top), (int)Math.Ceiling(rect.Width), (int)Math.Ceiling(rect.Height));
            SaveAuditBitmap(Path.Combine(output, $"{name}-{(int)window.ActualWidth}.png"), new CroppedBitmap(screenshot, crop));
        }
        static bool IsInside(DependencyObject node, DependencyObject ancestor)
        {
            for (DependencyObject? step = node; step != null; step = VisualTreeHelper.GetParent(step))
                if (ReferenceEquals(step, ancestor)) return true;
            return false;
        }

        void SavePopup(string name, Popup popup)
        {
            Pump(); var child = (FrameworkElement)popup.Child;
            SaveAuditBitmap(Path.Combine(output, name + ".png"), CaptureAuditElement(child, (int)Math.Ceiling(child.ActualWidth), (int)Math.Ceiling(child.ActualHeight)));
        }
    }
}
