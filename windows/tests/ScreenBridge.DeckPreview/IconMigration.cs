using System;
using System.Linq;
using System.Reflection;
using ScreenBridge.App;
using ScreenBridge.Monitoring;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    // Keys saved with a drawing that has since been split move to their own,
    // and a key whose icon was chosen by hand keeps it.
    private static void TestIconMigration()
    {
        VirtualDeckButton Key(string icon, string type, string value) => new()
        {
            Id = icon + value, Icon = icon, Actions = [new VirtualDeckAction { Type = type, Value = value }],
        };
        var keys = new[]
        {
            (Key("smarthome", "smarthome", "toggle"), "lightbulb"),
            (Key("display", "system", "extend"), "displayextend"),
            (Key("display", "system", "duplicate"), "displayduplicate"),
            (Key("desktop", "system", "internal"), "displayinternal"),
            (Key("desktop", "obs", "studioMode"), "studiomode"),
            (Key("desktop", "system", "showDesktop"), "desktop"),
            (Key("folder", "system", "extend"), "folder"),
        };
        var layout = new VirtualDeckLayout
        {
            Profiles = [new VirtualDeckProfile { Pages = [new VirtualDeckPage { Buttons = keys.Select(k => k.Item1).ToList() }] }],
        };
        typeof(VirtualDeckSettingsStore).GetMethod("NormalizeLayout", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [layout]);
        foreach (var (key, expected) in keys)
        {
            if (key.Icon != expected)
                throw new InvalidOperationException($"{key.Actions[0].Type}.{key.Actions[0].Value} kept {key.Icon}, expected {expected}.");
        }
        Console.WriteLine($"PASS  {keys.Length} saved keys move to split drawings; hand-picked icons stay");

        // A smart-home key in the old dark tint takes the readable ink; a
        // colour picked by hand, or a non-smart-home key, keeps its own.
        VirtualDeckButton Tinted(string type, string color)
        {
            VirtualDeckButton key = Key("power", type, "toggle");
            key.Color = color;
            return key;
        }
        var tinted = new[]
        {
            (Tinted("smarthome", "#FF1F4E63"), "#FF70D4E2"),
            (Tinted("smarthome", "#1f4e63"), "#FF70D4E2"),
            (Tinted("smarthome", "#FFFF8800"), "#FFFF8800"),
            (Tinted("media", "#FF1F4E63"), "#FF1F4E63"),
        };
        var colours = new VirtualDeckLayout
        {
            Profiles = [new VirtualDeckProfile { Pages = [new VirtualDeckPage { Buttons = tinted.Select(k => k.Item1).ToList() }] }],
        };
        typeof(VirtualDeckSettingsStore).GetMethod("NormalizeLayout", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [colours]);
        foreach (var (key, expected) in tinted)
        {
            if (!key.Color.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{key.Actions[0].Type} key in {key.Color}, expected {expected}.");
        }
        Console.WriteLine("PASS  smart-home keys in the old dark tint read on the LCD; picked colours stay");

        // A battery charge key bound to LibreHardwareMonitor moves to Windows'
        // own reading; the battery's other sensors stay where they are.
        string Sensor(string identity) => HardwareMetricKeys.ForSensor(identity);
        string charge = Sensor("/battery/DELL-Battery_7|/battery/DELL-Battery_7/level/0|Level");
        string wear = Sensor("/battery/DELL-Battery_7|/battery/DELL-Battery_7/level/1|Level");
        VirtualDeckButton Monitor(string metric) => new()
        {
            Title = "Battery", Value = metric, Actions = [new() { Type = "monitor", Value = metric }],
        };
        VirtualDeckButton chargeKey = Monitor(charge), wearKey = Monitor(wear);
        var batteries = new VirtualDeckLayout
        {
            Profiles = [new VirtualDeckProfile { Pages = [new VirtualDeckPage { Buttons = [chargeKey, wearKey] }] }],
        };
        typeof(VirtualDeckSettingsStore).GetMethod("NormalizeLayout", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [batteries]);
        if (chargeKey.Actions[0].Value != "battery.level" || chargeKey.Value != "battery.level")
            throw new InvalidOperationException("A battery charge key still reads through LibreHardwareMonitor.");
        if (wearKey.Actions[0].Value != wear)
            throw new InvalidOperationException("A battery's wear level was moved off its own sensor.");
        Console.WriteLine("PASS  battery charge keys read Windows' own figure; other battery sensors stay");
    }
}
