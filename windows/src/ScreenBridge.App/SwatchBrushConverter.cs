using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace ScreenBridge.App;

/// <summary>
/// Turns a hex colour into a brush for a swatch, so a table of colour codes
/// shows the colours rather than only naming them.
/// </summary>
/// <remarks>
/// The text is being typed, so it is half-written most of the time. A value
/// that is not yet a colour leaves the swatch empty instead of throwing.
/// </remarks>
internal sealed class SwatchBrushConverter : IValueConverter
{
    public object Convert(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture)
    {
        _ = targetType;
        _ = parameter;
        _ = culture;
        string text = (value as string)?.Trim() ?? string.Empty;
        if (text.Length is not (7 or 9) || text[0] != '#') return Brushes.Transparent;
        try
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(text));
        }
        catch (FormatException)
        {
            return Brushes.Transparent;
        }
    }

    public object ConvertBack(
        object value,
        Type targetType,
        object parameter,
        CultureInfo culture) => throw new NotSupportedException();
}
