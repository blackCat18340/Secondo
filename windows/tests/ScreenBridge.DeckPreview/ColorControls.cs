using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void RenderColorControls(string output, bool inspector)
    {
        SmartHomeText.UseEnglish = LocalizationManager.CurrentLanguage == LocalizationManager.English;
        SmartHomeDevice bulb = SmartHomeFixtures.SwitchBot("Color Bulb");
        SmartHome.SeedForPreview([bulb]);
        var rgb = ColorKey("rgb", LocalizationManager.Text("顏色", "Colour"), "colour", "choose", "color", 0, 0, 2, 2);
        rgb.Color = "#FF00A0";
        rgb.Actions[0].Settings["option"] = "255,0,160";
        rgb.Actions[0].Settings["colorMode"] = "rgb";
        var warmth = ColorKey("warmth", LocalizationManager.Text("色溫", "Warmth"), "colourTemperature", "fader", "fader", 2, 0, 1, 2);
        warmth.Actions[0].Settings["colorMode"] = "temperature";
        warmth.Actions[0].Settings["minimum"] = "2700";
        warmth.Actions[0].Settings["maximum"] = "6500";
        var brightness = ColorKey("brightness", LocalizationManager.Text("亮度", "Brightness"), "brightness", "fader", "fader", 3, 0, 1, 2);
        var on = ColorKey("on", LocalizationManager.Text("桌燈", "Desk lamp"), "power", "toggle", "key", 4, 0, 1, 1);
        var off = ColorKey("off", LocalizationManager.Text("插座", "Socket"), "power", "toggle", "key", 4, 1, 1, 1);
        var layout = new VirtualDeckLayout { Columns = 5, Rows = 2,
            Pages = [new VirtualDeckPage { Buttons = [rgb, warmth, brightness, on, off] }] };
        if (inspector)
        {
            var editor = new VirtualDeckEditor(layout, "Android", 2400, 1080) { Width = 1380, Height = 840 };
            editor.ShowInTaskbar = false;
            editor.Left = -4000;
            editor.Top = -4000;
            editor.Show();
            Pump();
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            VirtualDeckPage page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
            typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, page.Buttons[0]);
            typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null);
            var host = (Grid)editor.FindName("SmartHomeColorPickerHost");
            if (host.Visibility != Visibility.Visible || host.Children.Count != 1)
                throw new InvalidOperationException("RGB inspector has no inline colour picker.");
            var factory = typeof(VirtualDeckEditor).GetMethod("SmartHomeButton", flags)!;
            var created = (VirtualDeckButton)factory.Invoke(editor,
                [VirtualDeckEditor.SmartHomePrefix + bulb.Id + "#colour"])!;
            if (created.Control != "color" || created.ColumnSpan != 2 || created.RowSpan != 2)
                throw new InvalidOperationException("New RGB controls do not default to 2 x 2.");
            var fader = (VirtualDeckButton)factory.Invoke(editor,
                [VirtualDeckEditor.SmartHomePrefix + bulb.Id + "#brightness"])!;
            if (fader.Control != "fader") throw new InvalidOperationException("A fader was created as a dial.");
            VirtualDeckButton[] neighbours = page.Buttons.Skip(1).ToArray();
            page.Buttons.RemoveAll(button => button != page.Buttons[0]);
            var sizes = (ComboBox)editor.FindName("ButtonSizeComboBox");
            foreach (var (width, height) in new[] { (1, 1), (3, 2), (2, 1), (2, 2) })
            {
                sizes.SelectedItem = sizes.Items.Cast<ComboBoxItem>()
                    .Single(item => (string)item.Tag == $"{width},{height}");
                Pump();
                if (page.Buttons[0].ColumnSpan != width || page.Buttons[0].RowSpan != height)
                    throw new InvalidOperationException($"RGB inspector did not apply {width} x {height}.");
                var saved = JsonSerializer.Deserialize<VirtualDeckLayout>(JsonSerializer.Serialize(
                    typeof(VirtualDeckEditor).GetField("_layout", flags)!.GetValue(editor)))!;
                SmartHomeDeckControls.Normalize(saved);
                VirtualDeckButton reloaded = saved.Pages[0].Buttons[0];
                if (reloaded.ColumnSpan != width || reloaded.RowSpan != height)
                    throw new InvalidOperationException($"RGB reload reset {width} x {height} to the default.");
            }
            page.Buttons.AddRange(neighbours);
            typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!.Invoke(editor, null);
            Console.WriteLine("PASS  RGB default 2 x 2; custom 1 x 1, 3 x 2 and 2 x 1 survive inspector and reload");
            Console.WriteLine("PASS  inline inspector and fader control type");
            Pump();
            RenderWindow(output, editor);
            return;
        }
        var overlay = new VirtualDeckOverlayWindow(layout) { Width = 780, Height = 400 };
        overlay.ShowInTaskbar = false;
        overlay.Left = -4000;
        overlay.Top = -4000;
        overlay.Show();
        Pump();
        var apply = typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        apply.Invoke(overlay, [new VirtualDeckState { ButtonId = "rgb", Color = "#FF00A0" }]);
        apply.Invoke(overlay, [new VirtualDeckState { ButtonId = "on", Active = true }]);
        apply.Invoke(overlay, [new VirtualDeckState { ButtonId = "off", Active = false }]);
        apply.Invoke(overlay, [new VirtualDeckState { ButtonId = "brightness", Level = .73 }]);
        apply.Invoke(overlay, [new VirtualDeckState { ButtonId = "warmth", Level = .42 }]);
        var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow)
            .GetField("_keyViews", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overlay)!;
        // The colour-temperature range is the gradient the key is filled with.
        var track = ((Grid)views["warmth"].Content).Children.OfType<System.Windows.Shapes.Rectangle>()
            .First(rectangle => rectangle.Fill is System.Windows.Media.LinearGradientBrush);
        var gradient = (System.Windows.Media.LinearGradientBrush)track.Fill;
        if (gradient.StartPoint.Y <= gradient.EndPoint.Y
            || gradient.GradientStops[0].Color == gradient.GradientStops[1].Color)
            throw new InvalidOperationException("Vertical colour-temperature gradient is reversed or flat.");
        if (((Grid)views["rgb"].Content).Children.OfType<VirtualDeckColorFace>().FirstOrDefault() is not VirtualDeckColorFace picker)
            throw new InvalidOperationException("RGB overlay face is not a picker.");
        int changed = 0, committed = 0;
        picker.ColorChanged += _ => changed++;
        picker.ColorCommitted += _ => committed++;
        // Use a separate face so keyboard checks cannot send a command to hardware.
        var isolated = new VirtualDeckColorFace(0xFF0000);
        isolated.ColorChanged += _ => changed++;
        isolated.ColorCommitted += _ => committed++;
        var keyEvent = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(overlay), 0, System.Windows.Input.Key.Right)
        { RoutedEvent = Keyboard.KeyDownEvent };
        isolated.RaiseEvent(keyEvent);
        if (changed != 1 || committed != 0 || isolated.SelectedColor == "#FF0000")
            throw new InvalidOperationException("Colour keyboard feedback failed.");
        var up = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(overlay), 0, System.Windows.Input.Key.Right)
        { RoutedEvent = Keyboard.KeyUpEvent };
        isolated.RaiseEvent(up);
        if (committed != 1) throw new InvalidOperationException("Colour key release did not commit once.");
        isolated.UpdateColor(0xFF0000);
        isolated.Measure(new Size(200, 200));
        isolated.Arrange(new Rect(0, 0, 200, 200));
        var change = typeof(VirtualDeckColorFace).GetMethod("Change", BindingFlags.Instance | BindingFlags.NonPublic)!;
        change.Invoke(isolated, [new Point(100, 0)]);
        if (isolated.SelectedColor != "#00FFFF") throw new InvalidOperationException("The square palette hue axis is incorrect.");
        change.Invoke(isolated, [new Point(100, 100)]);
        if (isolated.SelectedColor != "#80FFFF") throw new InvalidOperationException("The square palette saturation axis is incorrect.");
        RenderWindow(output, overlay);
        Console.WriteLine("PASS  RGB picker, keyboard feedback, Toggle glow and fader rendering");
    }

    private static VirtualDeckButton ColorKey(string id, string title, string capability, string operation,
        string control, int column, int row, int width, int height)
    {
        var action = new VirtualDeckAction { Type = "smarthome", Value = operation,
            Settings = new Dictionary<string, string>
            { ["device"] = SmartHome.Known[0].Id, ["capability"] = capability, ["operation"] = operation } };
        return new VirtualDeckButton { Id = id, Title = title, ShowTitle = true, Color = "#51B9CF",
            Icon = capability == "power" ? (id == "off" ? "smartplug" : "smarthome") : "sun",
            Action = "smarthome", Value = operation, Control = control, Column = column, Row = row,
            ColumnSpan = width, RowSpan = height, Actions = [action] };
    }
}
