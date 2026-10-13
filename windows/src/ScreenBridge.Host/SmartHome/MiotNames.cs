using System.Collections.Generic;

namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// What a Mi device's controls are called, in the language the app is in.
/// </summary>
/// <remarks>
/// A MIoT spec is published in English and in English only: miot-spec.org
/// answers with "Switch Status", "Color Temperature" and "Pet Food Out"
/// whatever is asked of it. Every other brand here names its controls in both
/// languages, so a Chinese deck read 電源 for a SwitchBot and "Switch Status"
/// for the bulb beside it.
///
/// The translation is keyed on the type rather than on that English text. A
/// spec property carries a URN —
///
///     urn:miot-spec-v2:property:color-temperature:0000000F:yeelink-color5:1
///
/// — whose fourth field is from a controlled vocabulary the spec defines, so
/// matching on it is exact and survives a vendor rewording its description.
/// Anything outside the vocabulary keeps the spec's own words, which is worse
/// than a translation and far better than a blank.
/// </remarks>
internal static class MiotNames
{
    /// <summary>The vocabulary word out of a spec URN, or empty.</summary>
    /// <remarks>
    /// "urn:miot-spec-v2:property:on:00000006:…" is five or more fields and the
    /// word is the fourth. Anything shorter is not a spec URN.
    /// </remarks>
    private static string Word(string urn)
    {
        string[] parts = urn.Split(':');
        return parts.Length >= 4 && parts[0].Equals("urn", StringComparison.OrdinalIgnoreCase)
            ? parts[3]
            : string.Empty;
    }

    internal static string? Service(string urn) =>
        Services.TryGetValue(Word(urn), out Func<string>? name) ? name() : null;

    internal static string? Property(string urn) =>
        Properties.TryGetValue(Word(urn), out Func<string>? name) ? name() : null;

    internal static string? Action(string urn) =>
        Actions.TryGetValue(Word(urn), out Func<string>? name) ? name() : null;

    /// <summary>
    /// A named value, which the spec writes as free text rather than a URN.
    /// </summary>
    /// <remarks>
    /// Modes are the one place the spec has no vocabulary to match on, so these
    /// go by the English word. The list is the handful that appear on almost
    /// every device; a mode this does not know keeps its own name.
    /// </remarks>
    internal static string? Option(string description) =>
        Options.TryGetValue(description.Trim(), out Func<string>? name) ? name() : null;

    /// <summary>
    /// What a value is measured in, as a symbol rather than a spec word.
    /// </summary>
    /// <remarks>
    /// The spec writes units out: "percentage", "kelvin", "celsius". On a key
    /// face there is room for the symbol and not for the word, and a label
    /// reading "亮度 (percentage)" is half translated. A unit outside this list
    /// is kept, since an unrecognised symbol is usually already a symbol.
    /// </remarks>
    internal static string? Unit(string? unit)
    {
        if (unit == null || unit.Length == 0
            || unit.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return Units.TryGetValue(unit, out string? symbol) ? symbol : unit;
    }

    private static readonly Dictionary<string, string> Units =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["percentage"] = "%",
            ["kelvin"] = "K",
            ["celsius"] = "°C",
            ["fahrenheit"] = "°F",
            ["arcdegrees"] = "°",
            ["hours"] = "h",
            ["minutes"] = "min",
            ["seconds"] = "s",
            ["days"] = "d",
            ["watt"] = "W",
            ["kWh"] = "kWh",
            ["ampere"] = "A",
            ["volt"] = "V",
            ["ppm"] = "ppm",
            ["lux"] = "lx",
            ["pascal"] = "Pa",
            ["μg/m3"] = "μg/m³",
            ["mg/m3"] = "mg/m³",
            ["liter"] = "L",
            ["ml"] = "mL",
            ["gram"] = "g",
            ["kilogram"] = "kg",
        };

    private static string Pick(string chinese, string english) =>
        SmartHomeText.Pick(chinese, english);

