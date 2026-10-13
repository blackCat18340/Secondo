namespace ScreenBridge.Host.SmartHome;

/// <summary>
/// The two languages this half of the app speaks.
/// </summary>
/// <remarks>
/// These files are compiled into both the desktop app and the host process, so
/// they cannot reach the app's own resource dictionaries — the host has none.
/// The app sets <see cref="UseEnglish"/> from its language setting and every
/// string here follows it, which is what stopped the setup window from showing
/// an English frame around Chinese brand descriptions.
///
/// Resolved on read rather than at construction, because the brand catalogue is
/// a static table built once and the language can change while the app runs.
/// </remarks>
internal static class SmartHomeText
{
    internal static bool UseEnglish { get; set; }

    internal static string Pick(string traditionalChinese, string english) =>
        UseEnglish ? english : traditionalChinese;

    /// <summary>The same, where either side may legitimately be absent.</summary>
    internal static string? PickOrNull(string? traditionalChinese, string? english) =>
        UseEnglish ? english : traditionalChinese;
}
