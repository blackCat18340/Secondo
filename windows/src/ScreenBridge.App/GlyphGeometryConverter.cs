using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ScreenBridge.App;

/// <summary>
/// Turns an icon's path data into a geometry, so a box can be fitted to the
/// ink rather than to the drawing's own square.
/// </summary>
/// <remarks>
/// Set at one font size, these glyphs do not look one size. Measured at 20
/// point, the keyboard's ink is 20 by 15, the microphone's is 14 by 20 and the
/// globe's is 20 by 20 — a third of variation in both directions, which is why
/// the media icons looked bigger than the ones beside them. The em square is
/// consistent; the ink inside it is not, and the ink is what anybody sees.
///
/// A geometry's bounds are the ink, so a Viewbox around this normalises the
/// drawn size exactly. Uniform scaling keeps each glyph's own proportions: a
/// wide keyboard stays wide, it just stops being short.
///
/// Geometries are cached and frozen because a library of seventy icons rebuilds
/// this list on every keystroke in the search box.
/// </remarks>
internal sealed class GlyphGeometryConverter : IValueConverter
{
    private static readonly Dictionary<string, Geometry> Cache = [];

    public object Convert(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture)
    {
        _ = targetType;
        _ = parameter;
        _ = culture;
        string glyph = value as string ?? string.Empty;
        return glyph.Length == 0 ? Geometry.Empty : For(glyph);
    }

    internal static Geometry For(string drawing)
    {
        if (drawing.Length == 0) return Geometry.Empty;
        if (Cache.TryGetValue(drawing, out Geometry? cached)) return cached;
        Geometry geometry;
        try
        {
            geometry = Geometry.Parse(drawing);
        }
        catch (FormatException)
        {
            geometry = Geometry.Empty;
        }
        geometry.Freeze();
        Cache[drawing] = geometry;
        return geometry;
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture) =>
        throw new NotSupportedException();
}
