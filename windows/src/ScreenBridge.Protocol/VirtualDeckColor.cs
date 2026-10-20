using System.Globalization;

namespace ScreenBridge.Protocol;

public static class VirtualDeckColor
{
    public static bool TryParse(string? value, out int rgb)
    {
        rgb = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string text = value.Trim();
        if (text.StartsWith('#'))
        {
            return text.Length == 7 && int.TryParse(text.AsSpan(1),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
        }
        string[] channels = text.Split(',');
        if (channels.Length != 3) return false;
        foreach (string channel in channels)
        {
            if (!byte.TryParse(channel.Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out byte part)) return false;
            rgb = (rgb << 8) | part;
        }
        return true;
    }

    public static string Hex(int rgb) => "#" + (rgb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
    public static string Channels(int rgb) => string.Create(CultureInfo.InvariantCulture,
        $"{(rgb >> 16) & 255},{(rgb >> 8) & 255},{rgb & 255}");

    public static int FromHsv(double hue, double saturation, double value)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        value = Math.Clamp(value, 0, 1);
        double chroma = value * saturation;
        double x = chroma * (1 - Math.Abs((hue / 60) % 2 - 1));
        (double r, double g, double b) = (int)(hue / 60) switch
        {
            0 => (chroma, x, 0d), 1 => (x, chroma, 0d),
            2 => (0d, chroma, x), 3 => (0d, x, chroma),
            4 => (x, 0d, chroma), _ => (chroma, 0d, x),
        };
        double floor = value - chroma;
        return ((int)Math.Round((r + floor) * 255) << 16)
            | ((int)Math.Round((g + floor) * 255) << 8)
            | (int)Math.Round((b + floor) * 255);
    }

    public static (double Hue, double Saturation, double Value) Hsv(int rgb)
    {
        double r = ((rgb >> 16) & 255) / 255d;
        double g = ((rgb >> 8) & 255) / 255d;
        double b = (rgb & 255) / 255d;
        double maximum = Math.Max(r, Math.Max(g, b));
        double minimum = Math.Min(r, Math.Min(g, b));
        double delta = maximum - minimum;
        double hue = delta == 0 ? 0 : maximum == r ? 60 * ((g - b) / delta % 6)
            : maximum == g ? 60 * ((b - r) / delta + 2) : 60 * ((r - g) / delta + 4);
        return ((hue + 360) % 360, maximum == 0 ? 0 : delta / maximum, maximum);
    }

    public static string Mode(VirtualDeckButton button) => VirtualDeckButtonSemantics.IsLightMode(button) ? "mode" : button.Actions
        .Where(action => action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase))
        .Select(action => action.GetSetting("colorMode") is { Length: > 0 } mode ? mode
            : action.GetSetting("capability") switch { "colour" => "rgb", "colourTemperature" => "temperature", _ => "" })
        .FirstOrDefault(mode => mode.Length > 0) ?? "";

    public static int Initial(VirtualDeckButton button)
    {
        foreach (VirtualDeckAction action in button.Actions)
            if (TryParse(action.GetSetting("option"), out int rgb)) return rgb;
        return TryParse(button.Color, out int fallback) ? fallback : 0xFF0000;
    }

    public static string Threshold(
        VirtualDeckAction action,
        double? value,
        string fallback)
    {
        string color = action.GetSetting("baseColor", fallback);
        if (!value.HasValue)
        {
            return color;
        }
        // The settings dictionary is free form, so a key may carry as many
        // bands as the editor let someone add. Stop at the first gap.
        for (int index = 1; index <= 12; index++)
        {
            double threshold = action.GetNumber($"threshold{index}", double.NaN);
            string candidate = action.GetSetting($"thresholdColor{index}");
            if (double.IsFinite(threshold)
                && value.Value >= threshold
                && candidate.Length == 7
                && candidate[0] == '#')
            {
                color = candidate;
            }
        }
        return color;
    }

    public static (double Minimum, double Maximum) TemperatureRange(VirtualDeckButton button)
    {
        VirtualDeckAction? action = button.Actions.FirstOrDefault(a =>
            a.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase));
        double minimum = action?.GetNumber("minimum", 2700) ?? 2700;
        double maximum = action?.GetNumber("maximum", 6500) ?? 6500;
        return maximum > minimum ? (minimum, maximum) : (2700, 6500);
    }

    public static int Temperature(double kelvin)
    {
        double t = Math.Clamp(kelvin, 1000, 40000) / 100;
        double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        double g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661
            : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return ((int)Math.Round(Math.Clamp(r, 0, 255)) << 16)
            | ((int)Math.Round(Math.Clamp(g, 0, 255)) << 8)
            | (int)Math.Round(Math.Clamp(b, 0, 255));
    }

}
