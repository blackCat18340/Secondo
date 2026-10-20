using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void TestPlaylistControls(string output)
    {
        Directory.CreateDirectory(output);
        string oldStore = SpotifyStore.TargetName;
        SpotifyStore.TargetName = "ScreenBridge/PlaylistUiCheck/" + Guid.NewGuid().ToString("N");
        var results = new List<string>();
        VirtualDeckPlaylistWindow? picker = null;
        VirtualDeckOverlayWindow? deck = null;
        try
        {
            const string first = "spotify:playlist:first", second = "spotify:playlist:second", third = "spotify:playlist:third";
            SpotifyClient.SpotifyPlaylist[] rows =
            [
                new("Morning", first, "", "playlist", 25, ""),
                new("Focus", second, "", "playlist", 42, ""),
                new("Evening", third, "", "playlist", 18, ""),
            ];
            var art = new DrawingVisual();
            using (var drawing = art.RenderOpen()) drawing.DrawRectangle(Brushes.SeaGreen, null, new Rect(0, 0, 64, 64));
            var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(art);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream(); png.Save(bytes);
            string cover = Convert.ToBase64String(bytes.ToArray());
            var attempts = new Dictionary<string, int>();
            int active = 0, peak = 0;
            picker = new VirtualDeckPlaylistWindow(rows, "https://open.spotify.com/intl-zh-TW/playlist/third?si=example")
            {
                Left = -4000, Top = -4000, ShowInTaskbar = false,
                CoverReader = async (uri, ct) =>
                {
                    attempts[uri] = attempts.GetValueOrDefault(uri) + 1;
                    active++; peak = Math.Max(peak, active);
                    try { await Task.Delay(30, ct); return uri == first && attempts[uri] == 1 ? "" : cover; }
                    finally { active--; }
                },
            };
            picker.Show(); Pump();
            var list = (ListBox)picker.FindName("PlaylistList");
            var search = (TextBox)picker.FindName("SearchBox");
            var accept = (Button)picker.FindName("AcceptButton");
            Check("opening settings selects the existing localized share link", SelectedUri() == third);
            search.Text = "Morning"; Pump();
            Check("search does not select its first or only result", list.SelectedItem == null && !accept.IsEnabled);
            search.Clear(); Pump();
            Check("clearing search restores the configured selection", SelectedUri() == third);
            list.SelectedIndex = 1;
            search.Text = "Evening"; Pump(); search.Clear(); Pump();
            Check("an explicit new selection survives later filtering", SelectedUri() == second);
            Wait(() => list.Items.Cast<VirtualDeckPlaylistWindow.Row>().All(row => row.Cover != null));
            Check("visible playlist covers render and a transient failure retries once",
                attempts.GetValueOrDefault(first) == 2 && attempts.GetValueOrDefault(second) == 1
                && attempts.GetValueOrDefault(third) == 1 && peak <= 3);
            RenderWindow(Path.Combine(output, "picker-selected.png"), picker);
            picker.Close();
            picker = new VirtualDeckPlaylistWindow(rows) { Left = -4000, Top = -4000, ShowInTaskbar = false,
                CoverReader = (_, _) => Task.FromResult(cover) };
            picker.Show(); Pump(); list = (ListBox)picker.FindName("PlaylistList");
            Check("an unconfigured key opens with no selected playlist", list.SelectedItem == null);
            picker.Close(); picker = null;

            results.AddRange(TestSpotifyTargetNames(output, rows, cover));
            results.AddRange(TestPlaylistPreviewCovers(output));

            var currentKey = new VirtualDeckButton { Id = "current", Icon = "spotifylist", Color = "#1DB954",
                Actions = [new() { Type = "spotify", Value = "play", Settings = new() { ["uri"] = third } }] };
            var otherKey = System.Text.Json.JsonSerializer.Deserialize<VirtualDeckButton>(System.Text.Json.JsonSerializer.Serialize(currentKey))!;
            otherKey.Id = "other"; otherKey.Column = 1;
            otherKey.Actions[0].Settings["uri"] = first;
            var page = new VirtualDeckPage { Id = "main", Name = "Main", Buttons = [currentKey, otherKey] };
            var profile = new VirtualDeckProfile { Id = "default", Name = "Default", Pages = [page] };
            deck = new VirtualDeckOverlayWindow(new VirtualDeckLayout { Columns = 2, Rows = 1,
                Profiles = [profile], DefaultProfileId = profile.Id }) { Left = -4000, Top = -4000, ShowInTaskbar = false };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            ((CancellationTokenSource)typeof(VirtualDeckOverlayWindow).GetField("_monitorLifetime", flags)!.GetValue(deck)!).Cancel();
            var apply = typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", flags)!;
            deck.Show(); Pump();
            var snapshot = new SpotifyClient.SpotifySnapshot(false, "Song", "Artist", "", .3, false, false,
                "song", Context: third, ContextKnown: true);
            foreach (var key in page.Buttons)
            {
                var state = SpotifyClient.StateForButton(key, snapshot, false); state.IconData = cover;
                apply.Invoke(deck, [state]);
            }
            Pump();
            var views = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", flags)!.GetValue(deck)!;
            Color green = FromSpec(VirtualDeckStyle.ToggleOnBorder);
            Check("the current paused playlist has a green glow", views[currentKey.Id].Effect is DropShadowEffect glow && glow.Color == green);
            Check("other playlists have a neutral border and no red glow",
                ((SolidColorBrush)views[otherKey.Id].BorderBrush).Color == FromSpec(VirtualDeckStyle.FaceBorder)
                && views[otherKey.Id].Effect is DropShadowEffect unlit && unlit.Color == Colors.Black);
            RenderWindow(Path.Combine(output, "deck-paused.png"), deck);
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = currentKey.Id, Active = true,
                StateKnown = false, Quality = "stale", IconData = cover }]); Pump();
            Check("a bounded stale context indicator retains the green glow", views[currentKey.Id].Effect is DropShadowEffect held && held.Color == green);
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = currentKey.Id, Active = false, IconData = cover }]); Pump();
            Check("a confirmed different playlist clears the previous glow",
                views[currentKey.Id].Effect is DropShadowEffect cleared && cleared.Color == Colors.Black);
            apply.Invoke(deck, [new VirtualDeckState { ButtonId = currentKey.Id, Active = true,
                StateKnown = false, Quality = "unknown", IconData = cover }]); Pump();
            Check("unknown context does not invent an active playlist appearance",
                ((SolidColorBrush)views[currentKey.Id].BorderBrush).Color == FromSpec(VirtualDeckStyle.FaceBorder));
            File.WriteAllLines(Path.Combine(output, "result.txt"), results);

            string? SelectedUri() => (list.SelectedItem as VirtualDeckPlaylistWindow.Row)?.Source?.Uri;
            Color FromSpec(uint value) => Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
            void Check(string name, bool pass)
            {
                if (!pass) throw new InvalidOperationException(name);
                results.Add("PASS " + name);
            }
            void Wait(Func<bool> ready)
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!ready() && DateTime.UtcNow < deadline) { Pump(); Thread.Sleep(10); }
                Check("cover loading completes within its retry budget", ready());
            }
        }
        finally
        {
            picker?.Close(); deck?.Close();
            SpotifyStore.TargetName = oldStore;
        }
    }

    private static IReadOnlyList<string> TestSpotifyTargetNames(string output, SpotifyClient.SpotifyPlaylist[] rows, string cover)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var results = new List<string>();
        VirtualDeckEditor? editor = null;
        var key = new VirtualDeckButton { Id = "playlist", Icon = "spotifylist", Color = "#1DB954",
            Actions = [new() { Type = "spotify", Value = "play", Settings = new() { ["uri"] = rows[2].Uri } }] };
        var page = new VirtualDeckPage { Id = "main", Name = "Main", Buttons = [key] };
        var profile = new VirtualDeckProfile { Id = "default", Name = "Default", Pages = [page] };
        var layout = new VirtualDeckLayout { Columns = 2, Rows = 1, Profiles = [profile], DefaultProfileId = profile.Id };
        try
        {
            int nameReads = 0;
            editor = Open(layout);
            editor.SpotifyTargetNameReader = (_, _) => { nameReads++; return Task.FromResult(""); };
            typeof(VirtualDeckEditor).GetField("_spotifyLibrary", flags)!.SetValue(editor, rows);
            var action = SelectKey();
            var text = (TextBlock)editor.FindName("SpotifyTargetNameText");
            var raw = (TextBox)editor.FindName("ActionValue2TextBox");
            Check("the selected playlist name is visible instead of its URI",
                text.Text == rows[2].Name && ((FrameworkElement)editor.FindName("SpotifyTargetPanel")).IsVisible
                && raw.Visibility == Visibility.Collapsed && nameReads == 0);
            Check("a legacy URI resolves from the existing library without a new read",
                action.Settings["targetName"] == rows[2].Name && action.Settings["uri"] == rows[2].Uri);
            Check("editing resolves names on a clone, not the caller's unsaved layout", !key.Actions[0].Settings.ContainsKey("targetName"));
            RenderWindow(Path.Combine(output, "editor-selected-name.png"), editor, close: false);

            SetTarget(rows[1].Uri, rows[1].Name);
            Check("choosing another playlist saves its name and actual playback URI separately",
                text.Text == rows[1].Name && action.Settings["targetName"] == rows[1].Name
                && action.Settings["uri"] == rows[1].Uri && action.Settings["targetNameUri"] == rows[1].Uri);
            var saved = editor.Layout;
            editor.Close();
            // JSON roundtrip represents saving and reopening the settings.
            layout = System.Text.Json.JsonSerializer.Deserialize<VirtualDeckLayout>(System.Text.Json.JsonSerializer.Serialize(saved))!;
            editor = Open(layout);
            editor.SpotifyTargetNameReader = (_, _) => { nameReads++; return Task.FromResult("Unexpected read"); };
            action = SelectKey(); text = (TextBlock)editor.FindName("SpotifyTargetNameText");
            Check("reopening settings retains the chosen name without a network lookup",
                text.Text == rows[1].Name && action.Settings["uri"] == rows[1].Uri && nameReads == 0);

            string longName = "夜晚的播放清單 · Focus and favourite soundtracks for a long working session";
            SetTarget(rows[1].Uri, longName);
            var selector = (Button)editor.FindName("SpotifyPickButton");
            Check("long playlist names retain their full text without expanding the selector",
                text.Text == longName && text.TextTrimming == TextTrimming.CharacterEllipsis
                && text.ActualWidth <= selector.ActualWidth - selector.Padding.Left - selector.Padding.Right);
            RenderWindow(Path.Combine(output, "editor-long-name.png"), editor, close: false);
            Check("rendering a saved long name does not trigger a name lookup", nameReads == 0);

            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.SpotifyTargetNameReader = (_, ct) => { nameReads++; return pending.Task.WaitAsync(ct); };
            SetTarget(rows[2].Uri, "");
            Check("old settings never expose the raw URI while their name loads", text.Text == "Playlist" || text.Text == "播放清單");
            typeof(VirtualDeckEditor).GetMethod("RefreshSpotifyTarget", flags)!.Invoke(editor, [action]);
            Check($"repeated inspector refreshes share one name read (reads={nameReads})", nameReads == 1);
            SetTarget(rows[0].Uri, rows[0].Name);
            pending.SetResult("Old late response"); Pump(); Thread.Sleep(30); Pump();
            Check("a late name response cannot overwrite a newly selected playlist",
                text.Text == rows[0].Name && action.Settings["uri"] == rows[0].Uri && action.Settings["targetName"] == rows[0].Name);

            pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            SetTarget("spotify:playlist:new", "");
            SetTarget("spotify:playlist:new", "Fresh picker name");
            pending.SetResult("Older cached name"); Pump(); Thread.Sleep(30); Pump();
            Check("a late lookup cannot overwrite a fresh name for the same URI", text.Text == "Fresh picker name");

            editor.SpotifyTargetNameReader = (_, _) => { nameReads++; return Task.FromResult("Song title"); };
            SetTarget("https://open.spotify.com/intl-zh-TW/track/example?si=share", ""); Pump();
            Check("pasting a track link keeps a playable URI but shows the track name",
                action.Settings["uri"] == "spotify:track:example" && text.Text == "Song title");
            SetTarget("spotify:album:example", "Album title");
            Check("album selections also retain their names", text.Text == "Album title" && action.Settings["uri"] == "spotify:album:example");
            action.Type = "windowhotkey"; action.Value = "CTRL+1"; action.Settings["window"] = "notepad";
            typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null); Pump();
            raw = (TextBox)editor.FindName("ActionValue2TextBox");
            Check("non-Spotify actions retain their editable second field",
                raw.IsVisible && !raw.IsReadOnly && raw.Text == "notepad"
                && ((FrameworkElement)editor.FindName("SpotifyTargetPanel")).Visibility == Visibility.Collapsed);
            action.Type = "spotify"; action.Value = "play";
            editor.SpotifyTargetNameReader = (_, ct) => Task.Delay(10_000, ct).ContinueWith(_ => "After close", ct);
            SetTarget("spotify:playlist:close", "");
            editor.Close();
            Pump();
            Check("closing the editor cancels an unfinished name lookup without changing the selection",
                !action.Settings.ContainsKey("targetName"));
            editor = null;
            return results;

            VirtualDeckEditor Open(VirtualDeckLayout source)
            {
                var window = new VirtualDeckEditor(source, "Desktop", 1920, 1080)
                    { Left = -4000, Top = -4000, ShowInTaskbar = false, Width = 1380, Height = 840,
                        SpotifyPreviewCoverReader = (_, _) => Task.FromResult(cover) };
                window.Show(); Pump();
        // Components are always visible; there is no workspace tab.
                return window;
            }
            VirtualDeckAction SelectKey()
            {
                var current = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
                typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, current.Buttons[0]);
                typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null);
                typeof(VirtualDeckEditor).GetMethod("KeyActions_Click", flags)!.Invoke(editor, [editor, new RoutedEventArgs(Button.ClickEvent)]); Pump();
                return current.Buttons[0].Actions[0];
            }
            void SetTarget(string uri, string name)
            {
                typeof(VirtualDeckEditor).GetMethod("SetSpotifyTarget", flags)!.Invoke(editor, [action, uri, name]); Pump();
            }
            void Check(string name, bool pass)
            {
                if (!pass) throw new InvalidOperationException(name);
                results.Add("PASS " + name);
            }
        }
        finally { editor?.Close(); }
    }
}
