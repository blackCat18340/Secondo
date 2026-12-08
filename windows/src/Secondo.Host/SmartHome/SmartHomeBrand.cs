namespace Secondo.Host.SmartHome;

internal enum SmartHomeSetup
{
    None,

    SignIn,

    AppToken,

    ReadOnly,
}

internal sealed record SmartHomeBrand(
    string Id,
    string Name,
    string Accent,
    SmartHomeSetup Setup)
{
    public required string SummaryZh { get; init; }

    public required string SummaryEn { get; init; }

    public string? NoteZh { get; init; }

    public string? NoteEn { get; init; }

    public string Summary => SmartHomeText.Pick(SummaryZh, SummaryEn);

    public string? Note => SmartHomeText.PickOrNull(NoteZh, NoteEn);

    internal static IReadOnlyList<SmartHomeBrand> All { get; } =
    [
        new("kasa", "TP-Link Kasa", "#FF4ACBD6", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
        },

        new("xiaomi", SmartHomeText.Pick("小米", "Xiaomi"), "#FFFF6900",
            SmartHomeSetup.SignIn)
        {
            SummaryZh = "要登入",
            SummaryEn = "Sign in",
        },

        new("switchbot", "SwitchBot", "#FF3C6EF5", SmartHomeSetup.SignIn)
        {
            SummaryZh = "要登入",
            SummaryEn = "Sign in",
        },

        new("yeelight", "Yeelight", "#FFFFC24B", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            NoteZh = "要先在 Yeelight App 打開「區域網路控制」。",
            NoteEn = "Turn on LAN Control in the Yeelight app first.",
        },

        new("wiz", "WiZ", "#FF7B3FE4", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
        },

        new("lifx", "LIFX", "#FF2D2D2D", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
        },

        new("shelly", "Shelly", "#FF4495D1", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
            NoteZh = "設過密碼的還不支援。",
            NoteEn = "Password-protected ones are not supported yet.",
        },

        new("tasmota", SmartHomeText.Pick("Tasmota／ESPHome", "Tasmota / ESPHome"),
            "#FF4CAF50", SmartHomeSetup.None)
        {
            SummaryZh = "免設定",
            SummaryEn = "No setup",
        },

        new("tuya", "Tuya", "#FFFF4800", SmartHomeSetup.AppToken)
        {
            SummaryZh = "要 localKey",
            SummaryEn = "Needs a localKey",
            NoteZh = "那把金鑰只有 Tuya 開發者後台給得出來。",
            NoteEn = "Only Tuya's developer console issues that key.",
        },

        new("tapo", "TP-Link Tapo", "#FF4ACBD6", SmartHomeSetup.SignIn)
        {
            SummaryZh = "尚未支援",
            SummaryEn = "Not supported yet",
        },

        new("cast", SmartHomeText.Pick("Google Cast／Nest", "Google Cast / Nest"),
            "#FF4285F4", SmartHomeSetup.ReadOnly)
        {
            SummaryZh = "只找得到",
            SummaryEn = "Found only",
        },

        new("mdns", SmartHomeText.Pick("其他", "Others"), "#FF8A94A6",
            SmartHomeSetup.ReadOnly)
        {
            SummaryZh = "只找得到",
            SummaryEn = "Found only",
        },
    ];
}
