using System;
using System.Linq;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    // A built-in glyph, a logo and a photo from this machine's saved deck, each
    // at 50%, 100% and 150% of its default size, on the desktop Deck.
    private static void RenderIconScale(string output)
    {
        VirtualDeckLayout saved = new VirtualDeckSettingsStore().Load().Layout;
        VirtualDeckAsset? logo = saved.Assets.FirstOrDefault(asset => asset.Art == "logo" && asset.Mime != "image/svg+xml");
        VirtualDeckAsset? photo = saved.Assets.FirstOrDefault(asset => asset.Art == "photo");
        string[] icons = ["play", logo == null ? "folder" : "asset:" + logo.Id, photo == null ? "home" : "asset:" + photo.Id];
        double[] scales = [.5, 1, 1.5];
        var page = new VirtualDeckPage();
        for (int row = 0; row < icons.Length; row++)
            for (int column = 0; column < scales.Length; column++)
                page.Buttons.Add(new VirtualDeckButton
                {
                    Id = $"{row}-{column}", Column = column, Row = row, Icon = icons[row], IconScale = scales[column],
                    Title = $"{scales[column] * 100:0}%", ShowTitle = row == 0, Color = "#4FC3F7",
                });
        var layout = new VirtualDeckLayout
        {
            Columns = 3, Rows = 3, Pages = [page], Assets = [.. new[] { logo, photo }.OfType<VirtualDeckAsset>()],
        };
        var deck = new VirtualDeckOverlayWindow(layout) { ShowInTaskbar = false, Left = -6000, Top = -6000 };
        deck.Show(); Pump();
        RenderWindow(output, deck);
        deck.Close();
    }
}
