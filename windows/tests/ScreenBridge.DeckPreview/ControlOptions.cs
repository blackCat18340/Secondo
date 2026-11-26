using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void RenderControlOptions(string output)
    {
        Directory.CreateDirectory(output);
        SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        var bulb = SmartHomeFixtures.SwitchBot("Color Bulb") with { Name = "Desk lamp", IsOn = true, LightMode = "white" };
        SmartHome.SeedForPreview([bulb]);
        var editor = new VirtualDeckEditor(new VirtualDeckLayout { Columns = 8, Rows = 5,
            Pages = [new VirtualDeckPage { Name = "Main" }] }, "Samsung SM-A715F", 2400, 1080)
        { Width = 1380, Height = 840, Left = -4000, Top = -4000, ShowInTaskbar = false, ShowActivated = false };
        editor.Show(); Pump();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(VirtualDeckEditor);
        var page = (VirtualDeckPage)type.GetField("_page", flags)!.GetValue(editor)!;
        var selected = type.GetField("_selected", flags)!;
        var inspect = type.GetMethod("UpdateInspector", flags)!;
        var render = type.GetMethod("RenderDeck", flags)!;
        var add = type.GetMethod("TryAddLibraryButton", flags)!;
        var definitions = ((IEnumerable)type.GetField("_libraryActions", flags)!.GetValue(editor)!).Cast<object>();
        string[] ids = definitions.Select(item => (string)item.GetType().GetProperty("Id")!.GetValue(item)!).ToArray();
        if (ids.Any(id => id.StartsWith("dial.") || id.StartsWith("fader."))) throw new InvalidOperationException("Library still exposes control shapes.");
        var operations = (ComboBox)editor.FindName("ControlOperationComboBox");
        // Components are always visible; there is no workspace tab.
        VirtualDeckButton Add(string id)
        {
            if (((Grid)editor.FindName("KeyActionsOverlay")).IsVisible)
                type.GetMethod("CloseEditorSheet_Click", flags)!.Invoke(editor, [editor, new RoutedEventArgs(Button.ClickEvent)]);
            page.Buttons.Clear();
            if (!(bool)add.Invoke(editor, [id, null, null])!) throw new InvalidOperationException("Cannot add " + id);
            Pump();
            ((Button)editor.FindName("KeyActionsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            return page.Buttons[0];
        }
        int checkedOperations = 0;
        foreach (string id in new[] { "appvolume.set", "volume.set", "brightness.set", "spotify.volume", "midi.cc" })
        {
            VirtualDeckButton key = Add(id);
            if (!((FrameworkElement)editor.FindName("ControlOperationPanel")).IsVisible) throw new InvalidOperationException("Missing operation selector: " + id);
            if (id != "midi.cc" && (key.Control != "fader" || key.ColumnSpan != 1 || key.RowSpan != 2))
                throw new InvalidOperationException("New value control does not default to a slider: " + id);
            key.ColumnSpan = 3; key.RowSpan = 2;
            key.Icon = "asset:custom"; key.Title = "Custom label";
            key.Actions[0].Settings["customSetting"] = "keep";
            var choices = ((IEnumerable)operations.ItemsSource).Cast<object>()
                .Select(item => (string)item.GetType().GetProperty("Value")!.GetValue(item)!).ToArray();
            foreach (string operation in choices)
            {
                key.ColumnSpan = 3; key.RowSpan = 2;
                operations.SelectedValue = operation; Pump();
                if (operations.SelectedValue as string != operation) throw new InvalidOperationException("Operation choice disappeared: " + id + "/" + operation);
                if (key.Control != (operation is "fader" or "dial" ? operation : "key")) throw new InvalidOperationException("Incorrect control: " + id + "/" + operation);
                // A knob is round, so it squares up to its shorter side;
                // everything else keeps the size it had.
                bool sized = operation == "dial" ? key.ColumnSpan == 2 && key.RowSpan == 2 : key.ColumnSpan == 3 && key.RowSpan == 2;
                if (!sized || key.Title != "Custom label" || key.Icon != "asset:custom"
                    || key.Actions[0].Settings["customSetting"] != "keep") throw new InvalidOperationException("Control choice lost existing settings.");
                if (key.Actions[0].Type == "spotify" && key.Actions[0].Value != "volume") throw new InvalidOperationException("Spotify volume became a different action.");
                if (key.Actions[0].Type == "midi" && key.Actions[0].Value != "cc") throw new InvalidOperationException("MIDI CC became a different action.");
                checkedOperations++;
            }
            key.Icon = id == "spotify.volume" ? "spotifyvolume" : id == "midi.cc" ? "midi" : id.StartsWith("appvolume") ? "appvolume" : id == "volume.set" ? "volumeup" : "brightness";
            key.Title = ""; operations.SelectedValue = "fader"; Pump();
            SaveAuditBitmap(Path.Combine(output, id + ".png"), CaptureAuditElement(editor, 1380, 840));
        }
        foreach (string id in new[] { "media.playPause", "spotify.playPause", "midi.note", "system.lock" })
        {
            Add(id);
            if (((FrameworkElement)editor.FindName("ControlOperationPanel")).IsVisible) throw new InvalidOperationException("Invalid continuous option offered: " + id);
        }
        VirtualDeckButton light = Add(VirtualDeckEditor.SmartHomePrefix + bulb.Id);
        var capability = (ComboBox)editor.FindName("SmartHomeCapabilityComboBox");
        capability.SelectedValue = "brightness"; Pump();
        var lightOperation = (ComboBox)editor.FindName("SmartHomeOperationComboBox");
        foreach (string operation in new[] { "dial", "fader", "set", "increase", "decrease", "dial" })
        {
            light.ColumnSpan = 3; light.RowSpan = 2;
            lightOperation.SelectedValue = operation; Pump();
            // A knob squares up to its shorter side; the rest keep their size.
            bool sized = operation == "dial" ? light.ColumnSpan == 2 && light.RowSpan == 2 : light.ColumnSpan == 3 && light.RowSpan == 2;
            if (light.Control != (operation is "dial" or "fader" ? operation : "key") || !sized)
                throw new InvalidOperationException("Lamp operation resets control or custom size: " + operation);
            if (operation == "dial" && light.Actions[0].Settings["operation"] != "fader") throw new InvalidOperationException("Knob uses unsupported smart-home command.");
        }
        light.ColumnSpan = 3; light.RowSpan = 2;
        capability.SelectedValue = "colour"; Pump();
        if (capability.SelectedValue as string != "colour" || capability.SelectedItem is not ComboBoxItem { Content: string })
            throw new InvalidOperationException("Lamp function choice disappeared after choosing colour.");
        if (light.Control != "color" || light.ColumnSpan != 3 || light.RowSpan != 2) throw new InvalidOperationException("Palette resets custom dimensions.");
        var addMode = (Button)editor.FindName("AddLightModeButton");
        if (!addMode.IsVisible) throw new InvalidOperationException("Lamp has no visible light mode entry.");
        SaveAuditBitmap(Path.Combine(output, "lamp-colour.png"), CaptureAuditElement(editor, 1380, 840));
        addMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        VirtualDeckButton mode = page.Buttons.Single(key => key.Actions[0].Settings.GetValueOrDefault("capability") == "lightMode");
        // The key switches between white and colour; it is not an on/off
        // switch, so it must not carry an ON/OFF badge.
        if (mode.Toggle || mode.Icon != "lightmode" || mode.Control != "key" || mode.Actions[0].Value != "toggle") throw new InvalidOperationException("Mode key is not configured as a white/colour switch.");
        SaveAuditBitmap(Path.Combine(output, "lamp-mode.png"), CaptureAuditElement(editor, 1380, 840));
        selected.SetValue(editor, light); inspect.Invoke(editor, null); render.Invoke(editor, null); Pump();
        addMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        if (page.Buttons.Count != 2 || !ReferenceEquals(selected.GetValue(editor), mode)) throw new InvalidOperationException("Mode entry duplicates its key.");
        if (SmartHome.State(bulb, bulb.Capability("colour")!).Enabled || !SmartHome.State(bulb, bulb.Capability("lightMode")!).Enabled)
            throw new InvalidOperationException("White mode disables its own mode switch or enables the palette.");
        var roundTrip = JsonSerializer.Deserialize<VirtualDeckButton>(JsonSerializer.Serialize(mode))!;
        if (roundTrip.Toggle || roundTrip.Actions[0].Settings["capability"] != "lightMode") throw new InvalidOperationException("Mode key cannot be saved.");
        editor.Close();
        File.WriteAllText(Path.Combine(output, "result.txt"), $"PASS: semantic library; {checkedOperations} built-in operation choices; smart-home slider/knob/value/step; custom settings and dimensions; visible mode entry; mode key creation, deduplication and save; white-mode palette gating.");
    }
}
