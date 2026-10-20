using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenBridge.App;
using ScreenBridge.Host.Input;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void RenderTrackLists(string output)
    {
        // UI fixtures never read the user's Spotify account or spend its API quota.
        string previousStore = SpotifyStore.TargetName;
        ISpotifyLocalMedia previousLocal = SpotifyClient.LocalMedia;
        SpotifyStore.TargetName = "ScreenBridge/VirtualDeck/TrackListRender/" + Guid.NewGuid().ToString("N");
        SpotifyClient.LocalMedia = new NoLocalMedia();
        try { RenderTrackListsCore(output); }
        finally { SpotifyStore.TargetName = previousStore; SpotifyClient.LocalMedia = previousLocal; }
    }

    private sealed class NoLocalMedia : ISpotifyLocalMedia
    {
        public Task<SpotifyLocalReading?> ReadAsync(System.Threading.CancellationToken ct) => Task.FromResult<SpotifyLocalReading?>(null);
        public Task<bool> ExecuteAsync(int operation, long argument, System.Threading.CancellationToken ct) => throw new InvalidOperationException("Fixture cannot control Spotify.");
        public Task<string> ArtworkAsync(string key, System.Threading.CancellationToken ct) => Task.FromResult("");
        public void Invalidate() { }
    }

    private static void RenderTrackListsCore(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        VirtualDeckTrackListState sample = new() { Rows = Enumerable.Range(0, 12).Select(i => new VirtualDeckTrackRow
        { Id = "preview-" + i, Title = new[] { "Midnight City", "Instant Crush", "Intro", "A Moment Apart", "Something About Us", "Nightcall" }[i % 6],
            Artist = new[] { "M83", "Daft Punk · Julian Casablancas", "The xx", "ODESZA", "Daft Punk", "Kavinsky" }[i % 6],
            Current = i == 0, Playing = i == 0, Next = i == 1 }).ToList() };
        var covers = (Dictionary<string, BitmapImage>)typeof(VirtualDeckTrackListFace).GetField("Covers", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        foreach (VirtualDeckTrackRow row in sample.Rows)
        {
            row.ImageUrl = "https://i.scdn.co/image/fixture-" + row.Id;
            var art = new DrawingVisual();
            using (DrawingContext dc = art.RenderOpen())
            {
                int index = sample.Rows.IndexOf(row);
                Color colour = new[] { Color.FromRgb(23, 98, 133), Color.FromRgb(142, 67, 87), Color.FromRgb(68, 85, 56), Color.FromRgb(132, 110, 62) }[index % 4];
                dc.DrawRectangle(new SolidColorBrush(colour), null, new Rect(0, 0, 96, 96));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 240, 224, 209)), null, new Point(54, 48), 28, 28);
                dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(180, 20, 28, 35)), 13), new Point(0, 83), new Point(96, 21));
            }
            var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32); bitmap.Render(art);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var data = new MemoryStream(); png.Save(data); data.Position = 0;
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = data; image.EndInit(); image.Freeze();
            covers[row.ImageUrl] = image;
        }
        VirtualDeckButton Key() => new() { Control = VirtualDeckButton.TrackListControl, ColumnSpan = 3, RowSpan = 3,
            Action = "spotify", Value = "trackList", Icon = "spotifylist", Color = "#1DB954",
            Actions = [new() { Type = "spotify", Value = "trackList", Settings = new() { ["source"] = "queue" } }] };
        var key = Key();
        int clicks = 0;
        string selected = "";
        var face = new VirtualDeckTrackListFace();
        Task Select(string id) { clicks++; selected = id; return Task.CompletedTask; }
        face.Update(key, sample, 96, Select);
        var host = new Window { Content = new Border { Padding = new Thickness(8), CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(Color.FromRgb(15, 18, 20)), Child = face }, Width = 420, Height = 360,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Left = -4000, Top = -4000 };
        host.Show(); Pump();
        SaveAuditBitmap(Path.Combine(output, "face.png"), CaptureAuditElement(host, 420, 360));

        // The shape a list actually takes after picking a song out of a
        // context Spotify will not list: the songs that scrolled past are
        // kept above the one playing, numbered below it.
        VirtualDeckTrackListState spliced = new()
        {
            ContextId = "spliced",
            Rows = sample.Rows.Select((row, i) => new VirtualDeckTrackRow
            {
                Id = "spliced-" + i, Title = row.Title, Artist = row.Artist, ImageUrl = row.ImageUrl,
                Position = i - 2, Current = i == 2, Playing = i == 2, Next = i == 3,
            }).ToList(),
        };
        face.Update(Key(), spliced, 96, Select);
        Pump();
        SaveAuditBitmap(Path.Combine(output, "face-played-above.png"), CaptureAuditElement(host, 420, 360));
        var splicedRows = AuditChildren(face).OfType<Button>().Where(b => b.Tag is string).ToList();
        // The list virtualises, so only the rows on screen are realised.
        if (splicedRows.Count == 0)
            throw new InvalidOperationException("The spliced list rendered no rows at all.");
        if (splicedRows.Count(b => b.Background is SolidColorBrush s2 && s2.Color.A != 0) != 1)
            throw new InvalidOperationException("Exactly one row must read as playing.");
        face.Update(key, sample, 96, Select);
        Pump();
        AssertRoundedContent();
        AssertRows(sample.Rows.Count);
        Button first = AuditChildren(face).OfType<Button>().First(button => button.Tag is string);
        if (first.Background is not SolidColorBrush playing || playing.Color.A == 0)
            throw new InvalidOperationException("Playing row does not have a distinct background.");
        foreach (Button other in AuditChildren(face).OfType<Button>().Where(button => button.Tag is string id && id != sample.Rows[0].Id))
            if (other.Background is not SolidColorBrush background || background.Color.A != 0)
                throw new InvalidOperationException("A non-playing row has special treatment.");
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        if (clicks != 1 || selected != sample.Rows[0].Id) throw new InvalidOperationException("Track row tap did not select exactly one song.");
        var scroll = AuditChildren(face).OfType<ScrollViewer>().First();
        first.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            { RoutedEvent = Mouse.MouseWheelEvent }); Pump();
        if (scroll.VerticalOffset <= 0 || clicks != 1) throw new InvalidOperationException("Mouse wheel did not scroll the list cleanly.");
        scroll.ScrollToTop(); Pump();
        var scrollbar = AuditChildren(face).OfType<ScrollBar>().First(bar => bar.Orientation == Orientation.Vertical);
        var track = (Track)scrollbar.Template.FindName("PART_Track", scrollbar)!;
        var ball = (System.Windows.Shapes.Ellipse)track.Thumb.Template.FindName("ScrollBall", track.Thumb)!;
        if (!double.IsNaN(track.ViewportSize) || Math.Abs(ball.ActualWidth - ball.ActualHeight) > .1
            || ball.ActualWidth < 8 || track.Thumb.ActualHeight < 24)
            throw new InvalidOperationException("Scroll thumb is not a fixed circle with an expanded hit area.");
        track.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        track.Thumb.RaiseEvent(new DragDeltaEventArgs(0, track.ActualHeight * .4) { RoutedEvent = Thumb.DragDeltaEvent });
        track.Thumb.RaiseEvent(new DragCompletedEventArgs(0, track.ActualHeight * .4, false) { RoutedEvent = Thumb.DragCompletedEvent }); Pump();
        // The list scrolls by row, not by pixel, so a drag of two fifths of
        // the track moves a share of the rows rather than a count of pixels.
        if (scroll.VerticalOffset <= scroll.ScrollableHeight * .2 || clicks != 1)
            throw new InvalidOperationException("Dragging the scroll ball did not scroll or played a song.");
        SaveAuditBitmap(Path.Combine(output, "face-ball-drag.png"), CaptureAuditElement(host, 420, 360));
        scroll.ScrollToTop(); Pump();
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * .5); Pump();
        if (scroll.VerticalOffset <= 0 || clicks != 1) throw new InvalidOperationException("Scrolling selected a song or did not move.");
        double offset = scroll.VerticalOffset;
        sample.Rows[0].Playing = false;
        face.Update(key, sample, 96, Select); Pump();
        if (Math.Abs(scroll.VerticalOffset - offset) > 1) throw new InvalidOperationException("State refresh reset scroll position.");
        SaveAuditBitmap(Path.Combine(output, "face-scrolled.png"), CaptureAuditElement(host, 420, 360));
        AssertRoundedContent();
        sample.Error = "Spotify is temporarily rate limiting requests. Retrying automatically.";
        face.Update(key, sample, 96, Select); Pump();
        if (Math.Abs(scroll.VerticalOffset - offset) > 1 || face.ToolTip as string != sample.Error)
            throw new InvalidOperationException("A temporary error erased the list's scroll position or recovery information.");
        AssertRows(sample.Rows.Count);
        AssertRoundedContent();
        SaveAuditBitmap(Path.Combine(output, "face-rate-limited.png"), CaptureAuditElement(host, 420, 360));
        sample.Error = "";
        sample.ContextId = "another-playlist";
        face.Update(key, sample, 96, Select); Pump();
        if (scroll.VerticalOffset > 1) throw new InvalidOperationException($"Changing playback context retained the old scroll offset: {scroll.VerticalOffset}.");
        var longList = new VirtualDeckTrackListState { Rows = Enumerable.Range(0, 2000).Select(i => new VirtualDeckTrackRow
            { Id = "long-" + i, Title = "A very long song title that must stay inside its row " + i, Artist = "Artist" }).ToList(), HasMore = true };
        face.Update(key, longList, 96, Select); Pump();
        if (AuditChildren(face).OfType<Button>().Count() > 40) throw new InvalidOperationException("Long track list is not virtualized.");
        int pageRequests = 0;
        var pendingPage = new TaskCompletionSource();
        Task Page(string id)
        {
            if (id != "more") throw new InvalidOperationException("Pagination selected a song.");
            pageRequests++; return pendingPage.Task;
        }
        face.Update(key, longList, 96, Page); Pump();
        if (pageRequests != 0) throw new InvalidOperationException("Pagination started before the bottom of the list.");
        scroll.ScrollToEnd(); Pump();
        if (pageRequests != 1) throw new InvalidOperationException("Scrolling to the bottom did not request one page.");
        AssertRows(longList.Rows.Count);
        longList.Rows[0].Playing = true;
        face.Update(key, longList, 96, Page); Pump();
        if (pageRequests != 1) throw new InvalidOperationException("State refresh requested the same page again.");
        pendingPage.SetResult(); Pump();
        scroll.ScrollToEnd(); Pump();
        if (pageRequests != 1) throw new InvalidOperationException("Repeated drawing requested the same page again.");
        longList.Rows.Add(new() { Id = "next-page", Title = "Next page", Artist = "Artist" });
        face.Update(key, longList, 96, Page); Pump();
        scroll.ScrollToEnd(); Pump();
        if (pageRequests != 2) throw new InvalidOperationException("The next page could not be requested.");
        longList.Error = "temporary rate limit";
        face.Update(key, longList, 96, Page); Pump();
        scroll.ScrollToEnd(); Pump();
        if (pageRequests != 2) throw new InvalidOperationException("Pagination repeated while the list was in a cooldown.");
        longList.Error = "";
        face.Update(key, longList, 96, Page); Pump();
        if (pageRequests != 3) throw new InvalidOperationException("Pagination did not resume after recovery.");
        longList.HasMore = false;
        face.Update(key, longList, 96, Page); Pump();
        scroll.ScrollToEnd(); Pump();
        if (pageRequests != 3) throw new InvalidOperationException("Pagination continued past the last page.");
        key.Actions[0].Settings["showArtist"] = "false";
        key.Actions[0].Settings["fontSize"] = "36";
        key.Actions[0].Settings["coverSize"] = "80";
        face.Update(key, sample, 96, Select); Pump();
        SaveAuditBitmap(Path.Combine(output, "face-large-text.png"), CaptureAuditElement(host, 420, 360));
        AssertRoundedContent();
        host.Width = 340; host.Height = 440; Pump();
        AssertRoundedContent();
        SaveAuditBitmap(Path.Combine(output, "face-resized.png"), CaptureAuditElement(host, 340, 440));
        face.Update(key, new() { Message = "disconnected" }, 96, Select); Pump();
        if (scrollbar.IsVisible) throw new InvalidOperationException("Scroll ball remains visible when the list does not overflow.");
        SaveAuditBitmap(Path.Combine(output, "face-disconnected.png"), CaptureAuditElement(host, 420, 360));
        face.Update(key, new() { Message = "rateLimited" }, 96, Select); Pump();
        if (!AuditChildren(face).OfType<TextBlock>().Any(text => text.Text == VirtualDeckTrackListFace.Message("rateLimited")))
            throw new InvalidOperationException("A limited cold start does not explain automatic recovery.");
        SaveAuditBitmap(Path.Combine(output, "face-cold-rate-limited.png"), CaptureAuditElement(host, 420, 360));
        face.Update(key, new() { Message = "quotaExceeded" }, 96, Select); Pump();
        if (!AuditChildren(face).OfType<TextBlock>().Any(text => text.Text == VirtualDeckTrackListFace.Message("quotaExceeded")))
            throw new InvalidOperationException("An exhausted quota is mislabeled as a temporary rate limit.");
        SaveAuditBitmap(Path.Combine(output, "face-quota-exceeded.png"), CaptureAuditElement(host, 420, 360));
        host.Close();

        sample.Rows[0].Playing = true;
        var layout = new VirtualDeckLayout { Columns = 6, Rows = 3, Pages = [new() { Buttons = [Key()] }] };
        var editor = new VirtualDeckEditor(layout, "Samsung SM-A715F", 2400, 1080)
            { Width = 1380, Height = 840, ShowInTaskbar = false, ShowActivated = false, Left = -4000, Top = -4000 };
        editor.Show(); Pump();
        ((System.Windows.Threading.DispatcherTimer)typeof(VirtualDeckEditor).GetField("_trackListPreviewTimer", instance)!.GetValue(editor)!).Stop();
        var page = (VirtualDeckPage)typeof(VirtualDeckEditor).GetField("_page", instance)!.GetValue(editor)!;
        key = page.Buttons[0];
        typeof(VirtualDeckEditor).GetField("_selected", instance)!.SetValue(editor, key);
        ((Dictionary<string, VirtualDeckTrackListState>)typeof(VirtualDeckEditor).GetField("_trackListPreviews", instance)!.GetValue(editor)!)[key.Id] = sample;
        // Components are always visible; there is no workspace tab.
        typeof(VirtualDeckEditor).GetMethod("RenderDeck", instance)!.Invoke(editor, null);
        typeof(VirtualDeckEditor).GetMethod("UpdateInspector", instance)!.Invoke(editor, null); Pump();
        SaveAuditBitmap(Path.Combine(output, "editor-queue.png"), CaptureAuditElement(editor, 1380, 840));
        // A track list is configured where every other key is configured:
        // in the action sheet. It has settings of its own and no action
        // sequence, so the sequence controls stay out of the way.
        typeof(VirtualDeckEditor).GetMethod("KeyActions_Click", instance)!
            .Invoke(editor, [editor, new RoutedEventArgs(Button.ClickEvent)]); Pump();
        if (!((FrameworkElement)editor.FindName("TrackListSettingsPanel")).IsVisible
            || ((FrameworkElement)editor.FindName("ActionButtonsRow")).IsVisible)
            throw new InvalidOperationException($"Track inspector: control={key.Control}, "
                + $"panel={((FrameworkElement)editor.FindName("TrackListSettingsPanel")).IsVisible}, "
                + $"actions={((FrameworkElement)editor.FindName("ActionButtonsRow")).IsVisible}.");
        if (editor.FindName("TrackListSourceComboBox") != null || editor.FindName("TrackListPlaylistButton") != null)
            throw new InvalidOperationException("Automatic track list still offers a manual source chooser.");
        SaveAuditBitmap(Path.Combine(output, "editor-queue.png"), CaptureAuditElement(editor, 1380, 840));
        ((TextBox)editor.FindName("TrackListFontSizeTextBox")).Text = "25";
        ((TextBox)editor.FindName("TrackListCoverSizeTextBox")).Text = "56";
        ((CheckBox)editor.FindName("TrackListArtistCheckBox")).IsChecked = false; Pump();
        if (VirtualDeckTrackListOptions.FontSize(key) != 25 || VirtualDeckTrackListOptions.CoverSize(key) != 56
            || VirtualDeckTrackListOptions.ShowArtist(key)) throw new InvalidOperationException("List appearance did not persist.");
        editor.Close();

        layout.Pages[0].Buttons.Add(Program.Key("Now playing", "spotifynow", "nowPlaying", 3, 0, 3, 2));
        layout.Pages[0].Buttons.Add(Program.Key("Play / pause", "play", "playPause", 3, 2, 1, 1));
        layout.Pages[0].Buttons.Add(Program.Key("Previous", "previous", "previous", 4, 2, 1, 1));
        layout.Pages[0].Buttons.Add(Program.Key("Next", "next", "next", 5, 2, 1, 1));

        var overlay = new VirtualDeckOverlayWindow(layout) { Left = -4000, Top = -4000, ShowInTaskbar = false, ShowActivated = false };
        overlay.Show(); Pump();
        ((System.Threading.CancellationTokenSource?)typeof(VirtualDeckOverlayWindow).GetField("_spotifyObservation", instance)!.GetValue(overlay))?.Cancel();
        var keys = (Dictionary<string, Button>)typeof(VirtualDeckOverlayWindow).GetField("_keyViews", instance)!.GetValue(overlay)!;
        var rendered = keys.Values.First(button => ((VirtualDeckButton)button.Tag).Control == VirtualDeckButton.TrackListControl);
        VirtualDeckButton shown = (VirtualDeckButton)rendered.Tag;
        typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", instance)!.Invoke(overlay,
            [new VirtualDeckState { ButtonId = shown.Id, TrackList = sample }]); Pump();
        foreach (Button tile in keys.Values.Where(tile => ((VirtualDeckButton)tile.Tag).Value != "trackList"))
        {
            var control = (VirtualDeckButton)tile.Tag;
            bool music = control.Value == "nowPlaying";
            typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", instance)!.Invoke(overlay,
                [new VirtualDeckState { ButtonId = control.Id, Active = music || control.Value == "playPause",
                    Title = music ? "Midnight City" : "", Subtitle = music ? "M83" : "", IconData = music ? Cover() : "",
                    Progress = music ? .42 : -1, Icon = control.Value == "playPause" ? "pause" : "" }]);
        }
        sample.Error = "Spotify is temporarily rate limiting requests. Retrying automatically.";
        typeof(VirtualDeckOverlayWindow).GetMethod("ApplyState", instance)!.Invoke(overlay,
            [new VirtualDeckState { ButtonId = shown.Id, StateKnown = false, TrackList = sample }]); Pump();
        if (!AuditChildren(rendered).OfType<VirtualDeckTrackListFace>().Any()) throw new InvalidOperationException("Desktop deck did not render track list face.");
        var desktopList = AuditChildren(rendered).OfType<VirtualDeckTrackListFace>().Single();
        var desktopScroll = AuditChildren(desktopList).OfType<ScrollViewer>().First();
        AuditChildren(desktopList).OfType<Button>().First(button => button.Tag is string).RaiseEvent(
            new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = Mouse.MouseWheelEvent }); Pump();
        if (desktopScroll.VerticalOffset <= 0) throw new InvalidOperationException("Desktop deck swallowed mouse wheel input.");
        desktopScroll.ScrollToTop(); Pump();
        bool dragging = (bool)typeof(VirtualDeckOverlayWindow).GetMethod("BeginDrag", instance)!.Invoke(overlay, [rendered, shown, new Point(10, 10)])!;
        if (dragging) throw new InvalidOperationException("Track list starts fader dragging.");
        SaveAuditBitmap(Path.Combine(output, "desktop.png"), CaptureAuditElement(overlay, (int)Math.Ceiling(overlay.ActualWidth), (int)Math.Ceiling(overlay.ActualHeight)));
        SaveAuditBitmap(Path.Combine(output, "desktop-rate-limited.png"), CaptureAuditElement(overlay, (int)Math.Ceiling(overlay.ActualWidth), (int)Math.Ceiling(overlay.ActualHeight)));
        overlay.Close();
        File.WriteAllText(Path.Combine(output, "result.txt"), "PASS: circular scroll ball, expanded hit area, drag without track selection, mouse wheel (list and desktop deck), hidden ball without overflow, rounded viewport and artwork pixels (initial, scrolled, large text, resized), playing-row background, uniform other rows, no state/paging labels, automatic pagination with duplicate protection, track tap, scroll, retained offset, context-change reset, 2000-row virtualization, automatic-source inspector, appearance, desktop face and control routing.");

        void AssertRoundedContent()
        {
            var list = AuditChildren(face).OfType<ListBox>().Single();
            if (face.Clip is not RectangleGeometry outer || outer.RadiusX <= 0
                || outer.Rect.Size != face.RenderSize
                || list.Clip is not RectangleGeometry inner
                || inner.RadiusX != outer.RadiusX
                || inner.Rect.Size != face.RenderSize
                || inner.Rect.X != -list.Margin.Left
                || list.Margin.Top != 0 || list.Margin.Bottom != 0)
                throw new InvalidOperationException("List viewport has a second inset or mismatched rounded clipping boundary.");
            var presenter = AuditChildren(face).OfType<ScrollContentPresenter>().Single();
            Point viewportStart = presenter.TransformToAncestor(face).Transform(new Point(0, 0));
            if (Math.Abs(viewportStart.Y) > .5 || Math.Abs(presenter.ActualHeight - face.ActualHeight) > .5)
                throw new InvalidOperationException($"Scroll content is cut at a square edge inside the rounded frame: start={viewportStart}, height={presenter.ActualHeight}, face={face.ActualHeight}, scrollPadding={AuditChildren(face).OfType<ScrollViewer>().First().Padding}, rowsPadding={list.Padding}.");
            Brush original = list.Background;
            list.Background = Brushes.Magenta;
            Pump();
            AssertCornerPixels(face, "viewport");
            list.Background = original;
            Pump();
            foreach (Border artwork in AuditChildren(face).OfType<Border>().Where(border => border.Child is Image))
            {
                if (artwork.Clip is not RectangleGeometry artworkClip)
                    throw new InvalidOperationException("Artwork lost rounded clipping.");
                Rect visible = artwork.TransformToAncestor(face).TransformBounds(artworkClip.Rect);
                if (visible.Height > 0 && (visible.Top < -.5 || visible.Bottom > face.ActualHeight + .5))
                    throw new InvalidOperationException("Partly visible artwork exposes a square cropped corner.");
                AssertCornerPixels(artwork, "artwork");
            }
        }

        static void AssertCornerPixels(FrameworkElement element, string name)
        {
            int width = (int)element.ActualWidth, height = (int)element.ActualHeight;
            Rect bounds = element.Clip is RectangleGeometry clip ? clip.Rect : new Rect(element.RenderSize);
            bounds.Intersect(new Rect(element.RenderSize));
            if (bounds.IsEmpty || bounds.Width < 3 || bounds.Height < 3) return;
            var visual = new DrawingVisual();
            using (DrawingContext drawing = visual.RenderOpen())
                drawing.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.Fill }, null, new Rect(0, 0, width, height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
            foreach (int pixel in new[] { 0, width - 1, (height - 1) * width, height * width - 1 })
                if (pixels[pixel * 4 + 3] > 80) throw new InvalidOperationException($"Square {name} corner still visible: bounds={bounds}, size={width}x{height}, pixel={pixel % width},{pixel / width}, alpha={pixels[pixel * 4 + 3]}, clip={element.Clip}.");
            if (pixels[((height / 2) * width + width / 2) * 4 + 3] < 240)
                throw new InvalidOperationException($"Rounded {name} clipping removed its centre.");
        }

        void AssertRows(int expectedRows)
        {
            string[] labels = ["Playing", "Paused", "Next", "Load more", "播放中", "已暫停", "下一首", "接下來", "載入更多"];
            if (AuditChildren(face).OfType<TextBlock>().Any(text => labels.Contains(text.Text)))
                throw new InvalidOperationException("A track row still contains a state or pagination label.");
            if (AuditChildren(face).OfType<ListBox>().Single().Items.Count != expectedRows)
                throw new InvalidOperationException("The list contains a synthetic pagination row.");
        }
    }
}
