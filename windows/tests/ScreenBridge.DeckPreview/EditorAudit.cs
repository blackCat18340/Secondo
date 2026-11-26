using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void AuditEditor(string output)
    {
        Directory.CreateDirectory(output);
        SmartHomeText.UseEnglish = LocalizationManager.CurrentLanguage == LocalizationManager.English;
        string[] types = ["Color Bulb", "Plug Mini (US)", "Bot", "Curtain3", "Meter", "Lock", "Humidifier", "Robot Vacuum Cleaner S10", "Ceiling Light", "Strip Light", "Blind Tilt", "Motion Sensor", "Contact Sensor"];
        SmartHome.SeedForPreview(types.Select(SmartHomeFixtures.SwitchBot)
            .Concat(new[] { "Air Conditioner", "TV", "Fan", "Light" }.Select(SmartHomeFixtures.Infrared)).ToArray());
        var layout = new VirtualDeckLayout { Columns = 8, Rows = 5,
            Pages = [new VirtualDeckPage { Name = "Main" }, new VirtualDeckPage { Name = "Tools" }] };
        var editor = new VirtualDeckEditor(layout, "Samsung SM-A715F", 2400, 1080)
        { Width = 1380, Height = 840, ShowInTaskbar = false, Left = -4000, Top = -4000 };
        editor.Show();
        Pump();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
        var definitions = ((IEnumerable)typeof(VirtualDeckEditor).GetField("_libraryActions", flags)!.GetValue(editor)!).Cast<object>().ToArray();
        var factory = typeof(VirtualDeckEditor).GetMethod("CreateButton", flags)!;
        var select = typeof(VirtualDeckEditor).GetField("_selected", flags)!;
        var editorLayout = (VirtualDeckLayout)typeof(VirtualDeckEditor).GetField("_layout", flags)!.GetValue(editor)!;
        var inspector = typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!;
        var deck = typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!;
        // Components are always visible; there is no workspace tab.
        var scroll = (ScrollViewer)editor.FindName("KeyInspectorScroll");
        var reports = new List<object>();
        var strips = new List<(string Id, BitmapSource Bitmap)>();
        var expandedTypes = new HashSet<string>();
        var cases = definitions.Select(definition => ((string)definition.GetType().GetProperty("Id")!.GetValue(definition)!, (string?)null)).ToList();
        foreach (SmartHomeDevice device in SmartHome.Known)
            foreach (SmartHomeCapability capability in device.AvailableCapabilities)
            {
                string id = VirtualDeckEditor.SmartHomePrefix + device.Id + "#" + capability.Id;
                cases.Add((id, null));
                if (capability.Control == SmartHomeControl.Level && !capability.IsColour)
                    foreach (string operation in new[] { "set", "increase", "decrease" }) cases.Add((id, operation));
            }
        int checks = 0;
        foreach (var (id, operation) in cases)
        {
            var button = (VirtualDeckButton)factory.Invoke(editor, [id])!;
            var size = ((int Columns, int Rows))typeof(VirtualDeckEditor).GetMethod("LibraryButtonSize", flags)!.Invoke(editor, [id])!;
            if (!id.StartsWith(VirtualDeckEditor.SmartHomePrefix)) { button.ColumnSpan = size.Columns; button.RowSpan = size.Rows; }
            else size = (button.ColumnSpan, button.RowSpan);
            if (operation != null)
            {
                button.Actions[0].Settings["operation"] = operation;
                SmartHomeCapability capability = SmartHome.Known
                    .SelectMany(device => device.AvailableCapabilities.Select(capability => (device, capability)))
                    .First(entry => VirtualDeckEditor.SmartHomePrefix + entry.device.Id + "#" + entry.capability.Id == id).capability;
                button.Actions[0].Settings["amount"] = operation == "set"
                    ? capability.Format(Math.Clamp(25, capability.Minimum, capability.Maximum)) : "1";
                button.Actions[0].Value = operation;
                button.Control = VirtualDeckButton.KeyControl;
            }
            page.Buttons.Clear();
            button.Column = button.Row = 0;
            page.Buttons.Add(button);
            select.SetValue(editor, button);
            deck.Invoke(editor, null);
            inspector.Invoke(editor, null);
            typeof(VirtualDeckEditor).GetMethod("KeyActions_Click", flags)!.Invoke(editor, [editor, new RoutedEventArgs(Button.ClickEvent)]);
            var sizeWidth = (TextBox)editor.FindName("ButtonWidthTextBox");
            var sizeHeight = (TextBox)editor.FindName("ButtonHeightTextBox");
            var resize = typeof(VirtualDeckEditor).GetMethod("ApplyButtonDimensions", flags)!;
            sizeWidth.Text = "3"; sizeHeight.Text = "2"; resize.Invoke(editor, null);
            if (button.ColumnSpan != 3 || button.RowSpan != 2) throw new InvalidOperationException("Manual size failed: " + id);
            typeof(VirtualDeckEditor).GetMethod("ApplyInspector", flags)!.Invoke(editor, null);
            if (button.ColumnSpan != 3 || button.RowSpan != 2) throw new InvalidOperationException("Inspector reset manual size: " + id);
            sizeWidth.Text = "0"; resize.Invoke(editor, null);
            if (button.ColumnSpan != 3 || ((TextBlock)editor.FindName("ButtonSizeErrorText")).Visibility != Visibility.Visible)
                throw new InvalidOperationException("Invalid size accepted: " + id);
            var neighbour = new VirtualDeckButton { Column = 3 };
            page.Buttons.Add(neighbour);
            sizeWidth.Text = "4"; resize.Invoke(editor, null);
            if (button.ColumnSpan != 3 || ((TextBlock)editor.FindName("ButtonSizeErrorText")).Visibility != Visibility.Visible)
                throw new InvalidOperationException("Overlapping size accepted: " + id);
            page.Buttons.Remove(neighbour);
            sizeWidth.Text = size.Columns.ToString(); sizeHeight.Text = size.Rows.ToString(); resize.Invoke(editor, null);
            if (button.Actions[0].Type is "system" or "media" or "volume" or "microphone" or "windowmove" or "spotify" or "midi" or "appvolume" or "brightness")
            {
                var choices = (ComboBox)editor.FindName("ActionChoiceComboBox");
                if (choices.IsVisible && !Equals(choices.SelectedValue, button.Actions[0].Value))
                    throw new InvalidOperationException("Operation selection differs from action: " + id);
            }
            if (((TextBlock)editor.FindName("ActionsEmptyText")).IsVisible) throw new InvalidOperationException("Empty hint is visible for " + id);
            if (id.StartsWith(VirtualDeckEditor.SmartHomePrefix))
            {
                // Drawn as the glyph, a smart-home key's colour has to read on the dark LCD.
                if (button.Color.Equals("#FF1F4E63", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Smart-home key made in the unreadable dark tint: " + id);
                // A white/colour key's title is its mode: always shown, and the switch says so.
                var showTitle = (CheckBox)editor.FindName("ShowTitleCheckBox");
                bool modeKey = id.EndsWith("#" + SmartHomeCapabilities.LightModeId, StringComparison.Ordinal);
                if (modeKey != (showTitle.IsChecked == true && !showTitle.IsEnabled))
                    throw new InvalidOperationException("Show-title switch misstates the title of " + id);
                bool offered = ((Button)editor.FindName("AddLightModeButton")).Visibility == Visibility.Visible;
                if (modeKey && offered)
                    throw new InvalidOperationException("White/colour key offers to add itself: " + id);
            }
            VirtualDeckButton copy = JsonSerializer.Deserialize<VirtualDeckButton>(JsonSerializer.Serialize(button))!;
            if (copy.ColumnSpan != button.ColumnSpan || copy.RowSpan != button.RowSpan || copy.Control != button.Control
                || copy.Actions[0].Value != button.Actions[0].Value || !copy.Actions[0].Settings.OrderBy(p => p.Key).SequenceEqual(button.Actions[0].Settings.OrderBy(p => p.Key)))
                throw new InvalidOperationException("Serialization lost component settings: " + id);
            checks += 7;
            editor.UpdateLayout();
            Pump();
            var content = (FrameworkElement)scroll.Content;
            content.Measure(new Size(scroll.ActualWidth, double.PositiveInfinity));
            int height = (int)Math.Ceiling(content.DesiredSize.Height);
            int width = (int)Math.Ceiling(scroll.ActualWidth);
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            string? rawLabel = AuditChildren(content).OfType<TextBlock>().Where(t => t.IsVisible)
                .Select(t => t.Text).FirstOrDefault(t => t.Contains("Choice {") || t.Contains("ScreenBridge.Protocol.") || t.Contains("System.Windows.Controls."));
            if (rawLabel != null) throw new InvalidOperationException("Raw type name in inspector " + id + ": " + rawLabel);
            BitmapSource bitmap = CaptureAuditElement(content, width, height);
            string caseName = id + (operation == null ? "" : "." + operation);
            string safe = string.Concat(caseName.Select(c => char.IsLetterOrDigit(c) || c == '.' ? c : '_'));
            SaveAuditBitmap(Path.Combine(output, safe + ".png"), bitmap);
            strips.Add((caseName, bitmap));
            reports.Add(new { id, button.Control, button.ColumnSpan, button.RowSpan,
                action = button.Actions.FirstOrDefault()?.Type, width, height,
                labels = AuditChildren(content).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).Where(t => t.Length > 0).ToArray(),
                pickers = AuditChildren(content).OfType<ComboBox>().Where(c => c.IsVisible).Select(c => new { c.Name, count = c.Items.Count, value = c.SelectedValue?.ToString() }).ToArray() });
            if (expandedTypes.Add(button.Actions[0].Type))
            {
                var expanders = AuditChildren(content).OfType<Expander>().Where(e => e.IsVisible).ToArray();
                foreach (var expander in expanders) expander.IsExpanded = true;
                Pump();
                content.Measure(new Size(width, double.PositiveInfinity));
                int expandedHeight = (int)Math.Ceiling(content.DesiredSize.Height);
                content.Arrange(new Rect(0, 0, width, expandedHeight)); content.UpdateLayout();
                SaveAuditBitmap(Path.Combine(output, "advanced-" + button.Actions[0].Type + ".png"), CaptureAuditElement(content, width, expandedHeight));
                foreach (var expander in expanders) expander.IsExpanded = false;
            }
        }
        var switchButton = (VirtualDeckButton)factory.Invoke(editor, ["multiActionSwitch"])!;
        page.Buttons.Clear(); page.Buttons.Add(switchButton);
        select.SetValue(editor, switchButton);
        inspector.Invoke(editor, null); Pump();
        if (((TextBox)editor.FindName("ActionValueTextBox")).IsVisible)
            throw new InvalidOperationException("Unconfigured action exposes a useless value field.");
        void ChoosePreset()
        {
            // Each press has its own add row inside the list; this takes the
            // single-press one, which is where the audit's key works.
            var list = (ListBox)editor.FindName("ActionsListBox");
            Pump(); list.UpdateLayout();
            object row = list.Items.Cast<object>()
                .Where(entry => entry.GetType().Name == "ActionAddRow")
                .First(entry => (string)entry.GetType()
                    .GetProperty("Press", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(entry)! == "single");
            var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            var add = Descendants(container).OfType<Button>().First();
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            // The menu asks what to add; how it is pressed is a property of
            // the row afterwards, so categories are the top level.
            var item = add.ContextMenu.Items.OfType<MenuItem>()
                .SelectMany(category => category.Items.OfType<MenuItem>())
                .Single(choice => choice.Tag?.GetType().GetProperty("Preset")?.GetValue(choice.Tag) is { } definition
                    && (string)definition.GetType().GetProperty("Id")!.GetValue(definition)! == "media.playPause");
            add.ContextMenu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump();
        }
        ChoosePreset();
        if (switchButton.Actions.Count != 2 || switchButton.Actions[0].Type != "media"
            || switchButton.Actions[0].Condition?.Type != "active")
            throw new InvalidOperationException("Adding a preset must fill the selected switch slot and preserve its condition.");
        // Index 1 used to be the second action; the list now opens with a
        // group heading, so the slot is picked by what it is.
        var actionList = (ListBox)editor.FindName("ActionsListBox");
        actionList.SelectedItem = actionList.Items.Cast<object>()
            .Where(entry => entry.GetType().Name == "ActionListEntry").ElementAt(1);
        Pump();
        ChoosePreset();
        if (switchButton.Actions.Count != 2 || switchButton.Actions[1].Type != "media"
            || switchButton.Actions[1].Condition?.Type != "inactive")
            throw new InvalidOperationException("Adding a preset did not preserve the second switch slot.");
        foreach (string group in new[] { "General", "Media", "System", "Navigation", "Monitoring", "Obs", "Spotify", "SmartHome", "Automation", "Sound" })
        {
            if (group == "Sound")
            {
                editorLayout.Assets.Add(new VirtualDeckAsset { Id = "audit-sound", DisplayName = "Notification", Mime = "audio/wav", Path = "notification.wav" });
                typeof(VirtualDeckEditor).GetMethod("RefreshSoundLibrary", flags)!.Invoke(editor, null);
                Pump();
            }
            var original = (ItemsControl)editor.FindName(group + "LibraryItems");
            if (original.Items.Count == 0) throw new InvalidOperationException("Library failed to load: " + group);
            var library = new ItemsControl { Width = 240, ItemsSource = original.ItemsSource, Style = original.Style, Resources = editor.Resources };
            var frame = new Border { Width = 240, Background = new SolidColorBrush(Color.FromRgb(24, 29, 32)), Child = library };
            var libraryWindow = new Window { Content = frame, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -5000, Top = -5000 };
            libraryWindow.Show(); Pump();
            frame.Measure(new Size(240, double.PositiveInfinity));
            var wanted = frame.DesiredSize;
            frame.Arrange(new Rect(new Point(0, 0), wanted));
            frame.UpdateLayout();
            checks += CheckLibraryRows(library);
            SaveAuditBitmap(Path.Combine(output, "library-" + group.ToLowerInvariant() + ".png"),
                CaptureAuditElement(frame, (int)Math.Ceiling(wanted.Width), (int)Math.Ceiling(wanted.Height)));
            libraryWindow.Close();
        }
        for (int i = 0; i < strips.Count; i += 4)
        {
            var batch = strips.Skip(i).Take(4).ToArray();
            int h = batch.Max(item => item.Bitmap.PixelHeight) + 36;
            int w = batch.Sum(item => item.Bitmap.PixelWidth + 16);
            var drawing = new DrawingVisual();
            using (DrawingContext dc = drawing.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24, 29, 32)), null, new Rect(0, 0, w, h));
                int x = 8;
                foreach (var item in batch)
                {
                    dc.DrawText(new FormattedText(item.Id, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 11, Brushes.White, 1), new Point(x, 8));
                    dc.DrawImage(item.Bitmap, new Rect(x, 32, item.Bitmap.PixelWidth, item.Bitmap.PixelHeight));
                    x += item.Bitmap.PixelWidth + 16;
                }
            }
            var sheet = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            sheet.Render(drawing);
            SaveAuditBitmap(Path.Combine(output, $"sheet-{i / 4 + 1:00}.png"), sheet);
        }
        File.WriteAllText(Path.Combine(output, "coverage.json"), JsonSerializer.Serialize(reports, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(output, "result.txt"), $"PASS: {definitions.Length} library entries, {strips.Count} inspector variants, {checks} size/selection checks.\n");
        Console.WriteLine($"PASS: rendered {strips.Count} actual library components, complete inspectors and {Math.Ceiling(strips.Count / 4d)} review sheets.");
        editor.Close();
    }

    private static int CheckLibraryRows(ItemsControl library)
    {
        int checks = 0;
        // Design D's list: 36 px rows, 2 px apart.
        double previousBottom = -2;
        foreach (Button row in AuditChildren(library).OfType<Button>())
        {
            Point origin = row.TransformToAncestor(library).Transform(new Point());
            if (Math.Abs(origin.X) > 1 || Math.Abs(row.ActualWidth - library.ActualWidth) > 1
                || origin.Y < previousBottom + 1.5 || row.ActualHeight < 36)
                throw new InvalidOperationException("Library entries must be full-width, single-column rows.");
            TextBlock label = AuditChildren(row).OfType<TextBlock>().Single();
            if (label.FontSize < 13 || label.ActualHeight + 1 < label.DesiredSize.Height
                || row.ToolTip == null || !row.Focusable)
                throw new InvalidOperationException("Library labels must be readable and available by keyboard.");
            previousBottom = origin.Y + row.ActualHeight;
            checks += 2;
        }
        return checks;
    }

    private static IEnumerable<DependencyObject> AuditChildren(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (DependencyObject nested in AuditChildren(child)) yield return nested;
        }
    }

    private static BitmapSource CaptureAuditElement(FrameworkElement element, int width, int height)
    {
        var target = new RenderTargetBitmap(Math.Max(1, width), Math.Max(1, height), 96, 96, PixelFormats.Pbgra32);
        target.Render(element);
        return target;
    }

    private static void SaveAuditBitmap(string path, BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
