using System.Collections.Generic;
using System.Globalization;
using ScreenBridge.Protocol;

namespace ScreenBridge.Host.SmartHome;

internal static class SmartHomeDeckControls
{
    internal static void Normalize(VirtualDeckLayout layout)
    {
        foreach (VirtualDeckPage page in layout.Profiles.SelectMany(profile => profile.Pages)
            .Concat(layout.Pages).Distinct())
        {
            foreach (VirtualDeckButton button in page.Buttons)
            {
                bool wasColor = button.Control == VirtualDeckButton.ColorControl;
                foreach (VirtualDeckAction action in button.Actions.Where(action =>
                    action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)))
                {
                    action.Settings.TryGetValue("device", out string? deviceId);
                    action.Settings.TryGetValue("capability", out string? capabilityId);
                    SmartHomeCapability? capability = SmartHome.Find(deviceId ?? "")?.Capability(capabilityId ?? "");
                    if (capability == null) continue;
                    if (capability.Id == SmartHomeCapabilities.LightModeId) button.Toggle = false;
                    ConfigureColor(button, action, capability);
                    if (capability.IsColour)
                    {
                        button.Control = VirtualDeckButton.ColorControl;
                        action.Value = SmartHomeOperations.Choose;
                        action.Settings["operation"] = SmartHomeOperations.Choose;
                        if (ReferenceEquals(action, button.Actions[0])) button.Value = action.Value;
                    }
                    else if (action.Settings.GetValueOrDefault("operation") == SmartHomeOperations.Fader
                        && button.Control == VirtualDeckButton.DialControl)
                        button.Control = VirtualDeckButton.FaderControl;
                }
                if (!wasColor && button.Control == VirtualDeckButton.ColorControl)
                    ExpandColorKey(layout, page, button);
            }
        }
    }

    internal static void ConfigureColor(VirtualDeckButton button, VirtualDeckAction action,
        SmartHomeCapability capability)
    {
        if (capability.IsColour)
        {
            // Older colour controls used the white-light icon by default.
            if (button.Icon is "brightness" or "lightmode")
            {
                button.Icon = "palette";
                if (action.Settings.ContainsKey("generatedIcon"))
                    action.Settings["generatedIcon"] = button.Icon;
            }
            action.Settings["colorMode"] = "rgb";
            action.Settings.TryGetValue("option", out string? selected);
            int rgb = VirtualDeckColor.TryParse(selected, out int stored) ? stored
                : VirtualDeckColor.TryParse(capability.Value, out int current) ? current
                : capability.Id.StartsWith("miot:", StringComparison.Ordinal)
                    && int.TryParse(capability.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int packed)
                    && packed is >= 0 and <= 0xFFFFFF ? packed : 0xFF0000;
            action.Settings["option"] = VirtualDeckColor.Channels(rgb);
            button.Color = VirtualDeckColor.Hex(rgb);
        }
        else if (capability.IsColourTemperature)
        {
            action.Settings["colorMode"] = "temperature";
            action.Settings["minimum"] = capability.Minimum.ToString(CultureInfo.InvariantCulture);
            action.Settings["maximum"] = capability.Maximum.ToString(CultureInfo.InvariantCulture);
            double value = double.TryParse(capability.Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double current) && double.IsFinite(current)
                    ? current : (capability.Minimum + capability.Maximum) / 2;
            button.Color = VirtualDeckColor.Hex(VirtualDeckColor.Temperature(value));
        }
        else action.Settings.Remove("colorMode");
    }

    private static void ExpandColorKey(VirtualDeckLayout layout, VirtualDeckPage page, VirtualDeckButton button)
    {
        if (layout.Columns < 2 || layout.Rows < 2) return;
        var positions = new List<(int Column, int Row)> { (button.Column, button.Row) };
        for (int row = 0; row <= layout.Rows - 2; row++)
            for (int column = 0; column <= layout.Columns - 2; column++)
                positions.Add((column, row));
        foreach (var (column, row) in positions)
        {
            if (column + 2 > layout.Columns || row + 2 > layout.Rows) continue;
            if (page.Buttons.Any(other => !ReferenceEquals(button, other)
                && column < other.Column + other.ColumnSpan && other.Column < column + 2
                && row < other.Row + other.RowSpan && other.Row < row + 2)) continue;
            (button.Column, button.Row, button.ColumnSpan, button.RowSpan) = (column, row, 2, 2);
            return;
        }
    }
}
