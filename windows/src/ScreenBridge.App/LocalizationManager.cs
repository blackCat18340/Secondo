using System.Globalization;
using System.Windows;

namespace ScreenBridge.App;

internal static class LocalizationManager
{
    internal const string English = "en-US";
    internal const string TraditionalChinese = "zh-TW";

    private static ResourceDictionary? _strings;

    internal static string CurrentLanguage { get; private set; } =
        TraditionalChinese;

    internal static bool IsEnglish =>
        CurrentLanguage.Equals(
            English,
            StringComparison.OrdinalIgnoreCase);

    internal static string Normalize(string? language)
    {
        return language?.Equals(
                   English,
                   StringComparison.OrdinalIgnoreCase) == true
            ? English
            : TraditionalChinese;
    }

    internal static void Apply(string? language)
    {
        CurrentLanguage = Normalize(language);
        var culture = CultureInfo.GetCultureInfo(CurrentLanguage);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        if (System.Windows.Application.Current == null)
        {
            return;
        }
        if (_strings != null)
        {
            System.Windows.Application.Current.Resources
                .MergedDictionaries.Remove(_strings);
        }
        _strings = new ResourceDictionary
        {
            Source = new Uri(
                $"Localization/Strings.{CurrentLanguage}.xaml",
                UriKind.Relative),
        };
        System.Windows.Application.Current.Resources
            .MergedDictionaries.Add(_strings);
    }

    internal static string Text(string traditionalChinese, string english)
    {
        return IsEnglish ? english : traditionalChinese;
    }
}
