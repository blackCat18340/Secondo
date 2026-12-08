
namespace Secondo.App;

internal static class TextScale
{
    internal static double Caption => Size("TextCaption", 11);

    internal static double Body => Size("TextBody", 13);

    internal static double Subhead => Size("TextSubhead", 17);

    internal static double Title => Size("TextTitle", 24);

    internal static double Display => Size("TextDisplay", 34);

    private static double Size(string key, double fallback) =>
        Application.Current?.TryFindResource(key) is double value && value > 0
            ? value
            : fallback;
}
