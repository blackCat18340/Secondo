
namespace ScreenBridge.App;

/// <summary>
/// The five text sizes, reachable from code as well as from markup.
/// </summary>
/// <remarks>
/// Windows built in code were picking their own numbers — 9.5 here, 10.5
/// there, 12.5 somewhere else — while the markup beside them used the scale.
/// One window ended up mixing both, which is how twenty sizes accumulated in
/// the first place.
///
/// Resolved from the application's resources rather than repeated as constants,
/// so the scale has exactly one definition. Icon glyphs are deliberately not
/// here: a glyph is sized to fill its box, not to sit on a text scale.
/// </remarks>
internal static class TextScale
{
    internal static double Caption => Size("TextCaption", 11);

    internal static double Body => Size("TextBody", 13);

    internal static double Subhead => Size("TextSubhead", 17);

    internal static double Title => Size("TextTitle", 24);

    internal static double Display => Size("TextDisplay", 34);

    /// <summary>
    /// The fallback matters: a preview host or a designer surface can run
    /// without the application's resources loaded, and a zero font size throws.
    /// </summary>
    private static double Size(string key, double fallback) =>
        Application.Current?.TryFindResource(key) is double value && value > 0
            ? value
            : fallback;
}
