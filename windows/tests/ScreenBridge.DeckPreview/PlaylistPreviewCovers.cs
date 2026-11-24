using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static IReadOnlyList<string> TestPlaylistPreviewCovers(string output)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        const string morning = "spotify:playlist:morning", focus = "spotify:playlist:focus", evening = "spotify:playlist:evening";
        var results = new List<string>();
        var covers = new Dictionary<string, string>
        {
            [morning] = PreviewCover("MORNING", Colors.DarkOrange, Colors.MidnightBlue),
            [focus] = PreviewCover("FOCUS", Colors.DarkSlateGray, Colors.Wheat),
            [evening] = PreviewCover("EVENING", Colors.DarkSlateBlue, Colors.Coral),
        };
        var attempts = new Dictionary<string, int>();
        var delayed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0, peak = 0;
        var keys = new[] { Key("morning", morning, "Morning", 0), Key("focus", focus, "Focus", 1),
            Key("evening", evening, "Evening", 2),
            Key("duplicate", "https://open.spotify.com/intl-zh-TW/playlist/morning?si=example", "Morning", 0, 1) };
        var page = new VirtualDeckPage { Id = "main", Name = "Playlists", Buttons = [.. keys] };
        var profile = new VirtualDeckProfile { Id = "default", Name = "Default", Pages = [page] };
        var layout = new VirtualDeckLayout { Columns = 4, Rows = 2, Profiles = [profile], DefaultProfileId = profile.Id,
            HideEmptyKeys = true };
        var editor = new VirtualDeckEditor(layout, "Desktop", 1920, 1080)
        {
            Left = -4000, Top = -4000, Width = 1380, Height = 840, ShowInTaskbar = false,
            SpotifyPreviewCoverReader = async (uri, ct) =>
            {
                attempts[uri] = attempts.GetValueOrDefault(uri) + 1;
                active++; peak = Math.Max(peak, active);
                try
                {
                    if (uri == focus) return await delayed.Task.WaitAsync(ct);
                    await Task.Delay(20, ct);
                    if (uri == morning && attempts[uri] == 1) return "";
                    return covers[uri];
                }
                finally { active--; }
            },
            SpotifyTargetNameReader = (_, _) => Task.FromResult("")
        };
        try
        {
            editor.Show(); Pump();
        // Components are always visible; there is no workspace tab.
            var currentPage = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", flags)!.GetValue(editor)!;
            var canvas = (Canvas)editor.FindName("DeckCanvas");
            Border firstView = View("morning"), secondView = View("focus");
            Wait(() => Art("morning") != null && Art("evening") != null);
            Check("opening an existing layout shows playlist covers without pressing Play", Art("morning") != null && Art("evening") != null);
            Check("a transient missing cover retries once instead of leaving a permanent glyph", attempts[morning] == 2);
            Check("duplicate URI and share-link keys share one cover load and one bitmap",
                ReferenceEquals(Art("morning"), Art("duplicate")) && attempts[morning] == 2);
            Check("cover completion preserves the key's existing drag and click container", ReferenceEquals(firstView, View("morning")));
            Check("playlist keys keep a plain LCD instead of being drawn as switches",
                View("morning").Background is RadialGradientBrush lcd
                && lcd.GradientStops[0].Color == VirtualDeckStyle.FromSpec(VirtualDeckStyle.Lcd));
            Check("cover loading is bounded to three concurrent reads", peak <= 3);

            delayed.SetResult("data:image/png;base64," + covers[focus]);
            Wait(() => Art("focus") != null);
            Check("each playlist key receives its own cover", !ReferenceEquals(Art("morning"), Art("focus"))
                && !ReferenceEquals(Art("focus"), Art("evening")));
            Check("covers arriving later do not replace the existing key container", ReferenceEquals(secondView, View("focus")));
            typeof(VirtualDeckEditor).GetField("_selected", flags)!.SetValue(editor, currentPage.Buttons[2]);
            typeof(VirtualDeckEditor).GetMethod("UpdateInspector", flags)!.Invoke(editor, null); Pump();
            RenderWindow(Path.Combine(output, "editor-playlist-covers.png"), editor, close: false);

            // Changing a URI should immediately use that URI's cover, not
            // whichever image happened to belong to this key before.
            var changing = currentPage.Buttons[1];
            changing.Actions[0].Settings["uri"] = evening;
            changing.Actions[0].Settings["targetName"] = "Evening";
            changing.Actions[0].Settings["targetNameUri"] = evening;
            Refresh();
            Check("changing a target URI uses the new cover without retaining the previous image",
                ReferenceEquals(Art("focus"), Art("evening")));
            changing.ColumnSpan = 2; changing.RowSpan = 2; changing.Column = 2;
            // Move the former right-hand key out of the resized key's area.
            currentPage.Buttons[2].Column = 1; currentPage.Buttons[2].Row = 1;
            Refresh();
            var enlarged = Art("focus")!;
            Check("resizing a playlist key keeps its cover and does not read it again",
                ReferenceEquals(enlarged, Art("evening")) && attempts[evening] == 1 && attempts[focus] == 1);
            Check("preview artwork is frozen and can be shared across key sizes", enlarged.IsFrozen);
            RenderWindow(Path.Combine(output, "editor-playlist-cover-resized.png"), editor, close: false);

            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.SpotifyPreviewCoverReader = (uri, ct) => uri == "spotify:playlist:late"
                ? pending.Task.WaitAsync(ct) : Task.FromResult(covers[uri]);
            var late = currentPage.Buttons[0];
            late.Actions[0].Settings["uri"] = "spotify:playlist:late"; Refresh();
            late.Actions[0].Settings["uri"] = evening; Refresh();
            Border latestView = View("morning");
            var expected = Art("morning");
            pending.SetResult(covers[morning]); Pump(); Thread.Sleep(30); Pump();
            Check("a late cover for the old URI cannot overwrite the newly selected playlist",
                ReferenceEquals(expected, Art("morning")) && ReferenceEquals(latestView, View("morning")));
            editor.SpotifyPreviewCoverReader = (_, ct) => Task.Delay(10_000, ct).ContinueWith(_ => covers[morning], ct);
            late.Actions[0].Settings["uri"] = "spotify:playlist:close"; Refresh();
            var lifetime = (CancellationTokenSource)typeof(VirtualDeckEditor).GetField("_spotifyTargetLifetime", flags)!.GetValue(editor)!;
            editor.Close(); Pump();
            Check("closing the editor cancels unfinished cover reads", lifetime.IsCancellationRequested);
            return results;

            Border View(string id) => canvas.Children.OfType<Border>().First(view => view.Tag is VirtualDeckButton key && key.Id == id);
            BitmapImage? Art(string id) => Visuals(View(id)).OfType<Border>()
                .Select(view => (view.Background as ImageBrush)?.ImageSource).OfType<BitmapImage>().FirstOrDefault();
            void Refresh() { typeof(VirtualDeckEditor).GetMethod("RenderDeck", flags)!.Invoke(editor, null); Pump(); }
            void Wait(Func<bool> ready)
            {
                var until = DateTime.UtcNow.AddSeconds(6);
                while (!ready() && DateTime.UtcNow < until) { Pump(); Thread.Sleep(10); }
                Check("preview cover loading finishes within its retry budget", ready());
            }
            void Check(string name, bool pass)
            {
                if (!pass) throw new InvalidOperationException(name);
                results.Add("PASS " + name);
            }
        }
        finally { editor.Close(); }

        static Color FromStyle(uint value) => Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        static VirtualDeckButton Key(string id, string uri, string name, int column, int row = 0) => new()
        {
            Id = id, Column = column, Row = row, Icon = "spotifylist", Color = "#1DB954",
            Actions = [new() { Type = "spotify", Value = "play", Settings = new()
                { ["uri"] = uri, ["targetName"] = name, ["targetNameUri"] = ScreenBridge.Host.Input.SpotifyClient.PlayableUri(uri)! } }]
        };
        static IEnumerable<DependencyObject> Visuals(DependencyObject parent)
        {
            yield return parent;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                foreach (var child in Visuals(VisualTreeHelper.GetChild(parent, i))) yield return child;
        }
    }

    private static string PreviewCover(string title, Color top, Color bottom)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(new LinearGradientBrush(top, bottom, 45), null, new Rect(0, 0, 256, 256));
            drawing.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), null, new Point(168, 92), 66, 66);
            drawing.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, new Rect(0, 178, 256, 78));
            var text = new FormattedText(title, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"), 30, Brushes.White, 1);
            drawing.DrawText(text, new Point(18, 198));
        }
        var image = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32); image.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var bytes = new MemoryStream(); encoder.Save(bytes);
        return Convert.ToBase64String(bytes.ToArray());
    }
}
