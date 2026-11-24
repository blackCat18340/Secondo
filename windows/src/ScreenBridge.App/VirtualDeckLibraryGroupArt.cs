using System.Windows.Data;

namespace ScreenBridge.App;

/// <summary>
/// A library category's tile: its colour and its mark, the way the Stream
/// Deck app tiles each plugin's actions. Marks come from the shared glyph
/// table, so the list and the keys draw the same shapes.
/// </summary>
/// <remarks>
/// The binding hands it the category name (the header's DataContext, or an
/// entry's Group); ConverterParameter "glyph" asks for the mark, anything
/// else for the colour.
/// </remarks>
internal sealed class VirtualDeckLibraryGroupArt : IValueConverter
{
    private static readonly Dictionary<string, (string Color, string Glyph)> Art =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["custom"] = ("#6B7280", "folder"),
            ["general"] = ("#6B7280", "hotkey"),
            ["media"] = ("#8B5CF6", "mediaplay"),
            ["system"] = ("#2F6FED", "desktop"),
            ["navigation"] = ("#4F46E5", "jump"),
            ["monitoring"] = ("#0D9488", "gauge"),
            ["obs"] = ("#475569", "record"),
            ["spotify"] = ("#1DB954", "spotify"),
            ["smarthome"] = ("#F59E0B", "smarthome"),
            ["automation"] = ("#DB2777", "script"),
            ["sound"] = ("#EF4444", "soundboard-play"),
            ["sounds"] = ("#EF4444", "soundboard-play"),
        };

    private static readonly Dictionary<string, Brush> Brushes = new(StringComparer.OrdinalIgnoreCase);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        _ = targetType;
        _ = culture;
        (string color, string glyph) = value is string group && Art.TryGetValue(group, out var art)
            ? art
            : Art["custom"];
        if (parameter as string == "glyph")
            return GlyphGeometryConverter.For(VirtualDeckGlyphs.For(glyph));
        if (!Brushes.TryGetValue(color, out Brush? brush))
        {
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            Brushes[color] = brush;
        }
        return brush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
