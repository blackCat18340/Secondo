using System.Windows.Media;

namespace ScreenBridge.App;

/// <summary>
/// The deck's own navigation marks, for the window's toolbar.
/// </summary>
/// <remarks>
/// The phone draws home, back and forward itself; the desktop drew Segoe
/// Fluent code points, so the same three controls were two different sets of
/// arrows depending on which screen the deck was on. These come from the
/// shared drawings, which is where every other mark on a deck comes from.
/// </remarks>
internal static class VirtualDeckNavigationGlyphs
{
    public static Geometry Home { get; } = Shape("home");
    public static Geometry Previous { get; } = Shape("caret-left");
    public static Geometry Next { get; } = Shape("caret-right");

    private static Geometry Shape(string icon) =>
        VirtualDeckGlyphs.Shape(icon) ?? Geometry.Empty;
}
