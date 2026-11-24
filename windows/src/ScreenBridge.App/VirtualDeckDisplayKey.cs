using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace ScreenBridge.App;

internal static class VirtualDeckDisplayKey
{
    internal static void Build(Grid content, VirtualDeckButton key, VirtualDeckState? state,
        BitmapImage? art, Brush accent, double cell, string glyph)
    {
        content.Tag = ("nowPlayingMetrics", cell);
        // Same LCD and proportional metrics as the Android canvas.
        double width = cell * (key.ColumnSpan + (key.ColumnSpan - 1) * VirtualDeckStyle.GapRatio)
            - 2 * VirtualDeckStyle.LcdInset(cell);
        double height = cell * (key.RowSpan + (key.RowSpan - 1) * VirtualDeckStyle.GapRatio)
            - 2 * VirtualDeckStyle.LcdInset(cell);
        if (ScreenBridge.Host.Input.SpotifyClient.ButtonOperation(key) == "play"
            && !VirtualDeckButtonSemantics.HasVisibleTitle(key))
        {
            double scale = Math.Min(1.35, 1 + (Math.Min(key.ColumnSpan, key.RowSpan) - 1) * .22);
            double size = Math.Min(Math.Min(width, height) * .8, cell * scale * VirtualDeckStyle.IconRatio);
            var picture = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(cell * .09),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            if (art != null) picture.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill };
            // The drawing, not a character in a font: the phone draws this
            // same path, and a font it may not ship cannot be the source.
            else picture.Child = new System.Windows.Shapes.Path {
                Data = GlyphGeometryConverter.For(glyph), Fill = accent, Stretch = Stretch.Uniform,
                Width = size * VirtualDeckGlyphs.InkRatio, Height = size * VirtualDeckGlyphs.InkRatio,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(picture);
            return;
        }
        double pad = cell * VirtualDeckStyle.PlaybackPadding;
        bool wide = key.ColumnSpan > key.RowSpan;
        bool compact = key.ColumnSpan == 1 && key.RowSpan == 1;
        string title = string.IsNullOrWhiteSpace(state?.Title) ? key.Title : state!.Title;
        string artist = compact ? "" : state?.Subtitle ?? "";
        if (art != null)
        {
            Bleed(content, state, art, title, artist, cell);
            return;
        }
        double titleSize = cell * (compact ? .14 : VirtualDeckStyle.PlaybackTitle);
        double artistSize = cell * VirtualDeckStyle.PlaybackArtist;
        double seekHeight = cell * VirtualDeckStyle.PlaybackSeekTarget;
        double textHeight = titleSize * 1.35 + (artist.Length > 0 ? artistSize * 1.4 + cell * .015 : 0);
        double available = height - pad * 2 - (state?.Progress >= 0 ? seekHeight + cell * .08 : 0);
        double coverSize = Math.Max(1, wide
            ? Math.Min(Math.Min(height - cell * .55, width * .28), cell * VirtualDeckStyle.PlaybackCover)
            : Math.Min(Math.Min(width - pad * 2, cell * (compact ? .4 : 1.1)), available - textHeight - cell * .08));
        var grid = new Grid { Margin = new Thickness(pad), ClipToBounds = true };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var cover = new Border { Width = coverSize, Height = coverSize,
            CornerRadius = new CornerRadius(cell * .09), VerticalAlignment = VerticalAlignment.Center };
        cover.Background = art != null ? new ImageBrush(art) { Stretch = Stretch.UniformToFill }
            : new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255));
        if (art == null) cover.Child = new System.Windows.Shapes.Path {
            Data = GlyphGeometryConverter.For(glyph), Fill = accent, Stretch = Stretch.Uniform,
            Width = coverSize * .52 * VirtualDeckGlyphs.InkRatio,
            Height = coverSize * .52 * VirtualDeckGlyphs.InkRatio,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(new VirtualDeckMarquee(title, titleSize, FontWeights.SemiBold, Brushes.White, centered: !wide)
            { Height = titleSize * 1.35 });
        if (artist.Length > 0) lines.Children.Add(new VirtualDeckMarquee(artist, artistSize, FontWeights.Normal,
            new SolidColorBrush(Color.FromArgb(0xC8, 255, 255, 255)), centered: !wide)
            { Height = artistSize * 1.4, Margin = new Thickness(0, cell * .015, 0, 0) });
        if (wide)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(coverSize) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lines.Margin = new Thickness(pad * .9, 0, 0, 0);
            Grid.SetColumn(lines, 1);
            grid.Children.Add(cover); grid.Children.Add(lines);
        }
        else
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            cover.HorizontalAlignment = HorizontalAlignment.Center;
            cover.Margin = new Thickness(0, 0, 0, cell * .08);
            stack.Children.Add(cover); stack.Children.Add(lines); grid.Children.Add(stack);
        }
        if (state?.Progress >= 0)
        {
            var track = Track(state.Progress, state.Active, cell);
            track.Margin = new Thickness(0, cell * .08, 0, 0);
            Grid.SetRow(track, 1); Grid.SetColumnSpan(track, 2); grid.Children.Add(track);
        }
        content.Children.Add(grid);
    }

    /// <summary>
    /// With a cover the art is the LCD, edge to edge, and the song sits over
    /// its darkened foot: the receiver's DeckPlaybackFace draws the same.
    /// </summary>
    private static void Bleed(Grid content, VirtualDeckState? state, BitmapImage art,
        string title, string artist, double cell)
    {
        content.Children.Add(new Border { Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill } });
        content.Children.Add(new Border
        {
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), .3),
                    new GradientStop(Color.FromArgb(0xD9, 0, 0, 0), 1),
                },
                new Point(0, 0), new Point(0, 1)),
        });
        var foot = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(cell * .14, 0, cell * .14, cell * .04),
        };
        foot.Children.Add(new VirtualDeckMarquee(title, cell * .18, FontWeights.SemiBold, Brushes.White, centered: false)
        {
            Height = cell * .18 * 1.35,
            Effect = VirtualDeckStyle.TitleShadow(),
        });
        if (artist.Length > 0)
        {
            foot.Children.Add(new VirtualDeckMarquee(artist, cell * .145, FontWeights.Normal,
                new SolidColorBrush(Color.FromArgb(0xBF, 255, 255, 255)), centered: false)
            {
                Height = cell * .145 * 1.4,
                Effect = VirtualDeckStyle.TitleShadow(),
            });
        }
        if (state?.Progress >= 0)
        {
            Grid track = Track(state.Progress, state.Active, cell);
            track.Height = cell * .2;
            foot.Children.Add(track);
        }
        content.Children.Add(foot);
    }

    private static Grid Track(double position, bool playing, double cell)
    {
        double bar = cell * VirtualDeckStyle.PlaybackTrack;
        double thumb = cell * VirtualDeckStyle.PlaybackThumb;
        var track = new Grid { Height = cell * VirtualDeckStyle.PlaybackSeekTarget, Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand, Tag = "progress" };
        track.Children.Add(new Rectangle { Height = bar, RadiusX = bar / 2, RadiusY = bar / 2,
            VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(Color.FromArgb(0x59, 255, 255, 255)) });
        track.Children.Add(new Rectangle { Height = bar, RadiusX = bar / 2, RadiusY = bar / 2,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Fill = playing ? new SolidColorBrush(Color.FromRgb(
                (byte)((VirtualDeckStyle.PlaybackAccent >> 16) & 255),
                (byte)((VirtualDeckStyle.PlaybackAccent >> 8) & 255),
                (byte)(VirtualDeckStyle.PlaybackAccent & 255)))
                : new SolidColorBrush(Color.FromArgb(0x9A, 255, 255, 255)), Tag = "progressFill" });
        track.Children.Add(new Ellipse { Width = thumb, Height = thumb, Fill = Brushes.White, Tag = "progressThumb",
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        track.DataContext = position;
        track.SizeChanged += (_, _) => UpdateProgress(track, (double)track.DataContext);
        return track;
    }

    internal static void UpdateProgress(Grid track, double position)
    {
        position = Math.Clamp(position, 0, 1);
        track.DataContext = position;
        double width = Math.Max(0, track.ActualWidth);
        foreach (FrameworkElement element in track.Children)
        {
            if (element.Tag as string == "progressFill") element.Width = width * position;
            if (element.Tag as string == "progressThumb") element.Margin = new Thickness(
                Math.Clamp(width * position - element.Width / 2, 0, Math.Max(0, width - element.Width)), 0, 0, 0);
        }
    }
}
