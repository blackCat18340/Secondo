using System.IO;
using System.Reflection;
using System.Windows.Controls;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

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
            // The level a fader shows is where its strip splits: the fill
            // row's share upright, the fill column's lying down.
            double ShownLevel()
            {
                var strip = ((Grid)views[volume.Id].Content).Children.OfType<Grid>().Single();
                return strip.RowDefinitions.Count == 2 ? strip.RowDefinitions[1].Height.Value : strip.ColumnDefinitions[0].Width.Value;
            }
            double confirmedHandle = ShownLevel();
            levels[volume.Id] = .82;
            pendingLevels.Add(volume.Id);
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = volume.Id, Enabled = true, Quality = "pending", Level = .28 }]);
            double previewHandle = ShownLevel();
            if (previewHandle <= confirmedHandle) throw new InvalidOperationException("Old volume acknowledgment reverted the drag preview");
            RenderWindow(Path.Combine(output, "volume-pending.png"), deck);
            results.Add("PASS volume drag preview is retained across an older pending acknowledgment");
            pendingLevels.Remove(volume.Id);
            // A system volume knob opens where the machine's volume is, read
            // the way the phone's session reads it, not at half way.
            if (ScreenBridge.Host.Input.SystemAudioState.TryRead() is { } audio)
            {
                var knob = new VirtualDeckButton { Id = "system-volume", Title = "Volume", Control = VirtualDeckButton.DialControl,
                    Actions = [new() { Type = "volume", Value = "set" }] };
                var audioProfile = new VirtualDeckProfile { Id = "audio", Name = "Audio",
                    Pages = [new VirtualDeckPage { Id = "audio", Name = "Audio", Buttons = [knob] }] };
                var audioDeck = new VirtualDeckOverlayWindow(new VirtualDeckLayout { Columns = 1, Rows = 1,
                    Profiles = [audioProfile], DefaultProfileId = audioProfile.Id });
                try
                {
                    audioDeck.Show();
                    var shown = (Dictionary<string, VirtualDeckState>)typeof(VirtualDeckOverlayWindow).GetField("_states", flags)!.GetValue(audioDeck)!;
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    while (!shown.ContainsKey(knob.Id) && waited.ElapsedMilliseconds < 3000) { Pump(); Thread.Sleep(20); }
                    if (!shown.TryGetValue(knob.Id, out VirtualDeckState? read) || Math.Abs(read.Level - audio.VolumePercent / 100.0) > .011)
                        throw new InvalidOperationException("System volume knob did not open at the machine's volume");
                    results.Add($"PASS system volume knob opens at the machine's volume ({audio.VolumePercent}%)");
                }
                finally { audioDeck.Shutdown(); }
            }
            // Nothing of Windows' own may show around the deck. Force an
            // acrylic backdrop on it the way a tweak tool would; once it
            // activates, just outside the panel's rounded corner must still
            // be whatever is behind the window.
            var plainDeck = new VirtualDeckOverlayWindow(layout) { Left = 200, Top = 200 };
            try
            {
                System.Drawing.Color Behind(System.Windows.Point at)
                {
                    using var pixel = new System.Drawing.Bitmap(1, 1);
                    using (var graphics = System.Drawing.Graphics.FromImage(pixel))
                        graphics.CopyFromScreen((int)at.X, (int)at.Y, 0, 0, new System.Drawing.Size(1, 1));
                    return pixel.GetPixel(0, 0);
                }
                plainDeck.Show(); Pump();
                System.Windows.Point corner = plainDeck.PointToScreen(new System.Windows.Point(1, 1));
                plainDeck.Hide(); Pump(); Thread.Sleep(300);
                System.Drawing.Color desktop = Behind(corner);
                plainDeck.Show(); Pump();
                nint handle = new System.Windows.Interop.WindowInteropHelper(plainDeck).Handle;
                int acrylic = 3;
                _ = DwmSetWindowAttribute(handle, 38, ref acrylic, sizeof(int));
                plainDeck.Activate();
                var settle = System.Diagnostics.Stopwatch.StartNew();
                while (settle.ElapsedMilliseconds < 600) { Pump(); Thread.Sleep(20); }
                System.Drawing.Color shown = Behind(corner);
                int change = Math.Abs(shown.R - desktop.R) + Math.Abs(shown.G - desktop.G) + Math.Abs(shown.B - desktop.B);
                if (change > 6) throw new InvalidOperationException($"A backdrop shows around the deck (corner changed by {change})");
                results.Add($"PASS no backdrop around the deck, even when one is forced (corner change {change})");
            }
            finally { plainDeck.Shutdown(); }
            File.WriteAllLines(Path.Combine(output, "result.txt"), results);
        }
        finally { deck.Shutdown(); }
        void VerifyVolume(bool known)
        {
            Pump();
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            // A known level fills a strip and reads its number; an unknown one
            // shows neither, only a dash.
            var fader = (Grid)views[volume.Id].Content;
            if (fader.Children.OfType<Grid>().Any() != known
                || !fader.Children.OfType<TextBlock>().Any(text => text.Text == (known ? "73" : "—")))
                throw new InvalidOperationException("Unknown volume has a fabricated slider position");
            // The knob draws its own reading, so read what it was given.
            var knob = ((Grid)views[dial.Id].Content).Children.OfType<System.Windows.FrameworkElement>().Single(element => element.GetType().Name == "Knob");
            object Given(string name) => knob.GetType().GetFields(flags).Single(field => field.Name.StartsWith("<" + name + ">", StringComparison.Ordinal)).GetValue(knob)!;
            if ((bool)Given("known") != known || known && Math.Round((double)Given("value") * 100) != 73)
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
