using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void RenderLightModes(string output)
    {
        Directory.CreateDirectory(output);
        SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        foreach (string mode in new[] { "white", "rgb" })
        {
            var bulb = SmartHomeFixtures.SwitchBot("Color Bulb") with { IsOn = true, LightMode = mode };
            SmartHome.SeedForPreview([bulb]);
            var rgb = ColorKey("rgb", "Colour", "colour", "choose", "color", 0, 0, 2, 2);
            rgb.Actions[0].Settings["colorMode"] = "rgb";
            rgb.Actions[0].Settings["option"] = "255,0,160";
            rgb.Color = "#FF00A0";
            rgb.Icon = "brightness";
            var warmth = ColorKey("warmth", "White", "colourTemperature", "fader", "fader", 2, 0, 1, 2);
            warmth.Actions[0].Settings["colorMode"] = "temperature";
            var modeKey = ColorKey("mode", mode == "white" ? "White" : "Colour", "lightMode", "toggle", "key", 3, 0, 1, 1);
            modeKey.Toggle = true;
            modeKey.Icon = "lightmode";
            var power = ColorKey("power", "Lamp", "power", "toggle", "key", 3, 1, 1, 1);
            power.Toggle = true;
            var layout = new VirtualDeckLayout { Columns = 4, Rows = 2, Pages = [new VirtualDeckPage { Buttons = [rgb, warmth, modeKey, power] }] };
            SmartHomeDeckControls.Normalize(layout);
            if (rgb.Icon != "palette") throw new InvalidOperationException("Legacy colour controls must use the palette icon.");
            var overlay = new VirtualDeckOverlayWindow(layout) { Width = 740, Height = 410, ShowInTaskbar = false, Left = -4000, Top = -4000 };
            overlay.Show(); Pump();
            var apply = typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", BindingFlags.NonPublic | BindingFlags.Instance)!;
            foreach (var key in new[] { rgb, warmth, modeKey, power })
            {
                var state = SmartHome.State(bulb, bulb.Capability(key.Actions[0].Settings["capability"])!);
                if (key == modeKey && state.Icon != (mode == "white" ? "brightness" : "palette"))
                    throw new InvalidOperationException("Light mode must use the sun for white and the palette for colour.");
                state.ButtonId = key.Id;
                if (key == rgb) state.Color = "#FF00A0";
                if (key == warmth) state.Level = .5;
                apply.Invoke(overlay, [state]);
            }
            Pump();
            var keys = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(overlay)!;
            if (keys["rgb"].IsEnabled != (mode == "rgb")) throw new InvalidOperationException("Palette enabled state does not follow light mode.");
            if (keys["rgb"].Opacity != (mode == "rgb" ? 1 : .38)) throw new InvalidOperationException("Palette does not dim in white mode.");
            if (!keys["mode"].IsEnabled) throw new InvalidOperationException("Mode switch is not usable in white mode.");
            var badges = ((Grid)keys["mode"].Content).Children.OfType<TextBlock>().Where(text => text.Tag as string == "statebadge").ToArray();
            // The mode key is its art and its title, like every key; the MODE
            // caption it once carried was dropped with the Stream Deck look.
            if (badges.Length != 0) throw new InvalidOperationException("Mode key still carries a state badge.");
            // The lamp is on and the colour key in use is lit; the colour key
            // the mode turns off keeps a dark LED; the mode key has none.
            string live = mode == "rgb" ? "rgb" : "warmth", idle = mode == "rgb" ? "warmth" : "rgb";
            if (keys["power"].GetValue(VirtualDeckStyle.LedGlowProperty) == null
                || keys[live].GetValue(VirtualDeckStyle.LedGlowProperty) == null
                || keys[idle].GetValue(VirtualDeckStyle.LedProperty) == null
                || keys[idle].GetValue(VirtualDeckStyle.LedGlowProperty) != null
                || keys["mode"].GetValue(VirtualDeckStyle.LedProperty) != null)
                throw new InvalidOperationException("Status LEDs do not follow the switch and colour state.");
            RenderWindow(Path.Combine(output, mode + ".png"), overlay);
        }
        File.WriteAllText(Path.Combine(output, "result.txt"), "PASS: rendered white/RGB Desktop Deck states; palette disable/enable and mode key checks.\n");
    }
}
