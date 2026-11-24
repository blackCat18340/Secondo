using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    // The deck this machine has saved, opened on the page holding a picture
    // key: what the user sees, not a fixture.
    private static void RenderUserDeck(string output)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        VirtualDeckLayout layout = new VirtualDeckSettingsStore().Load().Layout;
        var pictures = layout.Assets.Where(asset => asset.IsImage).Select(asset => "asset:" + asset.Id).ToHashSet();
        var (profile, index) = layout.Profiles
            .SelectMany(profile => profile.Pages.Select((page, index) => (profile, page, index)))
            .Where(entry => entry.page.Buttons.Any(button => pictures.Contains(button.Icon)))
            .Select(entry => (entry.profile, entry.index))
            .First();
        var deck = new VirtualDeckOverlayWindow(layout) { ShowInTaskbar = false, Left = -6000, Top = -6000 };
        deck.Show(); Pump();
        typeof(VirtualDeckOverlayWindow).GetField("_profile", flags)!.SetValue(deck, profile);
        typeof(VirtualDeckOverlayWindow).GetField("_pageIndex", flags)!.SetValue(deck, index);
        typeof(VirtualDeckOverlayWindow).GetMethod("RebuildLayout", flags)!.Invoke(deck, null);
        Pump();
        var keys = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
        foreach (var (id, key) in keys)
        {
            if (key.Content is not Grid face) continue;
            foreach (var image in face.Children.OfType<System.Windows.Controls.Image>())
                Console.WriteLine($"{id,-40} {image.Tag,-12} {image.ActualWidth:0}x{image.ActualHeight:0}");
        }
        RenderWindow(output, deck);
        deck.Close();
    }
}
