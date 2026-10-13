using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ScreenBridge.App;

/// <summary>
/// Turns an icon glyph into its outline, so a box can be fitted to the ink
/// rather than to the font's em square.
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

    private static readonly Typeface Icons = new(
        new FontFamily("Segoe Fluent Icons"),
        FontStyles.Normal,
        FontWeights.Normal,
        FontStretches.Normal);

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

    internal static Geometry For(string glyph)
    {
        if (Cache.TryGetValue(glyph, out Geometry? cached))
        {
            return cached;
        }

        Geometry geometry;
        try
        {
            // The size here only sets the resolution of the outline; the Viewbox
            // decides how large it is drawn.
            var text = new FormattedText(
                glyph,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Icons,
                100,
                Brushes.White,
                1.0);
            geometry = text.BuildGeometry(new Point(0, 0));

            // The outline comes back positioned against the text origin, so
            // its bounds carry the glyph's left side bearing and the space
            // above its ascender. A Viewbox fits those bounds, not the ink,
            // which left the drawn icons scattered across sixteen pixels of a
            // thirty pixel box. Moving the outline onto the origin makes the
            // bounds the ink and nothing else.
            Rect ink = geometry.Bounds;
            if (!ink.IsEmpty && (ink.X != 0 || ink.Y != 0))
            {
                var shift = new TranslateTransform(-ink.X, -ink.Y);
                shift.Freeze();
                geometry.Transform = shift;
            }
            geometry.Freeze();
        }
        catch (Exception error) when (error is ArgumentException
            or NotSupportedException or InvalidOperationException)
        {
            geometry = Geometry.Empty;
        }

        Cache[glyph] = geometry;
        return geometry;
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture) =>
        throw new NotSupportedException();
}