    private static readonly Dictionary<string, Func<string>> Services =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["light"] = () => Pick("燈光", "Light"),
            ["switch"] = () => Pick("開關", "Switch"),
            ["outlet"] = () => Pick("插座", "Outlet"),
            ["fan"] = () => Pick("風扇", "Fan"),
            ["air-conditioner"] = () => Pick("冷氣", "Air conditioner"),
            ["air-purifier"] = () => Pick("空氣清淨機", "Air purifier"),
            ["humidifier"] = () => Pick("加濕器", "Humidifier"),
            ["dehumidifier"] = () => Pick("除濕機", "Dehumidifier"),
            ["heater"] = () => Pick("電暖器", "Heater"),
            ["vacuum"] = () => Pick("掃地機", "Vacuum"),
            ["curtain"] = () => Pick("窗簾", "Curtain"),
            ["water-heater"] = () => Pick("熱水器", "Water heater"),
            ["pet-feeder"] = () => Pick("餵食器", "Feeder"),
            ["pet-drinking-fountain"] = () => Pick("飲水機", "Water fountain"),
            ["camera-control"] = () => Pick("攝影機", "Camera"),
            ["speaker"] = () => Pick("喇叭", "Speaker"),
            ["physical-controls-locked"] = () => Pick("童鎖", "Child lock"),
            ["indicator-light"] = () => Pick("指示燈", "Indicator"),
            ["environment"] = () => Pick("環境", "Environment"),
            ["battery"] = () => Pick("電池", "Battery"),
            ["filter"] = () => Pick("濾網", "Filter"),
            ["alarm"] = () => Pick("警示音", "Alarm"),
            ["power-consumption"] = () => Pick("耗電", "Power use"),
            ["temperature-humidity-sensor"] = () => Pick("溫濕度", "Temperature and humidity"),
            ["magnet-sensor"] = () => Pick("門窗感應", "Contact sensor"),
            ["motion-sensor"] = () => Pick("人體感應", "Motion sensor"),
            ["submersion-sensor"] = () => Pick("淹水感應", "Leak sensor"),
            ["ir-remote-control"] = () => Pick("紅外線遙控", "Infrared remote"),
            ["watch"] = () => Pick("手錶", "Watch"),
            ["band"] = () => Pick("手環", "Band"),
        };

    private static readonly Dictionary<string, Func<string>> Properties =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["on"] = () => Pick("電源", "Power"),
            ["brightness"] = () => Pick("亮度", "Brightness"),
            ["color"] = () => Pick("顏色", "Colour"),
            ["color-temperature"] = () => Pick("色溫", "Colour temperature"),
            ["mode"] = () => Pick("模式", "Mode"),
            ["fan-level"] = () => Pick("風速", "Fan speed"),
            ["horizontal-swing"] = () => Pick("左右擺動", "Swing"),
            ["vertical-swing"] = () => Pick("上下擺動", "Tilt"),
            ["target-temperature"] = () => Pick("設定溫度", "Set temperature"),
            ["target-humidity"] = () => Pick("設定濕度", "Set humidity"),
            ["temperature"] = () => Pick("溫度", "Temperature"),
            ["relative-humidity"] = () => Pick("濕度", "Humidity"),
            ["pm2.5-density"] = () => Pick("PM2.5", "PM2.5"),
            ["co2-density"] = () => Pick("二氧化碳", "CO₂"),
            ["tvoc-density"] = () => Pick("揮發性有機物", "TVOC"),
            ["illumination"] = () => Pick("照度", "Light level"),
            ["battery-level"] = () => Pick("電量", "Battery"),
            ["charging-state"] = () => Pick("充電狀態", "Charging"),
            ["status"] = () => Pick("狀態", "Status"),
            ["fault"] = () => Pick("故障", "Fault"),
            ["filter-life-level"] = () => Pick("濾網壽命", "Filter life"),
            ["filter-used-time"] = () => Pick("濾網使用時數", "Filter hours"),
            ["physical-controls-locked"] = () => Pick("童鎖", "Child lock"),
            ["alarm"] = () => Pick("警示音", "Alarm"),
            ["volume"] = () => Pick("音量", "Volume"),
            ["mute"] = () => Pick("靜音", "Mute"),
            ["power-off-delay-time"] = () => Pick("定時關閉", "Off timer"),
            ["off-delay-time"] = () => Pick("定時關閉", "Off timer"),
            ["target-position"] = () => Pick("開合位置", "Position"),
            ["current-position"] = () => Pick("目前位置", "Current position"),
            ["motor-control"] = () => Pick("馬達", "Motor"),
            ["sweep-type"] = () => Pick("清掃模式", "Cleaning mode"),
            ["water-level"] = () => Pick("水位", "Water level"),
            ["contact-state"] = () => Pick("門窗狀態", "Contact"),
            ["submersion-state"] = () => Pick("淹水", "Leak detected"),
            ["motion-state"] = () => Pick("移動偵測", "Motion"),
            ["door-state"] = () => Pick("門狀態", "Door"),
            ["lock-state"] = () => Pick("鎖定狀態", "Lock"),
            ["electric-power"] = () => Pick("功率", "Power draw"),
            ["power-consumption"] = () => Pick("用電量", "Energy used"),
            ["eco"] = () => Pick("節能", "Eco"),
            ["heat-level"] = () => Pick("加熱檔位", "Heat level"),
            ["speed-level"] = () => Pick("速度", "Speed"),
            ["wind-reverse"] = () => Pick("反轉", "Reverse"),
            ["anion"] = () => Pick("負離子", "Ionizer"),
            ["snooze"] = () => Pick("貪睡", "Snooze"),
        };

    private static readonly Dictionary<string, Func<string>> Actions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["toggle"] = () => Pick("切換", "Toggle"),
            ["start-sweep"] = () => Pick("開始清掃", "Start cleaning"),
            ["stop-sweeping"] = () => Pick("停止清掃", "Stop cleaning"),
            ["pause-sweeping"] = () => Pick("暫停清掃", "Pause cleaning"),
            ["start-charge"] = () => Pick("回充電座", "Return to dock"),
            ["pet-food-out"] = () => Pick("出糧", "Dispense food"),
            ["reset-filter-life"] = () => Pick("重設濾網壽命", "Reset filter life"),
            ["start-wash"] = () => Pick("開始清洗", "Start wash"),
            ["stop-working"] = () => Pick("停止", "Stop"),
            ["identify"] = () => Pick("找裝置", "Identify"),
        };

    private static readonly Dictionary<string, Func<string>> Options =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Auto"] = () => Pick("自動", "Auto"),
            ["Manual"] = () => Pick("手動", "Manual"),
            ["Sleep"] = () => Pick("睡眠", "Sleep"),
            ["Night"] = () => Pick("夜間", "Night"),
            ["Day"] = () => Pick("日光", "Day"),
            ["Color"] = () => Pick("彩光", "Colour"),
            ["Favorite"] = () => Pick("最愛", "Favourite"),
            ["Silent"] = () => Pick("安靜", "Silent"),
            ["Strong"] = () => Pick("強力", "Strong"),
            ["Low"] = () => Pick("弱", "Low"),
            ["Medium"] = () => Pick("中", "Medium"),
            ["High"] = () => Pick("強", "High"),
            ["Cool"] = () => Pick("冷氣", "Cool"),
            ["Heat"] = () => Pick("暖氣", "Heat"),
            ["Dry"] = () => Pick("除濕", "Dry"),
            ["Fan"] = () => Pick("送風", "Fan"),
            ["Warm"] = () => Pick("暖色", "Warm"),
            ["Warmth"] = () => Pick("暖色", "Warmth"),
            ["TV"] = () => Pick("電視", "TV"),
            ["Computer"] = () => Pick("電腦", "Computer"),
            ["Reading"] = () => Pick("閱讀", "Reading"),
            ["Eco"] = () => Pick("節能", "Eco"),
            ["Off"] = () => Pick("關閉", "Off"),
            ["Idle"] = () => Pick("待機", "Idle"),
            ["Busy"] = () => Pick("運作中", "Busy"),
        };
}
