using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Secondo.App;
using Secondo.Host.SmartHome;
using Secondo.Host.Input;
using Secondo.Protocol;
using Secondo.Windows.Display;

namespace Secondo.DeckPreview;

/// <summary>
/// Renders production windows and runs UI and protocol regression checks.
/// </summary>
internal static partial class Program
{
    private static string Scenario = "playing";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("-", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: Secondo.DeckPreview <output-path> [scenario]");
            return 1;
        }
        // This process exists to turn windows into PNGs. RenderTargetBitmap
        // walks the same MIL channel the GPU compositor is using for the
        // window on screen, and the two racing each other faulted inside
        // WPF's renderer roughly one run in ten. Software rendering gives
        // the walk the tree to itself, and makes the pixels the same on
        // every machine the acceptance gate runs on.
        System.Windows.Media.RenderOptions.ProcessRenderMode =
            System.Windows.Interop.RenderMode.SoftwareOnly;
        string output = args.Length > 0 ? args[0] : "artifacts/ui/deck-preview/deck.png";
        Scenario = args.Length > 1 ? args[1] : "playing";
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int exit = 0;
        app.Startup += (_, _) =>
        {
            try
            {
                bool useEnglish = Scenario.StartsWith(
                    "en-",
                    StringComparison.Ordinal);
                if (useEnglish)
                {
                    Scenario = Scenario[3..];
                }
                // UI audits use an unconnected credential scope. Rendering must not
                // spend the user's Spotify quota or start live playback observers.
                if (Scenario is "scheme3" or "key-strip" or "media-panel-ui" or "editor-audit" or "media-manual"
                    or "editor-shell" or "deck-settings" or "layout-panel-ui"
                    or "header-toolbar-ui" or "footer-actions" or "control-options"
                    || Scenario is "zoom-clipping" or "desktop-deck-scale" or "desktop-key-size" or "monitor-reconnect"
                    || Scenario.StartsWith("spotify-startup", StringComparison.Ordinal)
                    || Scenario.StartsWith("editor-", StringComparison.Ordinal))
                    SpotifyStore.TargetName = "Secondo/UIAudit/" + Guid.NewGuid().ToString("N");
                // Saved layouts are a single file in the user's profile, not
                // something the injected storage covers, so a render that
                // saves one has to be pointed somewhere else first.
                MediaLayoutStore.TargetPath = Path.Combine(output, "layout-store", "media-layouts.json");
                Secondo.Audio.SoundboardDeviceStore.TargetPath = Path.Combine(output, "audio-store", "soundboard.json");
                LoadApplicationResources(app);
                // Same strings the app shows, so a preview is not blank
                // where the real window has words. The app loads these by a
                // relative path against itself, which is not where they are
                // from here.
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri(
                        "pack://application:,,,/Secondo.App;component/"
                        + "Localization/Strings."
                        + (useEnglish ? "en-US" : "zh-TW")
                        + ".xaml",
                        UriKind.Absolute),
                });
                typeof(LocalizationManager)
                    .GetProperty(
                        "CurrentLanguage",
                        BindingFlags.Static | BindingFlags.NonPublic)!
                    .SetValue(
                        null,
                        useEnglish
                            ? LocalizationManager.English
                            : LocalizationManager.TraditionalChinese);
                if (Scenario == "profile")
                {
                    exit = ProfileChecks.Run();
                    return;
                }
                if (Scenario == "session-resume")
                {
                    exit = CheckSessionResume(output);
                    return;
                }
                if (Scenario == "media-panels")
                {
                    exit = CheckMediaPanels();
                    return;
                }
                if (Scenario == "deck-transport")
                {
                    CheckDeckTransportSwitch(output);
                    return;
                }
                if (Scenario == "dialog-checks")
                {
                    CheckMessageDialogActions();
                    return;
                }
                if (Scenario == "dialog-editor-cards")
                {
                    SpotifyStore.TargetName = "Secondo/UIAudit/" + Guid.NewGuid().ToString("N");
                    RenderDialogEditorCards(output);
                    return;
                }
                if (Scenario is "pairing" or "pairing-long")
                {
                    Pairing(output);
                    return;
                }
                if (Scenario == "widget-gallery")
                {
                    RenderWidgetGallery(output);
                    return;
                }
                if (Scenario == "panel-snapshot")
                {
                    RenderPanelSnapshot(output);
                    return;
                }
                if (Scenario == "add-mode")
                {
                    var addMode = new AddModeDialog(true, true, true, false);
                    addMode.Loaded += (_, _) => addMode.TouchpadModeButton.Focus();
                    RenderWindow(addMode, output);
                    return;
                }
                if (Scenario == "picker")
                {
                    Picker(output);
                    return;
                }
                if (Scenario == "media-style-review")
                {
                    RenderMediaStyleReview(output);
                    return;
                }
                if (Scenario == "media-manual")
                {
                    RenderMediaManual(output);
                    return;
                }
                if (Scenario is "scheme3" or "key-strip" or "media-panel-ui")
                {
                    TestEditorInteractions(output);
                    return;
                }
                if (Scenario == "playlist-controls")
                {
                    TestPlaylistControls(output);
                    return;
                }
                if (Scenario is "editor-shell" or "deck-settings")
                {
                    TestEditorWorkspace(output);
                    return;
                }
                if (Scenario == "layout-panel-ui")
                {
                    TestLayoutPanelUi(output);
                    return;
                }
                if (Scenario == "header-toolbar-ui")
                {
                    TestHeaderToolbarUi(output);
                    return;
                }
                if (Scenario == "footer-actions")
                {
                    exit = TestFooterActions(output);
                    return;
                }
                if (Scenario == "transfers")
                {
                    exit = TestTransfers(output);
                    return;
                }
                if (Scenario == "spotify-app-smoke")
                {
                    SpotifyAppDialogChecks();
                    return;
                }
                if (Scenario.StartsWith("window-", StringComparison.Ordinal))
                {
                    RenderAuxiliaryWindow(
                        output,
                        Scenario["window-".Length..]);
                    return;
                }
                if (Scenario.StartsWith("main-", StringComparison.Ordinal))
                {
                    RenderMainWindow(
                        output,
                        Scenario == "main-window"
                            ? "empty"
                            : Scenario["main-".Length..]);
                    return;
                }
                if (Scenario == "import-smoke")
                {
                    ProfileImportSmoke();
                    return;
                }
                if (Scenario == "smarthome-smoke")
                {
                    exit = SmartHomeWindowSmoke();
                    return;
                }
                if (Scenario == "smarthome-render")
                {
                    RenderSmartHome(output);
                    return;
                }
                if (Scenario == "icon-scale")
                {
                    RenderIconScale(output);
                    return;
                }
                if (Scenario == "icon-migration")
                {
                    TestIconMigration();
                    return;
                }
                if (Scenario == "user-deck")
                {
                    RenderUserDeck(output);
                    return;
                }
                if (Scenario == "light-modes")
                {
                    RenderLightModes(output);
                    return;
                }
                if (Scenario is "color-controls" or "color-inspector")
                {
                    RenderColorControls(output, Scenario == "color-inspector");
                    return;
                }
                if (Scenario == "library-drag")
                {
                    TestLibraryDrag(output);
                    return;
                }
                if (Scenario == "deck-assets")
                {
                    TestDeckAssets(output);
                    return;
                }
                if (Scenario == "track-list")
                {
                    RenderTrackLists(output);
                    return;
                }
                if (Scenario == "deck-placement")
                {
                    TestDesktopDeckPlacement(output);
                    return;
                }
                if (Scenario == "state-contract")
                {
                    TestStateContractUi(output);
                    return;
                }
                if (Scenario is "spotify-clicks" or "spotify-follow" or "spotify-seek"
                    or "spotify-seek-isolated" or "spotify-follow-isolated" or "spotify-clicks-isolated")
                {
                    TestSpotifyDesktopClicks(output);
                    return;
                }
                if (Scenario == "spotify-responsive")
                {
                    TestSpotifyResponsiveness(output);
                    return;
                }
                if (Scenario == "monitor-reconnect")
                {
                    TestMonitoringReconnect(output);
                    return;
                }
                if (Scenario == "monitor-audit")
                {
                    TestLiveMonitoring(output);
                    return;
                }
                if (Scenario == "monitor-look")
                {
                    RenderMonitorLook(output);
                    return;
                }
                if (Scenario == "monitor-sizes")
                {
                    RenderMonitorSizes(output);
                    return;
                }
                if (Scenario == "control-options")
                {
                    RenderControlOptions(output);
                    return;
                }
                if (Scenario == "connection-ui")
                {
                    RenderConnectionUi(output);
                    return;
                }
                if (Scenario == "editor-audit")
                {
                    AuditEditor(output);
                    return;
                }
                if (Scenario == "zoom-audit")
                {
                    AuditZoom(output);
                    return;
                }
                if (Scenario == "zoom-real")
                {
                    AuditRealSize(output);
                    return;
                }
                if (Scenario == "desktop-key-size")
                {
                    CheckDesktopKeySizes(output);
                    return;
                }
                if (Scenario == "desktop-deck-scale")
                {
                    CheckDesktopDeckScale(output);
                    return;
                }
                if (Scenario == "zoom-clipping")
                {
                    CheckZoomClipping(output);
                    return;
                }
                if (Scenario.StartsWith("editor-", StringComparison.Ordinal))
                {
                    RenderEditor(output, Scenario["editor-".Length..]);
                    return;
                }
                Render(output);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                exit = error is UiTestBlockedException ? 2 : 1;
            }
            finally
            {
                app.Shutdown();
            }
        };
        app.Run();
        return exit;
    }

    private static void LoadApplicationResources(Application app)
    {
        string path = Path.GetFullPath(
            "windows/src/Secondo.App/App.xaml");
        string source = File.ReadAllText(path);
        const string open = "<Application.Resources>";
        const string close = "</Application.Resources>";
        int start = source.IndexOf(open, StringComparison.Ordinal) + open.Length;
        int end = source.IndexOf(close, start, StringComparison.Ordinal);

        // Carry over whatever namespaces the Application declares rather than
        // hand-copying two of them. Adding a third to App.xaml used to break
        // every render here with an undeclared-prefix error that named a line
        // number in a file this code had invented.
        int tagEnd = source.IndexOf('>');
        string header = source[..tagEnd];
        var namespaces = new List<string>();
        foreach (Match match in Regex.Matches(
            header,
            "xmlns(:[A-Za-z0-9_.-]+)?=\"[^\"]*\""))
        {
            namespaces.Add(match.Value);
        }

        string dictionary =
            "<ResourceDictionary " + string.Join(" ", namespaces) + ">"
            + source[start..end]
            + "</ResourceDictionary>";
        app.Resources.MergedDictionaries.Add(
            (ResourceDictionary)XamlReader.Parse(dictionary));
    }

    /// <summary>
    /// Build the smart home windows for real, without showing them.
    /// </summary>
    /// <remarks>
    /// A window whose XAML will not parse, or whose code-behind throws while
    /// laying itself out, installs perfectly and then fails the moment somebody
    /// clicks. Constructing each one here turns that into a build-time failure.
    /// Every brand is selected in turn because the logo, the caveat box and the
    /// per-brand buttons are all built on selection, so a missing resource only
    /// shows up on the brand that needs it.
    /// </remarks>
    private static int SmartHomeWindowSmoke()
    {
        int problems = 0;

        try
        {
            var setup = new SmartHomeSetupWindow();

            // Measure and arrange it: a binding or template fault does not
            // surface until the visual tree is actually laid out.
            setup.Measure(new Size(700, 455));
            setup.Arrange(new Rect(0, 0, 700, 455));
            Console.WriteLine("PASS  設定視窗建構完成");

            Button?[] buttons = new[] { "ScanButton", "XiaomiActionButton", "SwitchBotActionButton" }
                .Select(name => setup.FindName(name) as Button).ToArray();
            int actions = buttons.Count(button => button != null);
            if (actions != 3)
            {
                Console.Error.WriteLine(
                    "FAIL  設定動作數量為 " + actions);
                problems++;
            }
            else
            {
                Console.WriteLine("PASS  掃描與帳號按鈕齊全");
            }

            int missing = buttons.Count(button => button?.Content == null);
            if (missing > 0)
            {
                Console.Error.WriteLine(
                    "FAIL  " + missing + " 個設定按鈕無法配置");
                problems++;
            }
            else
            {
                Console.WriteLine("PASS  所有設定按鈕都能繪出");
            }
            setup.Close();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL  設定視窗：" + error);
            problems++;
        }

        // SwitchBot signs in through a browser; Xiaomi local credentials use a
        // native form. Construct both so a missing resource fails the gate.
        try
        {
            var dialog = new SmartHomeLoginWindow(SmartHomeLoginWindow.Target.SwitchBot);
            dialog.Close();
            var xiaomi = new XiaomiQrLoginWindow(previewOnly: true);
            xiaomi.Close();
            Console.WriteLine("PASS  品牌授權視窗建構完成");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL  品牌授權視窗：" + error);
            problems++;
        }

        // The library offers devices, not controls. Listing every control of
        // every device is what made one air conditioner eleven rows and a
        // colour bulb four.
        try
        {
            SmartHome.SeedForPreview(
            [
                SmartHomeFixtures.SwitchBot("Color Bulb"),
                SmartHomeFixtures.SwitchBot("Curtain3"),
                SmartHomeFixtures.Infrared("Air Conditioner"),
                SmartHomeFixtures.SwitchBot("Meter"),
            ]);
            var editor = new VirtualDeckEditor(Layout(), "Preview", 2400, 1080)
            {
                ShowInTaskbar = false,
                Left = -4000,
                Top = -4000,
            };
            editor.Show();
            Pump();
            var entries = (IEnumerable<object>)typeof(VirtualDeckEditor)
                .GetField("_libraryActions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(editor)!;
            int rows = entries.Count(entry => (string)entry.GetType()
                .GetProperty("Group")!
                .GetValue(entry)! == "smarthome");

            VirtualDeckPage page = (VirtualDeckPage)typeof(VirtualDeckEditor)
                .GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(editor)!;
            VirtualDeckButton button = page.Buttons[0];
            VirtualDeckAction action = button.Actions[0];
            SmartHomeDevice bulb = SmartHome.Known.First(device =>
                device.Model == "Color Bulb");
            action.Type = "smarthome";
            action.Value = SmartHomeOperations.Increase;
            action.Settings["device"] = bulb.Id;
            action.Settings["capability"] = SmartHomeCapabilities.BrightnessId;
            action.Settings["operation"] = SmartHomeOperations.Increase;
            action.Settings["amount"] = "10";
            typeof(VirtualDeckEditor)
                .GetField("_selected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(editor, button);
            typeof(VirtualDeckEditor)
                .GetMethod("UpdateInspector", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, null);
            Pump();
            var capabilityPicker = (ComboBox)editor.FindName(
                "SmartHomeCapabilityComboBox");
            var operationPicker = (ComboBox)editor.FindName(
                "SmartHomeOperationComboBox");
            var amountEditor = (TextBox)editor.FindName("SmartHomeAmountTextBox");
            // Counting the rows breaks every time one is added — it already
            // did, when the knob joined the slider. What matters is that the
            // ones a level needs are all there and the amount can be typed.
            string[] offered = [.. operationPicker.Items
                .OfType<ComboBoxItem>()
                .Select(item => item.Tag as string ?? string.Empty)];
            if (capabilityPicker.Items.Count < 4
                || !offered.Contains(SmartHomeOperations.Fader)
                || !offered.Contains(SmartHomeOperations.Set)
                || !offered.Contains(SmartHomeOperations.Increase)
                || !offered.Contains(SmartHomeOperations.Decrease)
                || amountEditor.Visibility != Visibility.Visible)
            {
                Console.Error.WriteLine(
                    "FAIL  智慧家庭檢查器沒有完整顯示功能、操作與必要參數");
                problems++;
            }
            else
            {
                Console.WriteLine("PASS  智慧家庭檢查器依操作顯示必要欄位");
            }
            editor.Close();

            // Every device is one row. A sensor can be placed as a live reading
            // and chooses that reading in the inspector.
            if (rows == 4)
            {
                Console.WriteLine("PASS  元件庫：4 台裝置各一列");
            }
            else
            {
                Console.Error.WriteLine(
                    "FAIL  元件庫應為每台裝置一列，4 台裝置卻有 " + rows + " 列");
                problems++;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL  元件庫檢查：" + error);
            problems++;
        }

        Console.WriteLine(problems == 0
            ? "智慧家庭視窗全部通過"
            : problems + " 項失敗");
        return problems == 0 ? 0 : 1;
    }

    private static void RenderSmartHome(string output)
    {
        var window = new SmartHomeSetupWindow();

        // Ask the window how tall it wants to be rather than deciding for it.
        // A hardcoded box cropped the design and hid whatever the window does
        // about its own height, so a review here judged a layout the product
        // never shows.
        FrameworkElement content = (FrameworkElement)window.Content;
        int width = (int)Math.Ceiling(window.Width);
        content.Measure(new Size(width, double.PositiveInfinity));
        int height = (int)Math.Ceiling(Math.Clamp(
            content.DesiredSize.Height,
            window.MinHeight,
            window.MaxHeight));
        window.Content = null;
        var frame = new Border
        {
            Width = width,
            Height = height,
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x15)),
            Child = content,
        };
        TextElement.SetForeground(
            frame,
            new SolidColorBrush(Color.FromRgb(0xF0, 0xF3, 0xF5)));
        frame.Measure(new Size(width, height));
        frame.Arrange(new Rect(0, 0, width, height));
        frame.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(frame);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        using FileStream stream = File.Create(output);
        encoder.Save(stream);
        frame.Child = null;
        window.Close();
    }

    private static void RenderEditor(string output, string section)
    {
        bool compact = section.EndsWith(
            "-min",
            StringComparison.Ordinal);
        if (compact)
        {
            section = section[..^"-min".Length];
        }
        var window = new VirtualDeckEditor(
            Layout(),
            "Samsung SM-A715F",
            2400,
            1080)
        {
            Width = compact ? 1120 : 1380,
            Height = compact ? 700 : 840,
            ShowInTaskbar = false,
            Left = -4000,
            Top = -4000,
        };
        window.Show();
        Pump();

        if (section == "layout")
            typeof(VirtualDeckEditor).GetMethod("OpenDeckSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
        if (section is "profile" or "profile-list")
        {
            // Two profiles, so the row that can be removed shows that it can.
            var profiles = (VirtualDeckLayout)typeof(VirtualDeckEditor)
                .GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            profiles.Profiles.Add(new VirtualDeckProfile
            {
                Name = "Streaming", Pages = [new VirtualDeckPage { Name = "Main" }],
            });
            if (section == "profile")
            {
                typeof(VirtualDeckEditor)
                    .GetField("_editingProfile", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(window, profiles.Profiles[0]);
            }
            typeof(VirtualDeckEditor)
                .GetMethod("RefreshProfiles", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [profiles.Profiles[0]]);
            ((ComboBox)window.FindName("ProfileComboBox")!).IsDropDownOpen = true;
        }
        if (section == "library-groups")
        {
            var open = (HashSet<string>)typeof(VirtualDeckEditor)
                .GetField("_openLibraryGroups", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            open.Clear();
            open.UnionWith(["general", "monitoring", "spotify"]);
            typeof(VirtualDeckEditor).GetMethod("ApplyActionLibraryFilter", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [string.Empty]);
        }
        if (section is "icon-wall" or "colour-pop")
        {
            var page = (VirtualDeckPage)typeof(VirtualDeckEditor)
                .GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            typeof(VirtualDeckEditor).GetField("_selected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, page.Buttons[0]);
            typeof(VirtualDeckEditor).GetMethod("UpdateInspector", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor).GetMethod("PositionKeyStrip", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            Pump();
            string click = section == "icon-wall" ? "KeyIcon_Click" : "KeyColor_Click";
            typeof(VirtualDeckEditor).GetMethod(click, BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [window, new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)]);
            Pump();
            var popup = (System.Windows.Controls.Primitives.Popup)window.FindName(
                section == "icon-wall" ? "KeyIconPopup" : "KeyColorPopup")!;
            if (popup.Child is FrameworkElement card)
            {
                card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                card.Arrange(new Rect(card.DesiredSize));
                card.UpdateLayout();
                Pump();
                var shot = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth),
                    (int)Math.Ceiling(card.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                shot.Render(card);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(shot));
                using (FileStream file = File.Create(output)) png.Save(file);
                window.Close();
                Console.WriteLine($"{output}  {shot.PixelWidth}x{shot.PixelHeight}");
                return;
            }
        }
        if (section == "grid-12-bare")
        {
            var layout = (VirtualDeckLayout)typeof(VirtualDeckEditor)
                .GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            layout.Columns = 12;
            layout.Rows = 12;
            ((System.Windows.Controls.CheckBox)window.FindName("PhoneFrameCheckBox")!).IsChecked = false;
            typeof(VirtualDeckEditor).GetMethod("SyncGridSizeSelectors", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor).GetMethod("UpdateDevicePreview", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor).GetMethod("RenderDeck", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
        }
        if (section == "grid-12")
        {
            var layout = (VirtualDeckLayout)typeof(VirtualDeckEditor)
                .GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            layout.Columns = 12;
            layout.Rows = 12;
            typeof(VirtualDeckEditor).GetMethod("SyncGridSizeSelectors", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor).GetMethod("UpdateDevicePreview", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor).GetMethod("RenderDeck", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
        }
        if (section == "library-shut")
        {
            typeof(VirtualDeckEditor).GetField("_libraryShut", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, true);
            typeof(VirtualDeckEditor).GetMethod("ShowLibrary", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [false]);
        }
        if (section == "page-list")
        {
            ((ComboBox)window.FindName("PageComboBox")!).IsDropDownOpen = true;
        }

        // A sound library entry has an inspector of its own, which no
        // scenario reached: it only appears once a sound in the library is
        // selected, not a key.
        if (section == "sound-entry")
        {
            var layout = (VirtualDeckLayout)typeof(VirtualDeckEditor)
                .GetField("_layout", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            var picture = new VirtualDeckAsset
            {
                Mime = "image/png", Path = "poster.png", DisplayName = "MV5BNmYyYzJh",
            };
            var sound = new VirtualDeckAsset
            {
                Mime = "audio/mpeg", Path = "jojo.mp3", DisplayName = "jojo",
                Icon = VirtualDeckAsset.ReferenceFor(picture.Id),
            };
            layout.Assets.Add(picture);
            layout.Assets.Add(sound);
            VirtualDeckPage soundPage = (VirtualDeckPage)typeof(VirtualDeckEditor)
                .GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            VirtualDeckAction uses = soundPage.Buttons[0].Actions[0];
            uses.Type = "soundboard";
            uses.Settings["sound"] = VirtualDeckAsset.ReferenceFor(sound.Id);
            typeof(VirtualDeckEditor)
                .GetMethod("SelectSound", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [sound]);
        }
        if (section is "inspector" or "monitor" or "obs" or "sound"
            || section.StartsWith("action-", StringComparison.Ordinal))
        {
            VirtualDeckPage page = (VirtualDeckPage)typeof(VirtualDeckEditor)
                .GetField("_page", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            VirtualDeckButton button = page.Buttons[0];
            VirtualDeckAction action = button.Actions[0];
            string actionType = section.StartsWith(
                "action-",
                StringComparison.Ordinal)
                ? section["action-".Length..]
                : section;
            if (actionType == "monitor")
            {
                button.Title = "GPU Temperature";
                button.Icon = "gauge";
                action.Type = "monitor";
                action.Value = "gpu/0/temperature/0";
                action.Settings["visualization"] = "ring";
                action.Settings["label"] = "GPU";
                action.Settings["unit"] = "°C";
                action.Settings["minimum"] = "20";
                action.Settings["maximum"] = "100";
            }
            else if (actionType == "obs")
            {
                button.Title = "OBS Scene";
                button.Icon = "video";
                action.Type = "obs";
                action.Value = "scene";
            }
            else if (actionType is "sound" or "soundboard")
            {
                button.Title = "Air horn";
                button.Icon = "speaker";
                action.Type = "soundboard";
            }
            else
            {
                ConfigureEditorAction(action, actionType);
                button.Title = ActionTitle(actionType);
                button.Icon = ActionIcon(actionType);
            }
            typeof(VirtualDeckEditor)
                .GetField("_selected", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, button);
            typeof(VirtualDeckEditor)
                .GetMethod("UpdateInspector", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            typeof(VirtualDeckEditor)
                .GetMethod("RenderDeck", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
        }
        Pump();

        // A popup is its own window, so rendering the editor leaves it out.
        if (section is "profile" or "profile-list" or "page-list")
        {
            var list = (ComboBox)window.FindName(
                section == "page-list" ? "PageComboBox" : "ProfileComboBox")!;
            var dropDown = (System.Windows.Controls.Primitives.Popup)
                list.Template.FindName("PART_Popup", list)!;
            if (dropDown.Child is FrameworkElement open)
            {
                open.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                open.Arrange(new Rect(open.DesiredSize));
                open.UpdateLayout();
                var shot = new RenderTargetBitmap((int)Math.Ceiling(open.ActualWidth),
                    (int)Math.Ceiling(open.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                shot.Render(open);
                var listPng = new PngBitmapEncoder();
                listPng.Frames.Add(BitmapFrame.Create(shot));
                using (FileStream file = File.Create(output)) listPng.Save(file);
                window.Close();
                Console.WriteLine($"{output}  {shot.PixelWidth}x{shot.PixelHeight}");
                return;
            }
        }
        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight),
            96,
            96,
            PixelFormats.Pbgra32);
        target.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using (FileStream file = File.Create(output))
        {
            encoder.Save(file);
        }
        window.Close();
        Console.WriteLine($"{output}  {target.PixelWidth}x{target.PixelHeight}");
    }

    private static void ConfigureEditorAction(
        VirtualDeckAction action,
        string type)
    {
        action.Type = type;
        action.Value = type switch
        {
            "hotkey" => "CTRL+SHIFT+1",
            "launch" => @"C:\Windows\System32\notepad.exe",
            "url" => "https://secondo.app",
            "text" => "Secondo",
            "media" => "playPause",
            "volume" => "50",
            "microphone" => "toggle",
            "system" => "taskManager",
            "page" => "spotify",
            "back" => string.Empty,
            "home" => string.Empty,
            "windowhotkey" => "CTRL+ALT+M",
            "windowmove" => "left",
            "script" => @"C:\Scripts\secondo.ps1",
            "spotify" => "playPause",
            "smarthome" => "toggle",
            "midi" => "cc",
            "http" => "https://example.com/hook",
            "delay" => "250",
            "plugin" => "com.secondo.preview/toggle",
            _ => string.Empty,
        };
        if (type == "spotify")
        {
            action.Settings["operation"] = "playPause";
        }
        if (type == "smarthome")
        {
            // A real device, from the same parser the scan uses, so the
            // inspector shows the controls a colour bulb actually has rather
            // than a hand-written description of one.
            SmartHomeDevice bulb = SmartHomeFixtures.SwitchBot("Color Bulb");
            SmartHome.SeedForPreview([bulb]);
            action.Settings["device"] = bulb.Id;
            action.Settings["capability"] = "power";
        }
        if (type == "midi")
        {
            action.Settings["channel"] = "1";
            action.Settings["controller"] = "7";
            action.Settings["value"] = "100";
        }
        if (type == "http")
        {
            action.Settings["method"] = "POST";
        }
    }

    private static string ActionTitle(string type) => type switch
    {
        "hotkey" => "Shortcut",
        "launch" => "Launch app",
        "url" => "Website",
        "text" => "Type text",
        "media" => "Play / pause",
        "volume" => "Volume",
        "microphone" => "Microphone",
        "system" => "Task Manager",
        "page" => "Open page",
        "back" => "Back",
        "home" => "Home",
        "windowhotkey" => "Window shortcut",
        "windowmove" => "Move window",
        "script" => "Run script",
        "spotify" => "Spotify",
        "smarthome" => "Studio lights",
        "midi" => "MIDI control",
        "http" => "Webhook",
        "delay" => "Delay",
        "plugin" => "Plugin action",
        _ => type,
    };

    private static string ActionIcon(string type) => type switch
    {
        "launch" => "launch",
        "url" => "website",
        "text" => "text",
        "media" => "play",
        "volume" => "volume",
        "microphone" => "microphone",
        "system" => "desktop",
        "page" => "folder",
        "back" => "back",
        "home" => "home",
        "windowhotkey" => "windowhotkey",
        "windowmove" => "windowmove",
        "script" => "script",
        "spotify" => "spotify",
        "smarthome" => "smarthome",
        "midi" => "midi",
        "http" => "cloud",
        "delay" => "delay",
        "plugin" => "plugin",
        _ => "hotkey",
    };

    private static IReadOnlyList<VirtualDeckPluginInfo> PreviewPlugins() =>
    [
        new VirtualDeckPluginInfo(
            "com.secondo.preview",
            "Studio Controls",
            "1.4.0",
            AppContext.BaseDirectory,
            "Stream Deck",
            [
                new VirtualDeckPluginActionInfo(
                    "toggle",
                    "Toggle studio mode",
                    string.Empty,
                    string.Empty),
                new VirtualDeckPluginActionInfo(
                    "scene",
                    "Switch scene",
                    string.Empty,
                    string.Empty),
            ]),
    ];

    private static MediaLayoutEditor CreateMediaWidgetEditor(string kind, VirtualDeckStorage storage)
    {
        string metric = kind switch
        {
            "arc" => "gpu.temperature",
            "bar" => "memory.usage",
            _ => "gpu.usage",
        };
        var widget = new MediaWidget
        {
            Kind = kind,
            Metric = metric,
            SecondaryMetric = kind == "dual-ring" ? "cpu.usage" : string.Empty,
            Title = kind == "text" ? string.Empty : "GPU",
            SecondaryTitle = kind == "dual-ring" ? "CPU" : string.Empty,
            Text = kind == "text" ? "Secondo" : string.Empty,
            ShowTitle = kind != "text",
            ShowLegend = kind == "dual-ring",
            ShowBorder = kind != "text",
            Color = "#56C8DA",
            SecondaryColor = "#9BC4D5",
            // Unset, as the component library makes it: the faint default track.
            TrackColor = string.Empty,
            Width = kind is "ring" or "dual-ring" ? 0.42 : 0.58,
            Height = kind is "bar" or "chart" ? 0.24 : 0.36,
            StrokeWidth = kind == "chart" ? 0.018 : 0.08,
            InnerStrokeWidth = 0.055,
            Style = new MediaWidgetStyle
            {
                Alignment = kind is "ring" or "dual-ring" or "arc"
                    ? "center"
                    : "left",
                CenterMetric = kind == "dual-ring"
                    ? "gpu.temperature"
                    : string.Empty,
                CenterLabel = kind == "dual-ring"
                    ? "GPU temperature"
                    : string.Empty,
                OuterLabel = "GPU usage",
            }.Normalized(kind),
            Thresholds =
            [
                new MediaWidgetThreshold { Value = 70, Color = "#FFB45E" },
                new MediaWidgetThreshold { Value = 88, Color = "#FF6B6B" },
            ],
        };
        var editor = new MediaLayoutEditor(
            new MediaLibraryStore(),
            new MediaLayout { Widgets = [widget] },
            1080,
            2400, storage);
        typeof(MediaLayoutEditor)
            .GetField(
                "_selectedWidgetId",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(editor, widget.Id);
        ((Expander)editor.FindName("WidgetCategory")).IsExpanded = true;
        typeof(MediaLayoutEditor)
            .GetField(
                "_previewMetrics",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(editor, new Dictionary<string, double>
            {
                ["gpu.usage"] = 73,
                ["gpu.temperature"] = 67,
                ["cpu.usage"] = 42,
                ["memory.usage"] = 61,
            });
        typeof(MediaLayoutEditor)
            .GetMethod(
                "UpdateLibraryAvailability",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, null);
        typeof(MediaLayoutEditor)
            .GetMethod(
                "RenderWidgetProperties",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, null);
        return editor;
    }

    private static void ConfigureMainWindow(MainWindow window, string state)
    {
        if (state == "empty")
        {
            return;
        }
        DisplayInfo[] displays =
        [
            new DisplayInfo(
                @"\\.\DISPLAY1",
                "MONITOR\\INTERNAL",
                "Integrated monitor",
                0,
                0,
                2560,
                1600,
                144,
                0,
                0,
                true,
                false),
            new DisplayInfo(
                @"\\.\DISPLAY9",
                "MONITOR\\SECONDO\\0001",
                "Secondo Display",
                2560,
                0,
                1200,
                1920,
                144,
                0,
                0,
                false,
                true),
        ];
        typeof(MainWindow)
            .GetField(
                "_displays",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(window, displays);
        var indices = (System.Collections.IDictionary)typeof(MainWindow)
            .GetField(
                "_ownedMonitorIndices",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        indices[displays[1].DeviceName] = 0;
        var paths = (System.Collections.IDictionary)typeof(MainWindow)
            .GetField(
                "_ownedMonitorDevicePaths",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        paths[0] = displays[1].MonitorDevicePath;

        if (state is "streaming" or "display-settings-live")
        {
            AddPreviewStream(window, displays[1]);
        }
        Invoke(window, "RenderDisplayTopology");
        switch (state)
        {
            case "display-settings":
            case "display-settings-live":
                Invoke(window, "OpenSettingsPanel", displays[1].DeviceName);
                if (state == "display-settings-live")
                {
                    // A real Wi-Fi sample, so the readout is drawn at its widest.
                    Type metricsType = typeof(MainWindow).GetNestedType("StreamMetrics", BindingFlags.NonPublic)!;
                    object sample = Activator.CreateInstance(metricsType,
                        [30.4, 144, 20.4, (double?)4.2, (double?)9.8, (double?)6.75, (double?)3.1, 12L, 0L, true])!;
                    Type kindType = typeof(MainWindow).GetNestedType("StreamStatusKind", BindingFlags.NonPublic)!;
                    Invoke(window, "SetStreamStatus", Enum.Parse(kindType, "Live"), "Streaming",
                        "LENOVO TB373FU · Wi-Fi", sample);
                }
                break;
            case "touchpad-settings":
                Invoke(window, "OpenTouchpadSettingsPanel");
                break;
            case "media-settings":
            {
                var panels = (System.Collections.IList)typeof(MainWindow)
                    .GetField(
                        "_mediaPanelPreferences",
                        BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(window)!;
                // Two panels, so the preview shows one card per panel.
                foreach (string name in new[] { "A71 portrait panel", "Desk clock" }
                             .Skip(panels.Count))
                {
                    panels.Add(new MediaPanelPreference
                    {
                        Name = name,
                        Width = 1080,
                        Height = 2400,
                    });
                }
                Invoke(window, "UpdateMediaPanelCards");
                string id = ((MediaPanelPreference)panels[0]!).Id;
                Invoke(window, "OpenMediaPanelSettingsPanel", id);
                break;
            }
            case "virtual-deck-settings":
                Invoke(window, "OpenVirtualDeckSettingsPanel");
                break;
        }
    }

    /// <summary>A panel whose copy of a saved layout has since been turned.
    /// The saved layout goes to a throwaway file: a window render's output
    /// is an image, so the usual store folder beside it cannot exist.</summary>
    private static MediaLayoutEditor DriftedMediaEditor()
    {
        MediaLayoutStore.TargetPath = Path.Combine(
            Path.GetTempPath(), "Secondo.DeckPreview", Guid.NewGuid().ToString("N") + ".json");
        SavedMediaLayout saved = new MediaLayoutStore().Save(
            null, "Desk clock", new MediaLayout());
        return new MediaLayoutEditor(
            new MediaLibraryStore(),
            saved.Layout with { LayoutId = saved.Id, Orientation = "landscape" },
            1080,
            2400);
    }

    private static void AddPreviewStream(
        MainWindow window,
        DisplayInfo display)
    {
        Type stateType = typeof(MainWindow).GetNestedType(
            "StreamProcessState",
            BindingFlags.NonPublic)!;
        Type transportType = typeof(MainWindow).GetNestedType(
            "DeviceTransport",
            BindingFlags.NonPublic)!;
        object transport = Enum.Parse(transportType, "Network");
        object state = Activator.CreateInstance(
            stateType,
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            args:
            [
                display.DeviceName,
                "Samsung SM-A715F",
                "R58N84B2E7D",
                "R58N84B2E7D",
                0,
                transport,
                "preview-session",
                System.Diagnostics.Process.GetCurrentProcess(),
            ],
            culture: null)!;
        stateType.GetProperty(
            "IsReady",
            BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(state, true);
        var streams = (System.Collections.IDictionary)typeof(MainWindow)
            .GetField(
                "_streamProcesses",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        streams[display.DeviceName] = state;
    }

    private static object? Invoke(
        object target,
        string name,
        params object?[] arguments) =>
        target.GetType().GetMethod(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(target, arguments);

    private static void RenderAuxiliaryWindow(string output, string name)
    {
        Window window = name switch
        {
            "settings" or "settings-about" => new SettingsDialog(
                new ApplicationPreferences(),
                "v1.0.0"),
            "add-mode" => new AddModeDialog(true, true, true, true),
            "pairing" => new PairingDialog(
                "Samsung SM-A715F",
                "724 913"),
            "prompt" => new TextPromptDialog(
                "Rename profile",
                "Profile name",
                "Apex controls"),
            "logs" => new LogViewerWindow(),
            "media-editor" or "media-editor-open" => new MediaLayoutEditor(
                new MediaLibraryStore(),
                new MediaLayout(),
                1080,
                2400),
            "media-editor-drifted" => DriftedMediaEditor(),
            "plugins" => new VirtualDeckPluginManagerWindow(),
            "plugins-installed" => new VirtualDeckPluginManagerWindow(
                PreviewPlugins()),
            "android-download" => new AndroidAppDownloadDialog(
                Path.GetFullPath(
                    "mobile/build/app/outputs/flutter-apk/app-release.apk")),
            "spotify-app" or "spotify-app-filled" or "spotify-app-error" or "spotify-app-small"
                or "spotify-app-unpaired" or "spotify-app-paired" or "spotify-app-pairing"
                => CreateSpotifyAppPreview(name),
            "smarthome-login-xiaomi" => new XiaomiQrLoginWindow(previewOnly: true),
            "smarthome-setup" => new SmartHomeSetupWindow(),
            "smarthome-login-switchbot" => new SmartHomeLoginWindow(
                SmartHomeLoginWindow.Target.SwitchBot,
                previewOnly: true),
            "plugin-inspector" => new StreamDeckPropertyInspectorWindow(
                new StreamDeckPropertyInspectorInfo(
                    Path.GetFullPath("README.md"),
                    0,
                    "com.secondo.preview",
                    "registerPropertyInspector",
                    "{}",
                    "{}"),
                previewOnly: true,
                actionName: "場景切換",
                pluginName: "Studio Controls"),
            "eyedropper" => MediaScreenColorPicker.CreatePreview(),
            "dialog-info" => SecondoDialog.CreatePreview(
                MessageBoxButton.OK,
                MessageBoxImage.Information),
            "dialog-warning" => SecondoDialog.CreatePreview(
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning),
            "dialog-error" => SecondoDialog.CreatePreview(
                MessageBoxButton.OK,
                MessageBoxImage.Error),
            "dialog-confirm" => SecondoDialog.CreatePreview(
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question),
            "dialog-update" => SecondoDialog.CreatePreview(
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                LocalizationManager.Text(
                    "無法透過 Wi-Fi 更新「samsung SM-A715F」。\n是否開啟 QR 下載視窗改用手動安裝？",
                    "“samsung SM-A715F” cannot be updated over Wi-Fi.\nOpen the QR download window to install it by hand?"),
                LocalizationManager.Text("更新 Android Secondo", "Update Android Secondo"),
                affirmativeLabel: LocalizationManager.Text("開啟下載", "Open download"),
                negativeLabel: LocalizationManager.Text("取消", "Cancel")),
            "dialog-long" => SecondoDialog.CreatePreview(
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                string.Join(Environment.NewLine, Enumerable.Repeat(
                    "The connection was interrupted. Check the local Wi-Fi connection and try again. Error 0x80131501.", 36))),
            _ when name.StartsWith(
                "media-widget-",
                StringComparison.Ordinal) => CreateMediaWidgetEditor(
                    name["media-widget-".Length..],
                    new VirtualDeckStorage(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, "media-preview-store"))),
            _ => throw new ArgumentOutOfRangeException(
                nameof(name),
                name,
                "Unknown auxiliary window."),
        };

        if (name == "media-editor-open")
            window.Loaded += (_, _) => { foreach (Expander category in AuditChildren(window).OfType<Expander>()) category.IsExpanded = true; };
        if (name == "settings-about")
            window.Loaded += (_, _) => AuditChildren(window).OfType<RadioButton>().Last().IsChecked = true;
        RenderWindow(output, window);
    }

    private static void RenderMainWindow(string output, string state)
    {
        var window = new MainWindow(true);
        ConfigureMainWindow(window, state);
        FrameworkElement content = (FrameworkElement)window.Content;
        window.Content = null;
        var frame = new Border
        {
            Width = window.Width,
            Height = window.Height,
            Background = new SolidColorBrush(
                Color.FromRgb(0x14, 0x16, 0x19)),
            Child = content,
        };
        TextElement.SetForeground(
            frame,
            new SolidColorBrush(Color.FromRgb(0xF0, 0xF3, 0xF5)));
        frame.Measure(new Size(window.Width, window.Height));
        frame.Arrange(new Rect(0, 0, window.Width, window.Height));
        frame.UpdateLayout();

        var bitmap = new RenderTargetBitmap(
            (int)window.Width,
            (int)window.Height,
            96,
            96,
            PixelFormats.Pbgra32);
        bitmap.Render(frame);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(
            Path.GetDirectoryName(Path.GetFullPath(output))!);
        using FileStream stream = File.Create(output);
        encoder.Save(stream);
        frame.Child = null;
        window.Close();
        Console.WriteLine(
            $"{output}  {bitmap.PixelWidth}x{bitmap.PixelHeight}");
    }

    private static void RenderWindow(string output, Window window, bool close = true)
    {
        window.ShowInTaskbar = false;
        window.Left = -4000;
        window.Top = -4000;
        window.Show();
        Pump();

        // RenderTargetBitmap walks the same visual tree the compositor is
        // drawing. Covers arrive from background tasks, so a tree that has
        // not finished its layout and render pass can be mutated underneath
        // the walk, which faults inside WPF's renderer rather than throwing.
        window.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { },
            System.Windows.Threading.DispatcherPriority.Render);
        Pump();
        window.UpdateLayout();

        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight),
            96,
            96,
            PixelFormats.Pbgra32);
        target.Render(window);
        if (Scenario.StartsWith("window-", StringComparison.Ordinal) || Scenario == "deck-transport")
            CaptureDialogGeometry(output, window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        Directory.CreateDirectory(
            Path.GetDirectoryName(Path.GetFullPath(output))!);
        using (FileStream file = File.Create(output))
        {
            encoder.Save(file);
        }
        if (close) window.Close();
        Console.WriteLine(
            $"{output}  {target.PixelWidth}x{target.PixelHeight}");
    }

    private static void ProfileImportSmoke()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "secondo-profile-" + Guid.NewGuid().ToString("N")
                + ".streamDeckProfile");
        try
        {
            using (FileStream file = File.Create(path))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                WriteJson(archive, "TEST.sdProfile/manifest.json", new
                {
                    Name = "Imported profile",
                    Version = "2.0",
                    Pages = new
                    {
                        Current = "11111111-1111-4111-8111-111111111111",
                        Pages = new[] { "11111111-1111-4111-8111-111111111111" },
                    },
                });
                WriteJson(
                    archive,
                    "TEST.sdProfile/Profiles/PAGE/manifest.json",
                    new
                    {
                        Controllers = new[]
                        {
                            new
                            {
                                Type = "Keypad",
                                Actions = new Dictionary<string, object>
                                {
                                    ["0,0"] = new
                                    {
                                        UUID = "com.elgato.streamdeck.system.hotkey",
                                        Settings = new
                                        {
                                            Hotkeys = new[]
                                            {
                                                new
                                                {
                                                    KeyCtrl = true,
                                                    KeyShift = false,
                                                    KeyOption = false,
                                                    KeyCmd = false,
                                                    VKeyCode = 65,
                                                },
                                            },
                                        },
                                        States = new[] { new { Title = "Select all" } },
                                    },
                                    ["1,0"] = new
                                    {
                                        UUID = "com.elgato.streamdeck.system.text",
                                        Settings = new { text = "hello", sendEnter = true },
                                        States = new[] { new { Title = "Type" } },
                                    },
                                    ["2,0"] = new
                                    {
                                        UUID = "com.elgato.streamdeck.multiactions.routine",
                                        Settings = new
                                        {
                                            Routine = new object[]
                                            {
                                                new
                                                {
                                                    UUID = "com.elgato.streamdeck.system.open",
                                                    Settings = new { path = "notepad.exe" },
                                                },
                                                new
                                                {
                                                    UUID = "com.elgato.streamdeck.multiactions.delay",
                                                    Settings = new { Delay = 125 },
                                                },
                                            },
                                            RoutineAlt = new object[]
                                            {
                                                new
                                                {
                                                    UUID = "com.elgato.streamdeck.system.website",
                                                    Settings = new { path = "https://example.com" },
                                                },
                                            },
                                        },
                                        States = new[]
                                        {
                                            new { Title = "On" },
                                            new { Title = "Off" },
                                        },
                                    },
                                },
                            },
                        },
                    });
            }

            VirtualDeckLayout layout = StreamDeckProfileImporter.Import(path);
            VirtualDeckButton[] buttons = layout.Pages.SelectMany(page => page.Buttons)
                .OrderBy(button => button.Column)
                .ToArray();
            // Each expectation separately, because "something is wrong" is not
            // a diagnosis. A single boolean over nine conditions tells you the
            // importer broke and nothing about where.
            var wrong = new List<string>();
            void Want(string what, object? actual, object? expected)
            {
                if (!Equals(actual, expected))
                {
                    wrong.Add(what + ": got " + (actual ?? "null")
                        + ", wanted " + (expected ?? "null"));
                }
            }

            Want("name", layout.Name, "Imported profile");
            Want("columns", layout.Columns, 3);

            // The importer rounds a sparse profile up to the smallest real
            // Stream Deck that holds it, so three keys in a row arrive as a
            // Mini rather than as a one-row sliver. This expected 1 and was
            // asserting against the behaviour the importer documents.
            Want("rows", layout.Rows, 2);
            Want("button count", buttons.Length, 3);
            if (buttons.Length == 3)
            {
                Want("first hotkey", buttons[0].Actions.Count > 0
                    ? buttons[0].Actions[0].Value : null, "CTRL+VK_41");
                Want("second action count", buttons[1].Actions.Count, 2);
                Want("third mode", buttons[2].ExecutionMode,
                    VirtualDeckButton.SwitchMode);
                Want("third action count", buttons[2].Actions.Count, 3);
                Want("third delay", buttons[2].Actions.Count > 1
                    ? buttons[2].Actions[1].Value : null, "125");
            }

            if (wrong.Count > 0)
            {
                throw new InvalidDataException(
                    "Stream Deck profile import is wrong:" + Environment.NewLine
                        + "    " + string.Join(
                            Environment.NewLine + "    ",
                            wrong));
            }
            Console.WriteLine("Stream Deck profile import smoke test passed.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteJson(
        ZipArchive archive,
        string name,
        object value)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using Stream output = entry.Open();
        JsonSerializer.Serialize(output, value);
    }

    /// <summary>The playlist picker, with rows that have no cover to load
    /// (the shape is what matters here, not the artwork).</summary>
    /// The pairing window as the person sees it while they compare six
    /// digits with the phone in their other hand. Rendered so the receiver's
    /// own pairing screen can be held against it.
    private static void Pairing(string output)
    {
        var window = new PairingDialog(
            Scenario == "pairing-long"
                ? "LENOVO TB373FU Living Room Windows Workstation 2026"
                : "LENOVO TB373FU", "123456")
        {
            ShowInTaskbar = false,
            Left = -4000,
            Top = -4000,
        };
        window.Show();
        Pump();
        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth * 2),
            (int)Math.Ceiling(window.ActualHeight * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        target.Render(window);
        var elements = new[] { "PairingHeader", "DeviceNameHost", "RequestText", "PairingCodeDigits", "RememberDeviceCheckBox", "PairButton", "CancelButton" }
            .Select(name =>
            {
                var element = (FrameworkElement)window.FindName(name);
                Point point = element.TranslatePoint(new Point(), window);
                return new { name, x = point.X, y = point.Y, width = element.ActualWidth, height = element.ActualHeight };
            }).ToArray();
        if (elements.Any(element => element.x < 0 || element.y < 0
            || element.x + element.width > window.ActualWidth + 1
            || element.y + element.height > window.ActualHeight + 1))
            throw new InvalidOperationException("A pairing control is outside the window.");
        File.WriteAllText(Path.ChangeExtension(output, ".json"), JsonSerializer.Serialize(new {
            source = "WPF production visual tree", width = window.ActualWidth, height = window.ActualHeight, elements }));
        CheckPairingMotion(window, target, output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using (FileStream file = File.Create(output))
        {
            encoder.Save(file);
        }
        window.Close();
        Console.WriteLine($"{output}  {target.PixelWidth}x{target.PixelHeight}");
    }

    private static void CheckPairingMotion(Window window, RenderTargetBitmap target, string output)
    {
        if (Scenario == "pairing-long")
        {
            var request = (FrameworkElement)window.FindName("RequestText");
            Point fixedBefore = request.TranslatePoint(new Point(), window);
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Pump();
            var marquee = (Decorator)((Border)window.FindName("DeviceNameHost")).Child;
            double offset = ((TranslateTransform)marquee.Child.RenderTransform).X;
            if (request.TranslatePoint(new Point(), window) != fixedBefore || offset >= -0.5)
                throw new InvalidOperationException("The pairing name must scroll without moving the request.");
            var moving = new RenderTargetBitmap(target.PixelWidth, target.PixelHeight, 192, 192, PixelFormats.Pbgra32);
            moving.Render(window);
            var movingEncoder = new PngBitmapEncoder();
            movingEncoder.Frames.Add(BitmapFrame.Create(moving));
            using FileStream movingFile = File.Create(Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output) + "-moving.png"));
            movingEncoder.Save(movingFile);
            Console.WriteLine($"PASS name offset {offset:F1}; request fixed at {fixedBefore}");
        }
    }

    private static void Picker(string output)
    {
        SpotifyClient.SpotifyPlaylist[] rows =
        [
            new("Hamilton (Original Broadway Cast Recording)",
                "spotify:album:1", string.Empty, "album", 0,
                "Original Broadway Cast"),
            new("\u4e0a\u73ed\u9017\u9663", "spotify:playlist:2",
                string.Empty, "playlist", 128, "bymin"),
            new("Focus", "spotify:playlist:3", string.Empty, "playlist", 42,
                "Spotify"),
            new("EPIC: The Ithaca Saga", "spotify:album:4", string.Empty,
                "album", 0, "Jorge Rivera-Herrans"),
            new("\u9a0e\u8eca\u6e05\u55ae", "spotify:playlist:5",
                string.Empty, "playlist", 1, "bymin"),
        ];
        RenderWindow(new VirtualDeckPlaylistWindow(rows), output);
    }

    private static void RenderWindow(Window window, string output)
    {
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -4000;
        window.Top = -4000;
        window.Show();
        Pump();
        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth * 2),
            (int)Math.Ceiling(window.ActualHeight * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        target.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using (FileStream file = File.Create(output))
        {
            encoder.Save(file);
        }
        window.Close();
        Console.WriteLine($"{output}  {target.PixelWidth}x{target.PixelHeight}");
    }

    private static void Render(string output)
    {
        VirtualDeckLayout layout = Layout();
        object window = Activator.CreateInstance(
            typeof(VirtualDeckOverlayWindow),
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null,
            [layout],
            null)!;
        var view = (Window)window;
        view.ShowInTaskbar = false;
        view.Left = -4000;
        view.Top = -4000;

        // Stop the live poll walking over the state we are about to set.
        foreach (string name in new[] { "_profileTimer" })
        {
            if (Field(name)?.GetValue(window)
                is System.Windows.Threading.DispatcherTimer timer)
            {
                timer.Stop();
            }
        }
        view.Show();
        (Field("_spotifyObservation")?.GetValue(window) as System.Threading.CancellationTokenSource)?.Cancel();
        Pump();

        MethodInfo apply = typeof(VirtualDeckOverlayWindow).GetMethod(
            "ApplyState",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        string art = Cover();
        foreach (VirtualDeckButton key in layout.Pages[0].Buttons)
        {
            VirtualDeckState state = key.Value switch
            {
                "nowPlaying" => Scenario switch
                {
                    "paused" => new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Enabled = true,
                        Active = false,
                        Title = "Around the World",
                        Subtitle = "Daft Punk",
                        IconData = art,
                        Progress = 0.42,
                    },
                    "idle" => new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Enabled = false,
                        Active = false,
                        Title = "Spotify 未播放",
                        Progress = -1,
                    },
                    "offline" => new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Enabled = false,
                        Active = false,
                        Title = "尚未連接 Spotify",
                        Progress = -1,
                    },
                    _ => new VirtualDeckState
                    {
                        ButtonId = key.Id,
                        Enabled = true,
                        Active = true,
                        Title = "Around the World",
                        Subtitle = "Daft Punk",
                        IconData = art,
                        Progress = 0.42,
                    },
                },
                "playPause" => new VirtualDeckState
                {
                    ButtonId = key.Id,
                    Enabled = true,
                    Active = true,
                },
                "shuffle" => new VirtualDeckState
                {
                    ButtonId = key.Id,
                    Enabled = true,
                    Active = true,
                },
                _ => new VirtualDeckState
                {
                    ButtonId = key.Id,
                    Enabled = true,
                },
            };
            if (Scenario is not "offline")
            {
                bool playing = Scenario is not ("paused" or "idle" or "spotify-controls-off");
                var snapshot = new SpotifyClient.SpotifySnapshot(playing,
                    Scenario == "idle" ? string.Empty : "Around the World", "Daft Punk", art,
                    Scenario == "idle" ? -1 : .42, playing, playing, "track1",
                    "spotify:playlist:37i9dQZF1DX0XUsuxWHRQd", playing ? "track" : "off", 73);
                state = SpotifyClient.StateForButton(key, snapshot, playing);
            }
            if (Scenario.StartsWith("spotify-startup", StringComparison.Ordinal))
            {
                bool waiting = Scenario == "spotify-startup";
                if (key.Value == "volume")
                    state = SpotifyClient.StateForButton(key, new SpotifyClient.SpotifySnapshot(true,
                        "Around the World", "Daft Punk", art, .42, false, false, "track1",
                        Volume: waiting ? -1 : 72, VolumeQuality: waiting ? "unknown" : "confirmed",
                        VolumeSupported: !waiting), false);
                if (key.Control == VirtualDeckButton.TrackListControl)
                    state = new VirtualDeckState { ButtonId = key.Id, Enabled = true, StateKnown = !waiting,
                        TrackList = new VirtualDeckTrackListState { Message = waiting ? "loading" : "",
                            Rows = waiting ? [] : [
                                new() { Id = "one", Uri = "spotify:track:one", Title = "Around the World", Artist = "Daft Punk", Current = true, Playing = true },
                                new() { Id = "two", Uri = "spotify:track:two", Title = "Digital Love", Artist = "Daft Punk" },
                                new() { Id = "three", Uri = "spotify:track:three", Title = "Something About Us", Artist = "Daft Punk" } ] } };
            }
            apply.Invoke(window, [state]);
        }
        Pump();

        var target = new RenderTargetBitmap(
            (int)Math.Ceiling(view.ActualWidth * 2),
            (int)Math.Ceiling(view.ActualHeight * 2),
            192,
            192,
            PixelFormats.Pbgra32);
        target.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(target));
        using (FileStream file = File.Create(output))
        {
            encoder.Save(file);
        }
        view.Close();
        Console.WriteLine($"{output}  {target.PixelWidth}x{target.PixelHeight}");
    }

    private static FieldInfo? Field(string name)
    {
        return typeof(VirtualDeckOverlayWindow).GetField(
            name,
            BindingFlags.Instance | BindingFlags.NonPublic);
    }

    private static void Pump()
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        for (int i = 0; i < 4; i++)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            // A continuously updating window can starve ContextIdle. Bound
            // each pump so fixture deadlines can still report a real failure.
            using var deadline = new System.Threading.Timer(_ => dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Send,
                new Action(() => frame.Continue = false)), null, 20,
                System.Threading.Timeout.Infinite);
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }

    /// <summary>A stand-in album cover, so the key has something to show.</summary>
    private static string Cover()
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.DrawRectangle(
                new LinearGradientBrush(
                    Color.FromRgb(0xE8, 0x4A, 0x2F),
                    Color.FromRgb(0x2B, 0x1B, 0x8A),
                    45),
                null,
                new Rect(0, 0, 300, 300));
            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)),
                null,
                new Point(150, 150),
                96,
                96);
            context.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x12)),
                null,
                new Point(150, 150),
                26,
                26);
        }
        var bitmap = new RenderTargetBitmap(300, 300, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return Convert.ToBase64String(stream.ToArray());
    }

    private static VirtualDeckLayout Layout()
    {
        if (Scenario.StartsWith("spotify-startup", StringComparison.Ordinal))
        {
            var list = Key("Tracks", "spotifylist", "trackList", 3, 0, 3, 3);
            list.Control = VirtualDeckButton.TrackListControl;
            var volume = Key("volume", "spotifyvolume", "volume", 6, 0, 1, 3);
            volume.Control = VirtualDeckButton.FaderControl;
            var startupPage = new VirtualDeckPage { Name = "Spotify", Buttons = [
                Key("Now playing", "spotifynow", "nowPlaying", 0, 0, 3, 2),
                Key("Previous", "previous", "previous", 0, 2, 1, 1),
                Key("Play / pause", "play", "playPause", 1, 2, 1, 1),
                Key("Next", "next", "next", 2, 2, 1, 1), list, volume ] };
            var startupProfile = new VirtualDeckProfile { Name = "Default", Pages = [startupPage] };
            return new VirtualDeckLayout { Columns = 7, Rows = 3, Pages = [startupPage], Profiles = [startupProfile], DefaultProfileId = startupProfile.Id };
        }
        if (Scenario.StartsWith("spotify-controls", StringComparison.Ordinal))
            return SpotifyControlsLayout();
        var page = new VirtualDeckPage { Name = "Spotify" };
        page.Buttons.Add(Key("Spotify now playing", "spotifynow", "nowPlaying",
            0, 0, 3, 2));
        page.Buttons.Add(Key("Spotify now playing", "spotifynow", "nowPlaying",
            3, 0, 2, 1));
        page.Buttons.Add(Key("Spotify now playing", "spotifynow", "nowPlaying",
            3, 1, 1, 1));
        page.Buttons.Add(Key("Spotify play / pause", "play", "playPause",
            4, 1, 1, 1));
        VirtualDeckButton knob = Key("App volume", "appvolume", "set",
            0, 2, 1, 1);
        knob.Control = VirtualDeckButton.DialControl;
        knob.ShowTitle = true;
        page.Buttons.Add(knob);
        VirtualDeckButton wide = Key("Hue", "bulb", "brightness", 1, 2, 2, 1);
        wide.Control = VirtualDeckButton.DialControl;
        wide.ShowTitle = true;
        page.Buttons.Add(wide);
        VirtualDeckButton fader = Key("Spotify", "spotifyvolume", "volume",
            3, 2, 1, 1);
        fader.Control = VirtualDeckButton.FaderControl;
        fader.ShowTitle = true;
        page.Buttons.Add(fader);
        VirtualDeckButton tall = Key("Volume", "appvolume", "set",
            4, 2, 1, 1);
        tall.Control = VirtualDeckButton.FaderControl;
        page.Buttons.Add(tall);
        var profile = new VirtualDeckProfile { Name = "Preview" };
        profile.Pages.Add(page);
        var layout = new VirtualDeckLayout
        {
            Name = "Preview",
            Columns = 5,
            Rows = 3,
        };
        layout.Pages.Add(page);
        layout.Profiles.Add(profile);
        layout.DefaultProfileId = profile.Id;
        return layout;
    }

    private static VirtualDeckLayout SpotifyControlsLayout()
    {
        var page = new VirtualDeckPage { Name = "Spotify" };
        var controls = new[]
        {
            ("Previous", "previous", "previous"), ("Next", "next", "next"),
            ("Play / pause", "play", "playPause"), ("Save", "spotifylike", "like"),
            ("Shuffle", "spotifyshuffle", "shuffle"), ("Repeat", "spotifyrepeat", "repeat"),
            ("Volume up", "volumeup", "volumeUp"), ("Volume down", "volumedown", "volumeDown"),
            ("Seek back", "seekback", "seekBack"), ("Seek forward", "seekforward", "seekForward"),
        };
        for (int i = 0; i < controls.Length; i++)
            page.Buttons.Add(Key(controls[i].Item1, controls[i].Item2, controls[i].Item3, i % 6, i / 6, 1, 1));
        VirtualDeckButton playlist = Key("Playlist", "spotifylist", "play", 4, 1, 2, 1);
        playlist.Actions[0].Settings["uri"] = "spotify:playlist:37i9dQZF1DX0XUsuxWHRQd";
        page.Buttons.Add(playlist);
        page.Buttons.Add(Key("Now playing", "spotifynow", "nowPlaying", 0, 2, 1, 1));
        page.Buttons.Add(Key("Now playing", "spotifynow", "nowPlaying", 1, 2, 2, 1));
        page.Buttons.Add(Key("Now playing", "spotifynow", "nowPlaying", 3, 2, 2, 2));
        VirtualDeckButton volume = Key("Spotify volume", "spotifyvolume", "volume", 5, 2, 1, 2);
        volume.Control = VirtualDeckButton.FaderControl;
        page.Buttons.Add(volume);
        var profile = new VirtualDeckProfile { Name = "Preview", Pages = [page] };
        return new VirtualDeckLayout
        {
            Name = "Preview", Columns = 6, Rows = 4, Pages = [page], Profiles = [profile], DefaultProfileId = profile.Id,
        };
    }

    private static VirtualDeckButton Key(
        string title,
        string icon,
        string value,
        int column,
        int row,
        int columnSpan,
        int rowSpan)
    {
        var key = new VirtualDeckButton
        {
            Title = title,
            ShowTitle = false,
            Icon = icon,
            Color = "#1DB954",
            Action = "spotify",
            Value = value,
            Column = column,
            Row = row,
            ColumnSpan = columnSpan,
            RowSpan = rowSpan,
        };
        key.Actions.Add(new VirtualDeckAction { Type = "spotify", Value = value });
        return key;
    }
}
