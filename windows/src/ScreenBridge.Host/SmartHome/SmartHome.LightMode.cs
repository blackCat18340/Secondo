using System.Globalization;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.SmartHome;

internal static partial class SmartHome
{
    internal static VirtualDeckAction LightModeAction(SmartHomeDevice device, VirtualDeckAction action)
    {
        if (!device.SupportsLightMode) throw new InvalidOperationException("This light does not support white / colour mode.");
        string operation = action.GetSetting("operation") is { Length: > 0 } stored ? stored : action.Value;
        bool enableColour = operation switch
        {
            "rgb" or SmartHomeOperations.TurnOn => true,
            "white" or SmartHomeOperations.TurnOff => false,
            SmartHomeOperations.Choose when action.GetSetting("option") == "rgb" => true,
            SmartHomeOperations.Choose when action.GetSetting("option") == "white" => false,
            _ => device.CurrentLightMode != "rgb",
        };
        SmartHomeCapability target = device.Capabilities.First(c => enableColour ? c.IsColour : c.IsColourTemperature);
        var result = new VirtualDeckAction { Type = "smarthome", Value = enableColour ? SmartHomeOperations.Choose : SmartHomeOperations.Set };
        result.Settings["device"] = device.Id;
        result.Settings["capability"] = target.Id;
        result.Settings["operation"] = result.Value;
        if (enableColour)
        {
            string selected = action.GetSetting("option");
            if (selected is "rgb" or "white") selected = "";
            if (selected.Length == 0) selected = device.LastRgbColour ?? target.Value ?? "255,255,255";
            if (target.Id.StartsWith("miot:", StringComparison.Ordinal) && int.TryParse(selected, out int packed) && packed is >= 0 and <= 0xFFFFFF)
                selected = VirtualDeckColor.Channels(packed);
            result.Settings["option"] = selected;
        }
        else result.Settings["amount"] = double.TryParse(action.GetSetting("amount"), NumberStyles.Float,
            CultureInfo.InvariantCulture, out double warmth) && double.IsFinite(warmth) ? target.Format(target.Clamp(warmth))
            : double.TryParse(target.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double current)
                && double.IsFinite(current) && current >= target.Minimum ? target.Format(target.Clamp(current))
                : target.Format(Math.Clamp(4000, target.Minimum, target.Maximum));
        return result;
    }
}
