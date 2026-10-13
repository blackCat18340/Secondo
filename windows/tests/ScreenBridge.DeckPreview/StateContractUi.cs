using System.IO;
using System.Reflection;
using System.Windows.Controls;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestStateContractUi(string output)
    {
        Directory.CreateDirectory(output);
        var key = new VirtualDeckButton { Id = "power", Title = "Power", Icon = "power", Toggle = true, Action = "hotkey", Value = "CTRL+P" };
        var volume = new VirtualDeckButton { Id = "volume", Title = "Volume", Column = 1, RowSpan = 2,
            Control = VirtualDeckButton.FaderControl, Actions = [new() { Type = "spotify", Value = "volume" }] };
        var dial = new VirtualDeckButton { Id = "volume-dial", Title = "Volume", Row = 1,
            Control = VirtualDeckButton.DialControl, Actions = [new() { Type = "spotify", Value = "volume" }] };
        var page = new VirtualDeckPage { Id = "main", Name = "Main", Buttons = [key, volume, dial] };
        var profile = new VirtualDeckProfile { Id = "default", Name = "Default", Pages = [page] };
        var layout = new VirtualDeckLayout { Columns = 2, Rows = 2, Profiles = [profile], DefaultProfileId = profile.Id };
        var deck = new VirtualDeckOverlayWindow(layout);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        // This is a rendering contract, not an observation of the user's
        // Spotify account. Inject every state and disable background providers.
        ((System.Threading.CancellationTokenSource)typeof(VirtualDeckOverlayWindow)
            .GetField("_monitorLifetime", flags)!.GetValue(deck)!).Cancel();
        var apply = typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", flags)!;
        var results = new List<string>();
        var playlist = new VirtualDeckButton { Title = "Spotify playlist", ShowTitle = true,
            Actions = [new() { Type = "spotify", Value = "play" }] };
        if (VirtualDeckButtonSemantics.HasVisibleTitle(playlist)) throw new InvalidOperationException("Default playlist title is visible");
        playlist.Title = "Spotify 播放清單";
        if (VirtualDeckButtonSemantics.HasVisibleTitle(playlist)) throw new InvalidOperationException("Default Chinese playlist title is visible");
        playlist.Title = "Road trip";
        if (!VirtualDeckButtonSemantics.HasVisibleTitle(playlist)) throw new InvalidOperationException("Custom playlist title was hidden");
        playlist.ShowTitle = false;
        var playlistContent = new System.Windows.Controls.Grid();
        VirtualDeckDisplayKey.Build(playlistContent, playlist, null, null, System.Windows.Media.Brushes.White, 100, "\uE8F1");
        if (playlistContent.Children.OfType<VirtualDeckMarquee>().Any()
            || playlistContent.Children.OfType<System.Windows.Controls.Grid>().Any())
            throw new InvalidOperationException("Icon-only playlist still has display text layout");
        results.Add("PASS playlist defaults are hidden, custom titles are retained, untitled playlists use icon-only layout");
        try
        {
            deck.Show(); Pump();
            foreach (var control in new[] { volume, dial })
                apply.Invoke(deck, [new VirtualDeckState { ButtonId = control.Id, Enabled = false, StateKnown = false,
                    Quality = "unknown", Source = "spotify-web-api", Level = -1 }]);
            VerifyVolume(false);
            Verify("initial");
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = key.Id, Active = true, Quality = "pending" }]);
            Verify("pending");
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = key.Id, Active = true }]);
            Verify("confirmed-on");
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = key.Id, Active = false }]);
            Verify("confirmed-off");
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = key.Id, Active = true, Quality = "stale" }]);
            Verify("stale");
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = key.Id, Enabled = false }]);
            Verify("unavailable");
            foreach (var control in new[] { volume, dial })
                apply.Invoke(deck, [new VirtualDeckState { ButtonId = control.Id, Enabled = true, StateKnown = true,
                    Quality = "confirmed", Source = "spotify-web-api", Level = .73 }]);
            VerifyVolume(true);
            RenderWindow(Path.Combine(output, "volume-confirmed.png"), deck);
            var levels = (Dictionary<string, double>)typeof(VirtualDeckOverlayWindow).GetField("_levels", flags)!.GetValue(deck)!;
            var pendingLevels = (HashSet<string>)typeof(VirtualDeckOverlayWindow).GetField("_pendingLevels", flags)!.GetValue(deck)!;
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            double confirmedHandle = ((Grid)views[volume.Id].Content).Children.OfType<Grid>().Single()
                .Children.OfType<System.Windows.Shapes.Rectangle>().Last().Margin.Bottom;
            levels[volume.Id] = .82;
            pendingLevels.Add(volume.Id);
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = volume.Id, Enabled = true, Quality = "pending", Level = .28 }]);
            double previewHandle = ((Grid)views[volume.Id].Content).Children.OfType<Grid>().Single()
                .Children.OfType<System.Windows.Shapes.Rectangle>().Last().Margin.Bottom;
            if (previewHandle <= confirmedHandle) throw new InvalidOperationException("Old volume acknowledgment reverted the drag preview");
            RenderWindow(Path.Combine(output, "volume-pending.png"), deck);
            results.Add("PASS volume drag preview is retained across an older pending acknowledgment");
            pendingLevels.Remove(volume.Id);
            File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        }
        finally { deck.Shutdown(); }
        void VerifyVolume(bool known)
        {
            Pump();
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            var fader = ((Grid)views[volume.Id].Content).Children.OfType<Grid>().Single();
            if (fader.Children.OfType<System.Windows.Shapes.Rectangle>().Count() != (known ? 3 : 1))
                throw new InvalidOperationException("Unknown volume has a fabricated slider position");
            var knob = ((Grid)views[dial.Id].Content).Children.OfType<Grid>().Single();
            if (knob.Children.OfType<TextBlock>().Single().Text != (known ? "73" : "—"))
                throw new InvalidOperationException("Volume dial shows an invented reading");
            results.Add("PASS " + (known ? "confirmed volume renders its actual level" : "unknown volume renders no false handle or percentage"));
        }
        void Verify(string name)
        {
            Pump();
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            var content = (Grid)views[key.Id].Content;
            if (content.Children.OfType<TextBlock>().Any(text => text.Tag as string == "statebadge"))
                throw new InvalidOperationException(name + " still has a state text badge");
            results.Add("PASS " + name + " uses no state text badge");
            RenderWindow(Path.Combine(output, name + ".png"), deck);
        }
    }
}
