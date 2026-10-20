using System.Windows.Controls;
using System.Windows.Media;

namespace ScreenBridge.App;

internal static class VirtualDeckToggleBadge
{
    internal static void BuildMode(Grid content, double cellSize)
        => BuildLabel(content, "MODE", VirtualDeckStyle.TitleColor, cellSize);

    private static void BuildLabel(Grid content, string label, uint color, double cellSize)
    {
        content.Children.Add(new TextBlock
        {
            Text = label,
            Tag = "statebadge",
            Foreground = new SolidColorBrush(VirtualDeckColorFace.ColorFromRgb(
                (int)(color & 0xFFFFFF))),
            FontSize = Math.Max(1, cellSize * .09),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, cellSize * .09, cellSize * .12, 0),
            IsHitTestVisible = false,
        });
    }
}
