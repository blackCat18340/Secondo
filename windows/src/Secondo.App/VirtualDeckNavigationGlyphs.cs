namespace Secondo.App;

internal static class VirtualDeckNavigationGlyphs
{
    public static Geometry Home { get; } = Shape("home");
    public static Geometry Previous { get; } = Shape("caret-left");
    public static Geometry Next { get; } = Shape("caret-right");

    private static Geometry Shape(string icon) =>
        VirtualDeckGlyphs.Shape(icon) ?? Geometry.Empty;
}
