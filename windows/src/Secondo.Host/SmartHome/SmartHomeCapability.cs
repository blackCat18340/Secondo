using System.Globalization;

namespace Secondo.Host.SmartHome;

internal enum SmartHomeControl
{
    Toggle,

    Level,

    Choice,

    Action,

    Reading,
}

internal sealed record SmartHomeCapability(
    string Id,
    string Name,
    SmartHomeControl Control)
{
    public double Minimum { get; init; }

    public double Maximum { get; init; } = 100;

    public double Step { get; init; } = 1;

    public string? Unit { get; init; }

    public IReadOnlyList<SmartHomeOption> Options { get; init; } = [];

    public string OptionLabel(string value) =>
        Options.FirstOrDefault(option => option.Value == value)?.Label ?? value;

    public bool Consequential { get; init; }

    public string? Value { get; init; }

    public bool CanRead { get; init; }

    public string ColorMode { get; init; } = string.Empty;
    public string PropertyType { get; init; } = string.Empty;
    public bool IsColour => Id == SmartHomeCapabilities.ColourId || ColorMode == "rgb";
    public bool IsColourTemperature => Id == SmartHomeCapabilities.ColourTemperatureId || ColorMode == "temperature";

    public string Describe() => Unit is { Length: > 0 }
        ? Name + " (" + Unit + ")"
        : Name;

    public double Clamp(double value) =>
        Math.Clamp(value, Minimum, Maximum);

    public double FromPercent(int percent) =>
        Minimum + ((Maximum - Minimum) * Math.Clamp(percent, 0, 100) / 100.0);

    public int ToPercent(double value) => Maximum > Minimum
        ? (int)Math.Round((value - Minimum) / (Maximum - Minimum) * 100)
        : 0;

    public string Format(double value) =>
        Step >= 1
            ? ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
}

internal sealed record SmartHomeOption(string Value, string Label);

internal static class SmartHomeCapabilities
{
    internal const string PowerId = "power";
    internal const string BrightnessId = "brightness";
    internal const string ColourTemperatureId = "colourTemperature";
    internal const string ColourId = "colour";
    internal const string LightModeId = "lightMode";

    internal static SmartHomeCapability Power(string? name = null) =>
        new(PowerId, name ?? SmartHomeText.Pick("電源", "Power"), SmartHomeControl.Toggle)
        {
            CanRead = true,
        };

    internal static SmartHomeCapability Brightness() =>
        new(BrightnessId, SmartHomeText.Pick("亮度", "Brightness"), SmartHomeControl.Level)
        {
            Minimum = 1,
            Maximum = 100,
            Unit = "%",
            CanRead = true,
        };

    internal static SmartHomeCapability ColourTemperature(
        int coolest = 6500,
        int warmest = 1700) =>
        new(ColourTemperatureId, SmartHomeText.Pick("色溫", "Warmth"), SmartHomeControl.Level)
        {
            Minimum = warmest,
            Maximum = coolest,
            Unit = "K",
        };

    internal static SmartHomeCapability Colour() =>
        new(ColourId, SmartHomeText.Pick("顏色", "Colour"), SmartHomeControl.Choice)
        {
            Options =
            [
                new("255,214,170", SmartHomeText.Pick("暖白", "Warm white")),
                new("255,255,255", SmartHomeText.Pick("白", "White")),
                new("170,200,255", SmartHomeText.Pick("冷白", "Cool white")),
                new("255,0,0", SmartHomeText.Pick("紅", "Red")),
                new("255,120,0", SmartHomeText.Pick("橙", "Orange")),
                new("255,220,0", SmartHomeText.Pick("黃", "Yellow")),
                new("0,200,80", SmartHomeText.Pick("綠", "Green")),
                new("0,140,255", SmartHomeText.Pick("藍", "Blue")),
                new("140,0,255", SmartHomeText.Pick("紫", "Purple")),
                new("255,0,160", SmartHomeText.Pick("粉", "Pink")),
            ],
        };

    internal static IReadOnlyList<SmartHomeCapability> LegacyMiio(string model) =>
        model.StartsWith("yeelink.", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("philips.", StringComparison.OrdinalIgnoreCase)
                ? [Power(), Brightness()]
                : [];
}

internal static class SmartHomeOperations
{
    internal const string Toggle = "toggle";
    internal const string TurnOn = "on";
    internal const string TurnOff = "off";
    internal const string Fader = "fader";
    internal const string Set = "set";
    internal const string Increase = "increase";
    internal const string Decrease = "decrease";
    internal const string Choose = "choose";
    internal const string Run = "do";
    internal const string Display = "display";

    internal static string DefaultFor(SmartHomeCapability capability) =>
        capability.Id == SmartHomeCapabilities.LightModeId ? Toggle : capability.IsColour ? Choose : capability.Control switch
        {
            SmartHomeControl.Level => Fader,
            SmartHomeControl.Choice => Choose,
            SmartHomeControl.Action => Run,
            SmartHomeControl.Reading => Display,
            _ => Toggle,
        };
}
