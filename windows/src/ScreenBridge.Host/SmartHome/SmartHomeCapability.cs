using System.Collections.Generic;
using System.Globalization;

namespace ScreenBridge.Host.SmartHome;

/// <summary>The shape of one control, which decides what key it becomes.</summary>
internal enum SmartHomeControl
{
    /// <summary>Something with two states, which a key toggles.</summary>
    Toggle,

    /// <summary>A number in a range, which a dial or fader drives.</summary>
    Level,

    /// <summary>A fixed set of named values, one key each.</summary>
    Choice,

    /// <summary>A thing that happens once: feed the cat, start cleaning.</summary>
    Action,

    /// <summary>A value only worth showing, like a temperature.</summary>
    Reading,
}

/// <summary>
/// One thing a device can actually do, named the way the device names it.
/// </summary>
/// <remarks>
/// Replacing the old flag set, which could only say "this dims" and therefore
/// could only ever build an on/off key and a brightness dial. A pet feeder has
/// an action and a portion count; a curtain has a position, not a brightness; a
/// lock has two irreversible verbs that must never be called On and Off. None of
/// that fits a flag, and a device whose capability cannot be expressed here ends
/// up with a key that does nothing.
/// </remarks>
internal sealed record SmartHomeCapability(
    string Id,
    string Name,
    SmartHomeControl Control)
{
    /// <summary>Lowest accepted value for a level.</summary>
    public double Minimum { get; init; }

    /// <summary>Highest accepted value for a level.</summary>
    public double Maximum { get; init; } = 100;

    public double Step { get; init; } = 1;

    /// <summary>What the value is measured in, for the label.</summary>
    public string? Unit { get; init; }

    /// <summary>The named values of a choice, in the device's own words.</summary>
    public IReadOnlyList<SmartHomeOption> Options { get; init; } = [];

    /// <summary>
    /// Whether a mis-press has consequences beyond a light going out.
    /// </summary>
    /// <remarks>
    /// Unlocking a door, starting a vacuum while nobody is home, dispensing food
    /// to an animal that has already eaten. These are still offered, because
    /// refusing to control a lock is not safety, but they are marked so the
    /// editor can default them to a press-and-hold rather than a single tap.
    /// </remarks>
    public bool Consequential { get; init; }

    /// <summary>The last value read back, when the device reports one.</summary>
    public string? Value { get; init; }

    /// <summary>Whether the protocol can refresh this value from the device.</summary>
    public bool CanRead { get; init; }

    public string ColorMode { get; init; } = string.Empty;
    public string PropertyType { get; init; } = string.Empty;
    public bool IsColour => Id == SmartHomeCapabilities.ColourId || ColorMode == "rgb";
    public bool IsColourTemperature => Id == SmartHomeCapabilities.ColourTemperatureId || ColorMode == "temperature";

    /// <summary>A short label for the key face.</summary>
    public string Describe() => Unit is { Length: > 0 }
        ? Name + " (" + Unit + ")"
        : Name;

    public double Clamp(double value) =>
        Math.Clamp(value, Minimum, Maximum);

    /// <summary>Map 0-100 from a dial onto this capability's own range.</summary>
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

/// <summary>One named value of a choice.</summary>
internal sealed record SmartHomeOption(string Value, string Label);

/// <summary>
/// The capabilities every simple switch has, so the plain brands stay short.
/// </summary>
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

    /// <summary>
    /// Colour temperature in kelvin, warm to cold.
    /// </summary>
    /// <remarks>
    /// The range differs per bulb and the wrong one is rejected silently, so a
    /// caller that knows the bulb's range passes it rather than assuming.
    /// </remarks>
    internal static SmartHomeCapability ColourTemperature(
        int coolest = 6500,
        int warmest = 1700) =>
        new(ColourTemperatureId, SmartHomeText.Pick("色溫", "Warmth"), SmartHomeControl.Level)
        {
            Minimum = warmest,
            Maximum = coolest,
            Unit = "K",
        };

    /// <summary>
    /// RGB colour accepted by the bulb.
    /// </summary>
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

    /// <summary>Every capability id a device offers, for the coverage check.</summary>
    internal static IEnumerable<string> Ids(SmartHomeDevice device) =>
        device.Capabilities.Select(capability => capability.Id);

    internal static IReadOnlyList<SmartHomeCapability> LegacyMiio(string model) =>
        model.StartsWith("yeelink.", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith("philips.", StringComparison.OrdinalIgnoreCase)
                ? [Power(), Brightness()]
                : [];
}

/// <summary>Stable operation identifiers stored in a Virtual Deck action.</summary>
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
