namespace Secondo.Host.SmartHome;

internal static class SmartHomeText
{
    internal static bool UseEnglish { get; set; }

    internal static string Pick(string traditionalChinese, string english) =>
        UseEnglish ? english : traditionalChinese;

    internal static string? PickOrNull(string? traditionalChinese, string? english) =>
        UseEnglish ? english : traditionalChinese;
}
