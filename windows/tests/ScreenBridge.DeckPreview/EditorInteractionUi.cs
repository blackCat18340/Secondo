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
using ScreenBridge.App;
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
        foreach (int width in new[] { 1120, 1380 })
        {
            var editor = new VirtualDeckEditor(source, "Desktop", 1920, 1080, new VirtualDeckStorage(Path.Combine(output, "store-" + width)))
                { Width = width, Height = width == 1120 ? 700 : 840, Left = -4000, Top = -4000, ShowInTaskbar = false,
                    SpotifyPreviewCoverReader = (_, _) => Task.FromResult("") };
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
                // The deck scales and the strip does not, so the one has to
                // be centred on how the other is drawn, not how it was laid
                // out: at any zoom but one those are different numbers.
                var frame = Find<Border>(editor, "DevicePreviewFrame");
                void CheckStripCentre(double zoom, string at)
                {
                    typeof(VirtualDeckEditor).GetField("_zoom", flags)!.SetValue(editor, zoom);
                    Invoke(editor, "EnsureCanvasTransforms");
                    var scale = (ScaleTransform)frame.LayoutTransform;
                    scale.ScaleX = scale.ScaleY = zoom;
                    // Let the workbench finish laying the deck out at its new
                    // size before asking where to put the strip.
                    editor.UpdateLayout(); Pump(); editor.UpdateLayout(); Pump();
                    Invoke(editor, "PositionKeyStrip"); Pump(); editor.UpdateLayout(); Pump();
                    // Under a layout transform an element's RenderSize is the
                    // size it was laid out at, while its translated position
                    // is where it is drawn; the drawn width is the product.
                    double deckLeft = frame.TranslatePoint(new Point(), viewport).X;
                    double deckMiddle = deckLeft + frame.ActualWidth * zoom / 2;
                    Rect bar = Bounds(strip, viewport);
                    Check($"the strip stays centred on the deck at {at}",
                        Math.Abs((bar.Left + bar.Right) / 2 - deckMiddle) < 2);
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
                Check("the old press dropdown was removed", editor.FindName("ActionPressComboBox") == null);
                var list = Find<ListBox>(editor, "ActionsListBox");
                Check("all actions and gesture labels are preserved", list.Items.Count == 3 && key.Actions[1].Press == "double" && key.Actions[2].Press == "long");
                list.SelectedIndex = 2;
                Invoke(editor, "MoveActionUpButton_Click", editor, Event());
                Check("action order changes the real execution sequence", key.Actions[1].Value == "CTRL+3");
                Pump(); list.UpdateLayout();
                var target = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                var moved = key.Actions[1];
                var drop = (DragEventArgs)typeof(DragEventArgs).GetConstructors(flags).Single().Invoke([new DataObject("ScreenBridge.EditorAction", moved), DragDropKeyStates.None, DragDropEffects.Move, target, new Point(2, 2)]);
                drop.RoutedEvent = DragDrop.DropEvent;
                target.RaiseEvent(drop); Pump();
                Check("drag/drop reorders only this key's actions", ReferenceEquals(key.Actions[0], moved) && drop.Handled);
                // Adding an action the way a person does: press the row, then
                // pick an entry from the menu it opens.
                int before = key.Actions.Count;
                var add = Find<Button>(editor, "ActionButtonsRow");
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
                Check("picking one adds it to this key",
                    key.Actions.Count == before + 1
                    && Find<ListBox>(editor, "ActionsListBox").Items.Count == before + 1);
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
                Find<TextBox>(editor, "IconSearchTextBox").Text = "folder"; Pump();
                Check("icon search filters actual choices", icons.Items.OfType<ListBoxItem>().Any(i => i.Visibility == Visibility.Collapsed) && icons.Items.OfType<ListBoxItem>().Any(i => i.Visibility == Visibility.Visible));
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
                Invoke(editor, "CloseEditorSheet_Click", editor, Event()); Click(editor, "KeyActionsButton");
                Check("returning from sound settings restores the complete action editor", Find<ScrollViewer>(editor, "KeyInspectorScroll").IsVisible);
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
                var typeface = new Typeface(editor.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                Check("Chinese typography resolves to a bundled resource", typeface.TryGetGlyphTypeface(out var glyphs) && glyphs.FontUri.ToString().Contains("ScreenBridge.App", StringComparison.OrdinalIgnoreCase));

                void Select(VirtualDeckButton button)
                {
                    typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, button);
                    Invoke(editor, "UpdateInspector"); Invoke(editor, "RenderDeck"); Pump();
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
            // Display only works on a selected layer, and the toolbar learns
            // there is one on a later pass than the selection itself. Clicking
            // before that pass opened the popover and the pass then shut it.
            Settle(() => Find<Button>(media, "LayerDisplayButton").IsEnabled);
            Click(media, "LayerDisplayButton");
            Settle(() => Find<Popup>(media, "LayerDisplayPopup").IsOpen && Find<Border>(media, "WidgetPropertiesHost").IsVisible);
            Check("selected widget settings appear in the Display popover", Find<Popup>(media, "LayerDisplayPopup").IsOpen && Find<Border>(media, "WidgetPropertiesHost").IsVisible);
            SavePopup("media-display", Find<Popup>(media, "LayerDisplayPopup"));
            Escape(Find<Popup>(media, "LayerDisplayPopup"));
            Check("Escape dismisses Display and restores its anchor focus", !Find<Popup>(media, "LayerDisplayPopup").IsOpen && Find<Button>(media, "LayerDisplayButton").IsKeyboardFocused);
            Save("media-portrait", media);
            Click(media, "BackgroundModeButton"); Click(media, "ForegroundModeButton");
            Check("changing background/element context never discards widgets", widgets.Count == 1 && widgets[0].Id == "ring");
            Click(media, "PanelSettingsButton");
            Check("panel settings contain orientation and layer management", Find<Grid>(media, "PanelSettingsOverlay").IsVisible && Find<Button>(media, "PortraitButton").IsVisible && Find<StackPanel>(media, "LayerListPanel").IsVisible);
            var background = Find<EditorColorPicker>(media, "PanelBackgroundPicker");
            background.UpdateColor(0x26304A); Invoke(media, "PanelBackground_Changed", background, EventArgs.Empty);
            MediaLayout current = (MediaLayout)Invoke(media, "Current")!;
            Check("panel colour persists in the composition model", current.Normalized().BackgroundColor == "#26304A");
            Check("editor paints the exact stored panel colour", Find<Border>(media, "CanvasFrame").Background is SolidColorBrush color && color.Color == Color.FromRgb(0x26, 0x30, 0x4A));
            Click(media, "LandscapeButton");
            Check("orientation changes do not alter widget contents or lose the background", ((MediaLayout)Invoke(media, "Current")!).Orientation == "landscape" && widgets[0].Id == "ring" && ((MediaLayout)Invoke(media, "Current")!).BackgroundColor == "#26304A");
            Save("media-settings", media);
            Invoke(media, "ClosePanelSettings_Click", media, Event());
            Click(media, "BackgroundModeButton");
            // A real PNG fixture is read directly; this does not import into the user's library.
            string image = Path.Combine(output, "sample.png");
            SaveAuditBitmap(image, CaptureAuditElement(new Border { Width = 100, Height = 100, Background = Brushes.DarkOrange }, 100, 100));
            var asset = new MediaLibraryItem(image);
            Field<Dictionary<string, MediaLibraryItem>>(media, "_assets")[image] = asset;
            Invoke(media, "AddLayer", asset, .5, .5); Pump();
            Check("adding a background preserves existing widgets", widgets.Count == 1 && ((IList)Field<object>(media, "_layers")).Count == 1 && ((MediaLayout)Invoke(media, "Current")!).Layers[0].Cover);
            Invoke(media, "AddLayer", asset, .5, .5); Pump();
            Check("replacing the explicit background does not stack backgrounds or remove widgets", widgets.Count == 1 && ((MediaLayout)Invoke(media, "Current")!).Layers.Count == 1);
            Click(media, "ForegroundModeButton"); Invoke(media, "AddLayer", asset, .3, .4); Pump();
            current = (MediaLayout)Invoke(media, "Current")!;
            Check("adding a media element creates a movable independent layer", current.Layers.Count == 2 && !current.Layers[1].Cover && current.Widgets.Count == 1);
            Click(media, "BackgroundModeButton"); Invoke(media, "ClearBackground_Click", media, Event()); Pump();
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
        void SavePopup(string name, Popup popup)
        {
            Pump(); var child = (FrameworkElement)popup.Child;
            SaveAuditBitmap(Path.Combine(output, name + ".png"), CaptureAuditElement(child, (int)Math.Ceiling(child.ActualWidth), (int)Math.Ceiling(child.ActualHeight)));
        }
    }
}
