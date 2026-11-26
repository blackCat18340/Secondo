using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static int TestFooterActions(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var results = new List<FooterCheck>();
        string run = Path.Combine(output, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(run);
        var storage = new VirtualDeckStorage(Path.Combine(run, "sandbox"));
        var editor = new VirtualDeckEditor(Layout(), "Desktop", 1920, 1080, storage)
            { Width = 1120, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false };
        try
        {
            // Synthetic media, imports, components and plugin installs all
            // use the workspace; no existing account/cache is required.
            string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenBridge");
            string[] cacheBefore = CacheInventory();
            editor.Show(); Pump();
            Button import = FooterButton("Common.Import"), export = FooterButton("Common.Export"), plugins = FooterButton("VirtualDeck.Plugins");
            string before = JsonSerializer.Serialize(editor.Layout);
            Check("Export", "cancel opens the native save dialog and leaves the layout unchanged",
                NativeDialog(export, null).Opened && JsonSerializer.Serialize(editor.Layout) == before);
            Check("Import", "cancel opens the native open dialog and leaves the layout unchanged",
                NativeDialog(import, null).Opened && JsonSerializer.Serialize(editor.Layout) == before);

            EffectProbe();
            var fixture = editor.Layout;
            fixture.Name = "Footer round trip";
            var media = TransferFixture(Path.Combine(run, "source-media"));
            fixture.Assets = [media.Assets[0], media.Assets[2]];
            foreach (var existingPage in fixture.Profiles.SelectMany(profile => profile.Pages)) existingPage.Buttons.Clear();
            fixture.Pages = fixture.Profiles.First(profile => profile.Id == fixture.DefaultProfileId).Pages;
            fixture.Profiles[0].Pages[0].Buttons = [new VirtualDeckButton
            {
                Title = "Round trip key", ColumnSpan = 2, RowSpan = 2, Icon = VirtualDeckAsset.ReferenceFor(fixture.Assets[0].Id),
                Actions = [new VirtualDeckAction { Type = "soundboard", Settings = new() { ["sound"] = VirtualDeckAsset.ReferenceFor(fixture.Assets[1].Id), ["volume"] = "47" } }],
            }];
            typeof(VirtualDeckEditor).GetMethod("AdoptImportedLayout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor,
                [fixture, fixture.Profiles[0].Id, null]); Pump();
            string exported = Path.Combine(run, "exported.sbprofile");
            var saveResult = NativeDialog(export, exported);
            Check("Export", "the actual footer button saves a profile archive", saveResult.Opened && File.Exists(exported));
            if (!File.Exists(exported)) throw new InvalidOperationException("Native export did not create its fixture; further round-trip checks cannot run.");
            using (var zip = ZipFile.OpenRead(exported))
            {
                using Stream manifest = zip.GetEntry("layout.json")!.Open();
                var saved = JsonSerializer.Deserialize<VirtualDeckLayout>(manifest)!;
                Check("Export", "the selected profile, action settings and asset references survive serialization",
                    saved.Profiles.Count == 1 && saved.Profiles[0].Pages[0].Buttons[0].Actions[0].GetSetting("volume") == "47"
                    && saved.Profiles[0].Pages[0].Buttons[0].Icon == VirtualDeckAsset.ReferenceFor(fixture.Assets[0].Id));
                Check("Export", "image and sound bytes are embedded with their recorded hashes", saved.Assets.All(asset =>
                {
                    using Stream content = zip.GetEntry(asset.Path)!.Open();
                    return Convert.ToHexString(SHA256.HashData(content)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);
                }));
            }
            var roundTrip = VirtualDeckPackage.Import(exported, storage);
            Check("Import", "profile round trip preserves controls and both asset files",
                JsonSerializer.Serialize(roundTrip.Profiles) == JsonSerializer.Serialize(fixture.Profiles.Take(1))
                && roundTrip.Assets.Count == 2 && roundTrip.Assets.All(asset => asset.Path.StartsWith(storage.Root, StringComparison.OrdinalIgnoreCase)));
            string safetyPath = Path.Combine(run, "existing-export-safety.sbdeck");
            File.Copy(exported, safetyPath);
            byte[] goodExport = File.ReadAllBytes(safetyPath);
            var brokenExport = JsonSerializer.Deserialize<VirtualDeckLayout>(JsonSerializer.Serialize(fixture))!;
            brokenExport.Assets[0].Path = Path.Combine(run, "intentionally-missing.png");
            bool missingAssetRejected = false;
            try { VirtualDeckPackage.Export(safetyPath, brokenExport); }
            catch (IOException) { missingAssetRejected = true; }
            Check("Export", "a missing asset reports failure without destroying a pre-existing export",
                missingAssetRejected && File.ReadAllBytes(safetyPath).SequenceEqual(goodExport),
                $"Original valid package: {goodExport.Length} bytes; after rejected export: {new FileInfo(safetyPath).Length} bytes.");

            var incoming = roundTrip;
            incoming.Name = "Imported fixture";
            incoming.Columns = 7; incoming.Rows = 4; incoming.Orientation = "portrait";
            incoming.KeyScale = .8; incoming.PanelOpacity = .67; incoming.HideEmptyKeys = true; incoming.FrameColor = "#123456";
            incoming.Assets.Single(asset => asset.IsAudio).DisplayName = "Imported sound";
            incoming.Profiles.Add(new VirtualDeckProfile { Name = "Imported profile", Pages = [new VirtualDeckPage { Name = "Imported page" }] });
            incoming.DefaultProfileId = incoming.Profiles[^1].Id;
            incoming.Pages = incoming.Profiles[^1].Pages;
            string incomingPath = Path.Combine(run, "incoming.sbdeck"); VirtualDeckPackage.Export(incomingPath, incoming);
            int oldCount = editor.Layout.Profiles.Count;
            string oldDefault = editor.Layout.DefaultProfileId;
            Check("Import", "the actual footer button adds profiles without replacing existing profiles", NativeDialog(import, incomingPath).Opened
                && editor.Layout.Profiles.Count == oldCount + incoming.Profiles.Count && editor.Layout.DefaultProfileId == oldDefault);
            var profilePicker = (ComboBox)editor.FindName("ProfileComboBox");
            Check("Import", "the imported default profile and page are selected", profilePicker.SelectedItem is VirtualDeckProfile selected && selected.Name == "Imported profile"
                && ((ComboBox)editor.FindName("PageComboBox")).SelectedItem is VirtualDeckPage selectedPage && selectedPage.Name == "Imported page");
            Check("Import", "Add profile remains available after importing", profilePicker.Items.OfType<ComboBoxItem>().Any(item => item.Tag as string == "new-profile"));
            Check("Import", "column and row controls refresh to the imported dimensions",
                ((TextBox)editor.FindName("ColumnCountTextBox")).Text == "7"
                && ((TextBox)editor.FindName("RowCountTextBox")).Text == "4");
            Check("Import", "orientation control refreshes to the imported orientation",
                ((ComboBox)editor.FindName("DeviceOrientationComboBox")).SelectedItem is ComboBoxItem { Tag: "portrait" });
            Check("Import", "appearance controls refresh to the imported values",
                Math.Abs(((Slider)editor.FindName("DeckKeyScaleSlider")).Value - 80) < .01
                && Math.Abs(((Slider)editor.FindName("DeckOpacitySlider")).Value - 67) < .01
                && ((CheckBox)editor.FindName("HideEmptyKeysCheckBox")).IsChecked == true
                && ((TextBox)editor.FindName("DeckFrameColorTextBox")).Text == "#123456");
            Check("Import", "sound library refreshes to the imported assets", ((ItemsControl)editor.FindName("SoundLibraryItems")).Items.OfType<SoundTile>().Any(sound => sound.Name == "Imported sound"));
            // The device's own rulers carry the grid now; the caption above
            // the canvas that used to repeat them is gone.
            Check("Import", "the rulers refresh to the imported dimensions",
                ((TextBox)editor.FindName("ColumnCountTextBox")).Text == "7"
                && ((TextBox)editor.FindName("RowCountTextBox")).Text == "4");
            SaveAuditBitmap(Path.Combine(output, "after-import.png"), CaptureAuditElement(editor, 1120, 840));
            var columnBox = (TextBox)editor.FindName("ColumnCountTextBox");
            columnBox.Text = "8";
            typeof(VirtualDeckEditor).GetMethod("ApplyTypedGridDimensions",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null); Pump();
            Check("Import", "changing only columns after import does not also change the imported row count",
                editor.Layout.Columns == 8 && editor.Layout.Rows == 4,
                $"Expected 8 x 4; observed {editor.Layout.Columns} x {editor.Layout.Rows}.");

            var sourceButton = fixture.Profiles[0].Pages[0].Buttons[0];
            string componentPath = Path.Combine(run, "sound.sbcomponent");
            VirtualDeckPackage.ExportComponent(componentPath, fixture, sourceButton);
            string beforeComponent = JsonSerializer.Serialize(editor.Layout);
            NativeDialog(import, componentPath);
            var customItems = (ItemsControl)editor.FindName("CustomLibraryItems");
            Check("Component", "component import adds a reusable library entry without changing the page", customItems.Items.Count == 1
                && JsonSerializer.Serialize(editor.Layout) == beforeComponent);
            Check("Component", "custom library displays the actual image and configured name", customItems.Items[0] is LibraryActionDefinition custom
                && custom.PreviewImage != null && custom.TileName == sourceButton.Title);
            // Categories start shut except the selected key's: open this one
            // the way a person would before reaching into it.
            ((StackPanel)editor.FindName("CustomLibraryGroup")).Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Single().IsChecked = true;
            Pump();
            SaveAuditBitmap(Path.Combine(output, "custom-library.png"), CaptureAuditElement(editor, 1120, 840));
            Button customButton = AuditChildren(customItems).OfType<Button>().Single();
            customButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            var placedButton = editor.Layout.Profiles.Single(p => p.Name == "Imported profile").Pages[0].Buttons.Single();
            Check("Component", "clicking an imported component places its complete configured control", placedButton.Title == sourceButton.Title
                && placedButton.Icon.StartsWith("asset:", StringComparison.Ordinal) && placedButton.Actions[0].GetSetting("volume") == "47"
                && placedButton.Id != sourceButton.Id && placedButton.ColumnSpan == 2 && placedButton.RowSpan == 2);
            ComponentDragProbe(customButton.Tag as string ?? "");
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Check("Export", "profile and selected-component choices are both available", export.ContextMenu.Items.OfType<MenuItem>().Count() == 2
                && export.ContextMenu.Items.OfType<MenuItem>().All(item => item.IsEnabled));
            SaveAuditBitmap(Path.Combine(output, "export-menu.png"), CaptureAuditElement(export.ContextMenu,
                (int)Math.Ceiling(export.ContextMenu.ActualWidth), (int)Math.Ceiling(export.ContextMenu.ActualHeight)));
            export.ContextMenu.IsOpen = false;
            string exportedComponent = Path.Combine(run, "exported-component.sbcomponent");
            NativeDialog(export, exportedComponent, exportKind: "component");
            Check("Export", "selected-component choice saves the selected complete control", VirtualDeckPackage.Read(exportedComponent, storage, extract: false) is { Kind: "component" } savedComponent
                && savedComponent.Layout.Profiles[0].Pages[0].Buttons[0].Actions[0].GetSetting("volume") == "47");

            string invalid = Path.Combine(run, "invalid.sbdeck");
            using (var stream = File.Create(invalid)) using (var zip = new ZipArchive(stream, ZipArchiveMode.Create)) zip.CreateEntry("not-a-layout.txt");
            string importedBeforeFailure = JsonSerializer.Serialize(editor.Layout);
            var invalidResult = NativeDialog(import, invalid, expectError: true);
            Check("Import", "invalid package reports an error without corrupting the current layout", invalidResult.MessageBoxObserved
                && JsonSerializer.Serialize(editor.Layout) == importedBeforeFailure);
            string invalidPlugin = Path.Combine(run, "invalid.sbplugin");
            using (var stream = File.Create(invalidPlugin)) using (var zip = new ZipArchive(stream, ZipArchiveMode.Create)) zip.CreateEntry("not-a-plugin.txt");
            bool rejected = false;
            try { VirtualDeckPluginStore.Install(invalidPlugin, storage.Plugins); }
            catch (InvalidDataException) { rejected = true; }
            Check("Plugins", "an invalid plugin is rejected before installation", rejected);
            Check("Safety", "the user's existing image/sound/icon caches remain unchanged", cacheBefore.SequenceEqual(CacheInventory()));

            string[] CacheInventory() => new[] { "deck-images", "deck-sounds", "deck-icons" }
                .Select(directory => Path.Combine(cache, directory)).Where(Directory.Exists)
                .SelectMany(directory => Directory.EnumerateFiles(directory)).OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => path + ":" + new FileInfo(path).Length + ":" + File.GetLastWriteTimeUtc(path).Ticks).ToArray();
            Button FooterButton(string key) => AuditChildren(editor).OfType<Button>().Single(button => button.Content as string == (string)editor.FindResource(key));
            void ComponentDragProbe(string action)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var canvas = (Canvas)editor.FindName("DeckCanvas");
                object grid = typeof(VirtualDeckEditor).GetMethod("GetDeckGridMetrics", flags)!.Invoke(editor, null)!;
                double left = (double)grid.GetType().GetProperty("Left")!.GetValue(grid)!;
                double top = (double)grid.GetType().GetProperty("Top")!.GetValue(grid)!;
                double cell = (double)grid.GetType().GetProperty("CellSize")!.GetValue(grid)!;
                double gap = (double)typeof(VirtualDeckEditor).GetField("_gap", flags)!.GetValue(editor)!;
                Point Cell(int column, int row) => new(left + column * (cell + gap) + cell / 2, top + row * (cell + gap) + cell / 2);
                DragEventArgs Event(Point point, RoutedEvent routedEvent)
                {
                    var args = (DragEventArgs)typeof(DragEventArgs).GetConstructors(flags).Single().Invoke(
                        [new DataObject(typeof(string), action), DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy, canvas, point]);
                    args.RoutedEvent = routedEvent; return args;
                }
                var hover = Event(Cell(7, 3), DragDrop.DragOverEvent); canvas.RaiseEvent(hover);
                Check("Component", "drag hover accepts an empty edge target using the full component footprint", hover.Effects == DragDropEffects.Copy);
                var drop = Event(Cell(7, 3), DragDrop.DropEvent); canvas.RaiseEvent(drop); Pump();
                var buttons = editor.Layout.Profiles.Single(profile => profile.Name == "Imported profile").Pages[0].Buttons;
                Check("Component", "edge drop matches hover and preserves the original 2 x 2 size", drop.Handled && drop.Effects == DragDropEffects.Copy
                    && buttons.Count == 2 && buttons[^1].Column == 6 && buttons[^1].Row == 2 && buttons[^1].ColumnSpan == 2 && buttons[^1].RowSpan == 2);
                typeof(VirtualDeckEditor).GetMethod("DeckCanvas_Drop", flags)!.Invoke(editor, [canvas, drop]);
                Check("Component", "a consumed drop cannot create a duplicate component", editor.Layout.Profiles.Single(profile => profile.Name == "Imported profile").Pages[0].Buttons.Count == 2);
                var occupied = Event(Cell(0, 0), DragDrop.DragOverEvent); canvas.RaiseEvent(occupied);
                Check("Component", "drag hover rejects a genuinely occupied component footprint", occupied.Effects == DragDropEffects.None);
            }
            FooterDialogResult NativeDialog(Button button, string? path, bool expectError = false, Window? owner = null, string exportKind = "profile")
            {
                MenuItem? exportChoice = null;
                if (ReferenceEquals(button, export))
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                    exportChoice = button.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Tag as string == exportKind);
                    button.ContextMenu.IsOpen = false;
                }
                var driver = new FooterNativeDialog(new WindowInteropHelper(owner ?? editor).Handle, path, expectError);
                using (driver)
                {
                    driver.Start();
                    if (exportChoice != null) exportChoice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Pump();
                if (driver.Error != null) throw new InvalidOperationException(driver.Error);
                return new(driver.Opened, driver.MessageBoxObserved);
            }
            void EffectProbe()
            {
                var content = (UIElement)editor.Content; var effect = content.Effect;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                timer.Tick += (_, _) =>
                {
                    var manager = Application.Current.Windows.OfType<VirtualDeckPluginManagerWindow>().FirstOrDefault(window => window.Owner == editor);
                    if (manager == null) return;
                    timer.Stop();
                    try
                    {
                        Check("Plugins", "the footer button opens the real plugin manager as an owned modal", manager.IsVisible
                            && !FooterNativeDialog.WindowEnabled(new WindowInteropHelper(editor).Handle));
                        var list = (ListBox)manager.FindName("PluginList");
                        Check("Plugins", "the manager reads the installed plugin inventory", list.Items.Count == VirtualDeckPluginStore.LoadAll(storage.Plugins).Count);
                        SaveAuditBitmap(Path.Combine(output, "plugins-open.png"), CaptureAuditElement(manager, (int)manager.ActualWidth, (int)manager.ActualHeight));
                        // Installing is offered twice: in the footer, and under
                        // the sentence shown when nothing is installed. Only one
                        // of the two is ever on screen.
                        string installText = (string)editor.FindResource("VirtualDeck.PluginInstall");
                        Button Install() => AuditChildren(manager).OfType<Button>()
                            .Single(button => button.Content as string == installText && button.IsVisible);
                        Button install = Install();
                        Check("Plugins", "install picker opens and can be cancelled without installing anything", NativeDialog(install, null, owner: manager).Opened);
                        string package = TransferPlugin(run);
                        NativeDialog(Install(), package, owner: manager);
                        Check("Plugins", "valid archive installs through the actual manager and refreshes its list", list.Items.Count == 1
                            && VirtualDeckPluginStore.LoadAll(storage.Plugins).Count == 1);
                        typeof(VirtualDeckEditor).GetMethod("RefreshPluginChoices", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [""]);
                        Check("Plugins", "installed actions are available in the editor's action chooser", ((ComboBox)editor.FindName("PluginActionComboBox")).Items.Count == 1);
                        Pump(); list.UpdateLayout(); Pump();
                        // Removal lives on the plugin's own row now, so it is
                        // found by the row it belongs to, not by the window.
                        string removeText = (string)editor.FindResource("VirtualDeck.PluginRemove");
                        var remove = AuditChildren(list).OfType<Button>()
                            .Single(button => button.Content as string == removeText);
                        Check("Plugins", "each installed plugin carries its own removal", remove.IsVisible
                            && remove.DataContext is VirtualDeckPluginInfo);
                        ConfirmRemoval(yes: false);
                        Check("Plugins", "cancelling removal keeps the plugin installed", list.Items.Count == 1 && VirtualDeckPluginStore.LoadAll(storage.Plugins).Count == 1);
                        ConfirmRemoval(yes: true);
                        Check("Plugins", "confirming removal refreshes the list and empty state", list.Items.Count == 0
                            && VirtualDeckPluginStore.LoadAll(storage.Plugins).Count == 0
                            && ((FrameworkElement)manager.FindName("EmptyState")).IsVisible);
                        void ConfirmRemoval(bool yes)
                        {
                            var confirmation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                            confirmation.Tick += (_, _) =>
                            {
                                if (Application.Current.Windows.OfType<ScreenBridgeDialog>().FirstOrDefault() is not { } dialog) return;
                                confirmation.Stop();
                                if (yes) typeof(ScreenBridgeDialog).GetMethod("CloseWith", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(dialog, [MessageBoxResult.Yes]);
                                else dialog.Close();
                            };
                            confirmation.Start();
                            try { remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                            finally { confirmation.Stop(); }
                        }
                    }
                    finally { manager.Close(); }
                };
                timer.Start();
                try { plugins.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                finally { timer.Stop(); }
                Check("Plugins", "closing the manager restores the editor and its original blur state",
                    FooterNativeDialog.WindowEnabled(new WindowInteropHelper(editor).Handle) && ReferenceEquals(content.Effect, effect));
                Check("Plugins", "closing the manager refreshes removed actions in the editor", ((ComboBox)editor.FindName("PluginActionComboBox")).Items.Count == 0);
            }
        }
        catch (Exception error) { results.Add(new("Harness", "remaining checks", error.Message.StartsWith("BLOCKED:", StringComparison.Ordinal) ? "Blocked" : "Fail", error.ToString())); }
        finally
        {
            editor.Close();
            File.WriteAllText(Path.Combine(output, "report.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllLines(Path.Combine(output, "result.txt"), results.Select(check => $"{check.Status} [{check.Feature}] {check.Name} {check.Detail}"));
        }
        return results.Any(check => check.Status == "Fail") ? 1 : results.Any(check => check.Status == "Blocked") ? 2 : 0;
        void Check(string feature, string name, bool passed, string detail = "")
        {
            results.Add(new(feature, name, passed ? "Pass" : "Fail", detail));
            Console.WriteLine($"{(passed ? "Pass" : "Fail")} [{feature}] {name} {detail}");
        }
    }

    private sealed record FooterCheck(string Feature, string Name, string Status, string Detail);
    private sealed record FooterDialogResult(bool Opened, bool MessageBoxObserved);

    /// <summary>Automates only the test thread's owned native file dialogs.
    /// No pointer clicks, external application windows, or user data writes.</summary>
    private sealed class FooterNativeDialog(nint owner, string? path, bool expectError) : IDisposable
    {
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
        private readonly System.Diagnostics.Stopwatch _watch = new();
        private bool _submitted;
        private string _controls = "";
        public bool Opened { get; private set; }
        public bool MessageBoxObserved { get; private set; }
        public string? Error { get; private set; }
        public void Start() { _timer.Tick += Tick; _watch.Start(); _timer.Start(); }
        public void Dispose() { _timer.Stop(); _timer.Tick -= Tick; }
        private void Tick(object? sender, EventArgs args)
        {
            if (expectError && _submitted && Application.Current.Windows.OfType<ScreenBridgeDialog>().FirstOrDefault() is { } warning)
            {
                MessageBoxObserved = true;
                warning.Close();
                return;
            }
            nint dialog = 0;
            EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
            {
                var name = new StringBuilder(128); GetClassName(window, name, name.Capacity);
                // MessageBox can use WPF's hidden owner rather than the
                // editor HWND. All candidates still belong to this exact
                // fixture UI thread; prefer the supplied owner when present.
                if (name.ToString() == "#32770" && IsWindowVisible(window)
                    && (dialog == 0 || GetWindow(window, 4) == owner)) dialog = window;
                return true;
            }, 0);
            if (_watch.Elapsed.TotalSeconds > 12)
            {
                Error = "Owned native dialog automation timed out. Controls: " + _controls;
                if (dialog != 0) PostMessage(dialog, 0x0010, 0, 0);
                _timer.Stop(); return;
            }
            if (dialog == 0 || !IsWindowVisible(dialog)) return;
            if (path == null)
            {
                if (GetDlgItem(dialog, 2) != 0 && IsWindowEnabled(GetDlgItem(dialog, 2)))
                { Opened = true; PostMessage(dialog, 0x0111, 2, 0); }
                return;
            }
            nint filename = 0;
            var controls = new List<string>();
            EnumChildWindows(dialog, (window, _) =>
            {
                var name = new StringBuilder(128); GetClassName(window, name, name.Capacity);
                if (name.ToString() is "Edit" or "ComboBox" or "ComboBoxEx32") controls.Add(name + ":" + GetDlgCtrlID(window));
                if (name.ToString() == "Edit" && GetDlgCtrlID(window) is 1001 or 1148) filename = window;
                return true;
            }, 0);
            _controls = string.Join(", ", controls);
            if (filename == 0)
            {
                if (expectError && _submitted) { MessageBoxObserved = true; PostMessage(dialog, 0x0111, 1, 0); }
                return;
            }
            Opened = true;
            if (_submitted) return;
            SendMessage(dialog: filename, message: 0x000C, wParam: 0, text: path);
            _submitted = true;
            PostMessage(dialog, 0x0111, 1, 0);
        }
        private delegate bool WindowVisitor(nint window, nint parameter);
        public static bool WindowEnabled(nint window) => IsWindowEnabled(window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")] private static extern nint GetDlgItem(nint window, int identifier);
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowVisitor visitor, nint parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowVisitor visitor, nint parameter);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
        [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint dialog, uint message, nint wParam, string text);
    }
}
