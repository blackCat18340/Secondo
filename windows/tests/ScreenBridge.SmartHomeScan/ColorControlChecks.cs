using System;
using System.Collections.Generic;
using System.Text.Json;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.SmartHome;

internal static class ColorControlChecks
{
    internal static void Run()
    {
        var modeBulb = SmartHomeFixtures.SwitchBot("Color Bulb") with { IsOn = true, LightMode = "white", LastRgbColour = "255,0,160" };
        var mode = modeBulb.Capability(SmartHomeCapabilities.LightModeId)!;
        Check(mode != null && mode.Control == SmartHomeControl.Choice, "RGB + white light exposes mode choice");
        var modeKey = new VirtualDeckButton { Toggle = true, Actions = [new VirtualDeckAction { Type = "smarthome",
            Value = "toggle", Settings = new Dictionary<string, string> { ["capability"] = "lightMode" } }] };
        Check(VirtualDeckButtonSemantics.IsLightMode(modeKey) && !VirtualDeckButtonSemantics.HasToggleState(modeKey),
            "legacy mode key never shows power ON/OFF");
        Check(!SmartHome.State(modeBulb, modeBulb.Capability("colour")!).Enabled, "white mode disables palette");
        var rgbBulb = modeBulb with { LightMode = "rgb" };
        Check(SmartHome.State(rgbBulb, rgbBulb.Capability("colour")!).Enabled, "RGB mode enables palette");
        Check(!SmartHome.State(modeBulb, mode!).Active && SmartHome.State(rgbBulb, rgbBulb.Capability("lightMode")!).Active, "mode state uses mode, not power");
        // The other half of the same rule: a light in colour mode has no
        // white temperature to set, so that slider cannot be live either.
        var warmth = rgbBulb.AvailableCapabilities.FirstOrDefault(entry => entry.IsColourTemperature);
        Check(warmth != null, "an RGB plus white bulb exposes a colour temperature");
        Check(!SmartHome.State(rgbBulb, warmth!).Enabled, "colour mode disables the temperature slider");
        var warmthInWhite = modeBulb.AvailableCapabilities.First(entry => entry.IsColourTemperature);
        Check(SmartHome.State(modeBulb, warmthInWhite).Enabled, "white mode enables the temperature slider");
        // The account's opinion does not outrank an answer on this network:
        // a bulb reachable over the LAN keeps its controls even while the
        // cloud still lists it as away.
        var reachable = rgbBulb with { Offline = true, XiaomiLocalAvailable = true };
        Check(SmartHome.State(
                SmartHome.PreferLocalPresence(reachable),
                reachable.Capability("colour")!).Enabled,
            "a bulb answering on the LAN is not offline");
        // A bulb announces its own changes; folding one in must land on the
        // same values a read would have produced, and must say the bulb is
        // there, because it just spoke.
        var announced = YeelightNotifications.Apply(
            rgbBulb with { Offline = true, IsOn = false },
            new Dictionary<string, string>
            {
                ["power"] = "on",
                ["bright"] = "42",
                ["color_mode"] = "2",
            });
        Check(announced.IsOn == true, "a props notification carries the power state");
        Check(announced.Brightness == 42, "a props notification carries the brightness");
        Check(announced.LightMode == "white", "colour mode 2 is white light");
        Check(!announced.Offline, "a bulb that just spoke is not offline");
        var ignored = YeelightNotifications.Apply(rgbBulb, new Dictionary<string, string>
        {
            ["bright"] = "not a number",
        });
        Check(ignored.Brightness == rgbBulb.Brightness, "a value that is not one is left alone");

        // Reachability is never written to the cache: a bulb that was off
        // during one scan must not come back greyed out after a restart.
        var saved = System.Text.Json.JsonSerializer.Serialize(rgbBulb with { Offline = true });
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<SmartHomeDevice>(saved)!;
        Check(!reloaded.Offline, "being unreachable is not remembered across a restart");
        // Nothing on a device that cannot be reached should look operable.
        var away = rgbBulb with { Offline = true };
        Check(!SmartHome.State(away, away.Capability("colour")!).Enabled
            && !SmartHome.State(away, away.AvailableCapabilities.First(entry => entry.IsColourTemperature)).Enabled,
            "an offline device offers nothing adjustable");
        var toggle = new VirtualDeckAction { Type = "smarthome", Value = "toggle" };
        VirtualDeckAction toRgb = SmartHome.LightModeAction(modeBulb, toggle);
        Check(toRgb.Settings["capability"] == "colour" && toRgb.Settings["option"] == "255,0,160", "white to RGB restores selected colour");
        VirtualDeckAction toWhite = SmartHome.LightModeAction(rgbBulb, toggle);
        Check(toWhite.Settings["capability"] == "colourTemperature" && toWhite.Value == "set", "RGB to white dispatches colour-temperature command");
        toggle.Settings["operation"] = "off";
        toggle.Settings["amount"] = "99999";
        Check(SmartHome.LightModeAction(rgbBulb, toggle).Settings["amount"] == "6500", "white temperature clamps to supported range");
        Check(!(modeBulb with { Capabilities = [SmartHomeCapabilities.Power(), SmartHomeCapabilities.ColourTemperature()] }).SupportsLightMode, "white-only light does not expose RGB mode");
        var nativeRgb = new SmartHomeCapability("miot:7.9", "Colour", SmartHomeControl.Level)
        { ColorMode = "rgb", Minimum = 1, Maximum = 16777215, CanRead = true };
        var nativePower = new SmartHomeCapability("miot:7.2", "Power", SmartHomeControl.Toggle)
        { PropertyType = "urn:miot-spec-v2:property:on:00000006:test:1", CanRead = true };
        var nativeBrightness = new SmartHomeCapability("miot:7.4", "Brightness", SmartHomeControl.Level)
        { PropertyType = "urn:miot-spec-v2:property:brightness:0000000D:test:1", Minimum = 1, Maximum = 100, CanRead = true };
        Check(YeelightMiio.Command(new SmartHomeRequest(nativeRgb, Level: 0x123ABC)) is
            { Method: "set_rgb", Parameters: "[1194684,\"sudden\",0]" }, "native RGB avoids MIoT timeout");
        Check(YeelightMiio.Command(new SmartHomeRequest(nativePower, Target: false)) is
            { Method: "set_power", Parameters: "[\"off\",\"sudden\",0]" }, "native power from property type");
        Check(YeelightMiio.Command(new SmartHomeRequest(nativeBrightness, Level: 73)) is
            { Method: "set_bright", Parameters: "[73,\"sudden\",0]" }, "native brightness from property type");
        Check(YeelightMiio.Command(new SmartHomeRequest(nativeBrightness with { PropertyType = "" }, Level: 73)) == null,
            "unknown property is not guessed from its id or name");
        var nativeReadings = YeelightMiio.Parse("{\"result\":[\"on\",\"1194684\",\"73\"]}",
            new[] { nativePower, nativeRgb, nativeBrightness });
        Check(nativeReadings["miot:7.2"] == "true" && nativeReadings["miot:7.9"] == "1194684"
            && nativeReadings["miot:7.4"] == "73", "native reads preserve MIoT capability identities");
        Check(YeelightMiio.Parse("{\"result\":[\"on\"]}", new[] { nativePower, nativeRgb }).Count == 0,
            "incomplete native reading is not mapped to the wrong property");
        Check(VirtualDeckColor.TryParse("#123ABC", out int hex) && hex == 0x123ABC, "hex input");
        Check(VirtualDeckColor.TryParse("18,58,188", out int channels) && channels == hex, "RGB input");
        foreach (string invalid in new[] { "#123", "#00123456", "256,0,0", "-1,0,0", "NaN", "0,0,0,0" })
            Check(!VirtualDeckColor.TryParse(invalid, out _), "reject " + invalid);
        foreach (int rgb in new[] { 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFFFF, 0, 0xFF0099, 0x4CBABE })
        {
            var hsv = VirtualDeckColor.Hsv(rgb);
            Check(VirtualDeckColor.FromHsv(hsv.Hue, hsv.Saturation, hsv.Value) == rgb, "HSV round-trip");
        }
        Check(VirtualDeckColor.FromHsv(360, 1, 1) == 0xFF0000, "hue wrap");
        var bulb = new SmartHomeDevice("switchbot:test", "SwitchBot", "Lamp", "Color Bulb", "",
            [SmartHomeCapabilities.Colour() with { Value = "255,0,160" },
             SmartHomeCapabilities.ColourTemperature(6500, 2700) with { Value = "4600" }], SmartHomeReadiness.Ready);
        VirtualDeckState rgbState = SmartHome.State(bulb, bulb.Capabilities[0]);
        Check(rgbState.Color == "#FF00A0", "device RGB state");
        VirtualDeckState temperature = SmartHome.State(bulb, bulb.Capabilities[1]);
        Check(temperature.Level == .5 && temperature.Color.Length == 7, "temperature level and edge");
        foreach (string operation in new[] { "toggle", "on", "off" })
            Check(VirtualDeckButtonSemantics.HasToggleState(new VirtualDeckButton
            { Actions = [new VirtualDeckAction { Type = "smarthome", Value = operation }] }), "toggle " + operation);
        Check(!VirtualDeckButtonSemantics.HasToggleState(new VirtualDeckButton
            { Actions = [new VirtualDeckAction { Type = "smarthome", Value = "choose" }] }), "colour is not a toggle");
        const string spec = """
            {"services":[{"iid":2,"description":"Light","properties":[
            {"iid":3,"type":"urn:miot-spec-v2:property:color:0000000E:x:1","description":"Color","format":"uint32","access":["read","write"],"value-range":[0,16777215,1]},
            {"iid":4,"type":"urn:miot-spec-v2:property:color-temperature:0000000F:x:1","description":"Color Temperature","format":"uint32","access":["read","write"],"value-range":[2700,6500,1]}]}]}
            """;
        var capabilities = MiotSpec.Parse(spec);
        Check(capabilities.Count == 2 && capabilities[0].IsColour && capabilities[1].IsColourTemperature,
            "MIoT colour property types");
        Check(SmartHomeOperations.DefaultFor(capabilities[0]) == "choose", "MIoT RGB picker operation");
        var packedDevice = bulb with { Capabilities = [capabilities[0] with { Value = "16711840" }] };
        Check(SmartHome.State(packedDevice, packedDevice.Capabilities[0]).Color == "#FF00A0", "MIoT packed RGB state");
        var packet = JsonSerializer.Deserialize<VirtualDeckEvent>(
            "{\"buttonId\":\"lamp\",\"event\":\"color\",\"color\":\"#FF00A0\"}");
        Check(packet is { Event: "color", Color: "#FF00A0" }, "colour event deserialization");
        var legacy = packedDevice with
        {
            Id = "miio:test",
            Capabilities = [capabilities[0] with { ColorMode = "", Value = "16711840" },
                capabilities[1] with { ColorMode = "", Value = "4600" }],
        };
        SmartHomeDevice restored = MiotSpec.RestoreColorMetadata(legacy, capabilities);
        Check(restored.Capabilities[0].IsColour && restored.Capabilities[1].IsColourTemperature,
            "restore existing cached MIoT colour metadata");
        Check(restored.Capabilities[0].Value == legacy.Capabilities[0].Value,
            "retain cached readings");
        IReadOnlyList<SmartHomeDevice> originalDevices = SmartHome.Known;
        try
        {
            SmartHome.SeedForPreview([restored]);
            var colorAction = new VirtualDeckAction { Type = "smarthome", Value = "fader",
                Settings = new Dictionary<string, string>
                { ["device"] = restored.Id, ["capability"] = capabilities[0].Id, ["operation"] = "fader" } };
            var key = new VirtualDeckButton { Control = "fader", Column = 1, Row = 1,
                RowSpan = 2, Color = "#FF1F4E63", Action = "smarthome", Value = "fader", Actions = [colorAction] };
            var occupied = new VirtualDeckButton { Column = 0, Row = 0 };
            var page = new VirtualDeckPage { Buttons = [occupied, key] };
            var layout = new VirtualDeckLayout { Columns = 3, Rows = 3, Pages = [page] };
            SmartHomeDeckControls.Normalize(layout);
            Check(key.Control == "color" && key.Value == "choose" && colorAction.Value == "choose",
                "existing RGB fader becomes colour picker");
            Check(key.ColumnSpan == 2 && key.RowSpan == 2 && key.Column == 1 && key.Row == 1,
                "RGB upgrade defaults to 2 x 2 without moving other keys");
            Check(VirtualDeckColor.Mode(key) == "rgb" && key.Color == "#FF00A0"
                && colorAction.Settings["option"] == "255,0,160", "RGB metadata and selected edge");
            key.ColumnSpan = 1;
            SmartHomeDeckControls.Normalize(layout);
            Check(key.ColumnSpan == 1, "retain custom colour key size after upgrade");
            var blocked = new VirtualDeckLayout { Columns = 2, Rows = 2,
                Pages = [new VirtualDeckPage { Buttons = [key, new VirtualDeckButton { Row = 1 }] }] };
            key.Control = "fader"; key.Column = 1; key.Row = 0; key.RowSpan = 2;
            SmartHomeDeckControls.Normalize(blocked);
            Check(key.Control == "color" && key.ColumnSpan == 1, "crowded deck retains picker without overlaps");
            Check(occupied.Column == 0 && occupied.Row == 0, "preserve unrelated key placement");
            Console.WriteLine("PASS  existing MIoT cache, RGB fader upgrade, 2 x 2 placement and custom sizes");
        }
        finally { SmartHome.SeedForPreview(originalDevices, readHardware: true); }
        Console.WriteLine("PASS  RGB, HSV, colour temperature, MIoT and Toggle state checks");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Colour control check failed: " + name);
    }
}
