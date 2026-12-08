using System.Windows.Data;

namespace Secondo.App;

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
