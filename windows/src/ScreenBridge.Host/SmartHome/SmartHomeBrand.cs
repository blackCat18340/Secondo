using System.Collections.Generic;
using System.Linq;

namespace ScreenBridge.Host.SmartHome;

/// <summary>How a brand is brought in.</summary>
internal enum SmartHomeSetup
{
    /// <summary>Nothing to do. Scan and it works.</summary>
    None,

    /// <summary>Sign in on the maker's own page.</summary>
    SignIn,

    /// <summary>A key copied out of the maker's own app.</summary>
    AppToken,

    /// <summary>Found and named, with no control path here yet.</summary>
    ReadOnly,
}

/// <summary>
/// A brand, in one line.
/// </summary>
/// <remarks>
/// There used to be a paragraph per maker here, which was wrong twice over:
/// nobody reads an essay in a device list, and the one thing anybody needs from
/// it — is there anything I have to do — was buried inside. The summary answers
/// that, and a note appears only where there is an actual step or an actual
/// limit.
/// </remarks>
internal sealed record SmartHomeBrand(
    string Id,
    string Name,
    string Accent,
    SmartHomeSetup Setup)
{
    public required string SummaryZh { get; init; }

    public required string SummaryEn { get; init; }

    /// <summary>Only where something must be done, or something will not work.</summary>
    public string? NoteZh { get; init; }

    public string? NoteEn { get; init; }

    /// <summary>The id prefixes a device of this brand carries.</summary>
    public IReadOnlyList<string> Prefixes { get; init; } = [];

    public string Summary => SmartHomeText.Pick(SummaryZh, SummaryEn);

    public string? Note => SmartHomeText.PickOrNull(NoteZh, NoteEn);

    internal static IReadOnlyList<SmartHomeBrand> All { get; } =
    [
        new("kasa", "TP-Link Kasa", "#FF4ACBD6", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            Prefixes = ["kasa:"],
        },

        new("xiaomi", SmartHomeText.Pick("小米", "Xiaomi"), "#FFFF6900",
            SmartHomeSetup.SignIn)
        {
            SummaryZh = "要登入",
            SummaryEn = "Sign in",
            Prefixes = ["miio:"],
        },

        new("switchbot", "SwitchBot", "#FF3C6EF5", SmartHomeSetup.SignIn)
        {
            SummaryZh = "要登入",
            SummaryEn = "Sign in",
            Prefixes = ["switchbot:", "switchbot-ir:"],
        },

        new("yeelight", "Yeelight", "#FFFFC24B", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            NoteZh = "要先在 Yeelight App 打開「區域網路控制」。",
            NoteEn = "Turn on LAN Control in the Yeelight app first.",
            Prefixes = ["yeelight:"],
        },

        new("wiz", "WiZ", "#FF7B3FE4", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            Prefixes = ["wiz:"],
        },

        new("lifx", "LIFX", "#FF2D2D2D", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            Prefixes = ["lifx:"],
        },

        new("shelly", "Shelly", "#FF4495D1", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            NoteZh = "設過密碼的還不支援。",
            NoteEn = "Password-protected ones are not supported yet.",
            Prefixes = ["shelly:"],
        },

        new("tasmota", SmartHomeText.Pick("Tasmota／ESPHome", "Tasmota / ESPHome"),
            "#FF4CAF50", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            Prefixes = ["tasmota:"],
        },

        new("tuya", "Tuya", "#FFFF4800", SmartHomeSetup.AppToken)
        {
            SummaryZh = "要 localKey",
            SummaryEn = "Needs a localKey",
            NoteZh = "那把金鑰只有 Tuya 開發者後台給得出來。",
            NoteEn = "Only Tuya's developer console issues that key.",
            Prefixes = ["tuya:"],
        },

        new("tapo", "TP-Link Tapo", "#FF4ACBD6", SmartHomeSetup.SignIn)
        {
            SummaryZh = "尚未支援",
            SummaryEn = "Not supported yet",
            Prefixes = ["tapo:"],
        },

        new("cast", SmartHomeText.Pick("Google Cast／Nest", "Google Cast / Nest"),
            "#FF4285F4", SmartHomeSetup.ReadOnly)
        {
            SummaryZh = "只找得到",
            SummaryEn = "Found only",
            Prefixes = ["mdns:_googlecast"],
        },

        new("mdns", SmartHomeText.Pick("其他", "Others"), "#FF8A94A6",
            SmartHomeSetup.ReadOnly)
        {
            SummaryZh = "只找得到",
            SummaryEn = "Found only",
            Prefixes = ["mdns:", "mdns-service:", "lan:"],
        },
    ];

    internal static SmartHomeBrand? ForDevice(string deviceId) => All
        .FirstOrDefault(brand => brand.Prefixes.Any(prefix =>
            deviceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));

    internal static SmartHomeBrand? ById(string id) => All
        .FirstOrDefault(brand => brand.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
