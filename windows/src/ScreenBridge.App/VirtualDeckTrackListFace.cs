using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenBridge.App;

public sealed class VirtualDeckTrackListFace : UserControl
{
    private readonly ListBox _rows = new();
    private readonly HashSet<Border> _artworks = [];
    private ScrollViewer? _scroll;
    private string _signature = "";
    private string _contextId = "";
    private bool _busy;
    private bool _updating;
    private bool _hasMore;
    private bool _paging;
    private string _pageToken = "";
    private string _requestedPage = "";
    private Func<string, Task>? _select;
    private double _corner;
    private double _ballDiameter = 12;
    private ScrollBar? _bar;
    private static readonly SolidColorBrush Ink = new(Color.FromRgb(240, 243, 245));
    private static readonly SolidColorBrush Muted = new(Color.FromRgb(151, 164, 170));
    private static readonly SolidColorBrush Green = new(Color.FromRgb(29, 215, 96));
    private static readonly SolidColorBrush PlayingBackground = new(Color.FromArgb(28, 29, 215, 96));
    private static readonly Dictionary<string, BitmapImage> Covers = new();

    public VirtualDeckTrackListFace()
    {
        _rows.Background = Brushes.Transparent;
        _rows.BorderThickness = new Thickness(0);
        _rows.Padding = new Thickness(0);
        _rows.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _rows.Focusable = false;
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_rows, ScrollBarVisibility.Auto);
        ScrollViewer.SetPanningMode(_rows, PanningMode.VerticalOnly);
        ScrollViewer.SetCanContentScroll(_rows, true);
        VirtualizingPanel.SetIsVirtualizing(_rows, true);
        VirtualizingPanel.SetVirtualizationMode(_rows, VirtualizationMode.Recycling);
        // A row at a time, so the list never comes to rest halfway through
        // one: the song cut off by the edge is the song someone means to
        // click. The phone's list settles onto a row the same way.
        VirtualizingPanel.SetScrollUnit(_rows, ScrollUnit.Item);
        var viewport = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ScrollViewer");
        viewport.SetValue(ScrollViewer.CanContentScrollProperty, true);
        viewport.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        viewport.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        viewport.SetValue(ScrollViewer.PanningModeProperty, PanningMode.VerticalOnly);
        viewport.SetValue(FocusableProperty, false);
        viewport.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter), "ItemsPresenter"));
        var listSurface = new FrameworkElementFactory(typeof(Border));
        listSurface.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            { RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        listSurface.AppendChild(viewport);
        _rows.Template = new ControlTemplate(typeof(ListBox)) { VisualTree = listSurface };
        var container = new Style(typeof(ListBoxItem));
        container.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        container.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
        container.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        container.Setters.Add(new Setter(FocusableProperty, false));
        var containerFace = new FrameworkElementFactory(typeof(ContentPresenter));
        container.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(ListBoxItem)) { VisualTree = containerFace }));
        var item = new FrameworkElementFactory(typeof(ContentPresenter));
        item.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding()
            { Converter = new RowFactoryConverter() });
        _rows.ItemTemplate = new DataTemplate { VisualTree = item };
        _rows.ItemContainerStyle = container;
        Content = _rows;
        Loaded += (_, _) =>
        {
            _scroll = FindScroll(_rows);
            _bar = _scroll == null ? null : FindVerticalBar(_scroll);
            ConfigureScrollBall();
            UpdateClips();
            RequestMore();
        };
        SizeChanged += (_, _) => UpdateClips();
        _rows.SizeChanged += (_, _) => UpdateClips();
        _rows.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            UpdateArtworkClips();
            RequestMore();
        }));
        ClipToBounds = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
    }

    public void Update(VirtualDeckButton key, VirtualDeckTrackListState? state, double cell,
        Func<string, Task>? select = null)
    {
        state ??= new() { Message = "loading" };
        bool recovered = ToolTip is string previousError && previousError.Length > 0 && state.Error.Length == 0;
        ToolTip = state.Error.Length > 0 ? state.Error : null;
        if (recovered) _requestedPage = "";
        _select = select;
        _hasMore = state.HasMore && state.Rows.Count > 0 && state.Error.Length == 0;
        _pageToken = key.Id + ":" + state.ContextId + ":" + state.Rows.Count
            + ":" + state.Rows.FirstOrDefault()?.Id + ":" + state.Rows.LastOrDefault()?.Id;
        string signature = JsonSerializer.Serialize(state) + $"{cell}:{VirtualDeckTrackListOptions.FontSize(key)}:"
            + $"{VirtualDeckTrackListOptions.CoverSize(key)}:{VirtualDeckTrackListOptions.ShowArtist(key)}";
        if (_signature == signature) return;
        _signature = signature;
        _scroll ??= FindScroll(_rows);
        bool contextChanged = _contextId != state.ContextId;
        double offset = contextChanged ? 0 : _scroll?.VerticalOffset ?? 0;
        _contextId = state.ContextId;
        double scale = cell / 96;
        _ballDiameter = Math.Clamp(12 * scale, 12, 16);
        ConfigureScrollBall();
        _corner = Math.Max(0, cell * VirtualDeckStyle.CornerRatio - Math.Max(1, cell * VirtualDeckStyle.BorderRatio));
        double font = Math.Max(1, VirtualDeckTrackListOptions.FontSize(key) * scale);
        double cover = Math.Max(1, VirtualDeckTrackListOptions.CoverSize(key) * scale);
        bool artist = VirtualDeckTrackListOptions.ShowArtist(key);
        _updating = true;
        var faces = new System.Collections.ObjectModel.ObservableCollection<Func<UIElement>>();
        double padding = Math.Max(4, 8 * scale);
        _rows.Margin = new Thickness(padding, 0, padding, 0);
        UpdateClips();
        int rowIndex = 0;
        foreach (VirtualDeckTrackRow row in state.Rows)
        {
            bool firstRow = rowIndex == 0;
            bool lastRow = rowIndex == state.Rows.Count - 1;
            rowIndex++;
            faces.Add(() =>
            {
            bool playing = row.Current && row.Playing;
            var grid = new Grid { Margin = new Thickness(6 * scale, 5 * scale, 6 * scale, 5 * scale), MinHeight = Math.Max(42, cover) };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(cover) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(8 * scale) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var art = new Border { Width = cover, Height = cover, Background = new SolidColorBrush(Color.FromRgb(38, 47, 50)),
                CornerRadius = new CornerRadius(4 * scale), VerticalAlignment = VerticalAlignment.Center,
                Clip = new RectangleGeometry(new Rect(0, 0, cover, cover), 4 * scale, 4 * scale) };
            art.Loaded += (_, _) => { _artworks.Add(art); UpdateArtworkClip(art); };
            art.Unloaded += (_, _) => _artworks.Remove(art);
            BitmapImage? image = Cover(row.ImageUrl);
            art.Child = image != null ? new Image { Source = image, Stretch = Stretch.UniformToFill }
                // A song with no cover yet: the shared drawing, so the row
                // looks the same here as it does on the phone.
                : new System.Windows.Shapes.Path {
                    Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For("spotify")),
                    Fill = Muted, Stretch = Stretch.Uniform,
                    Width = cover * .45 * VirtualDeckGlyphs.InkRatio,
                    Height = cover * .45 * VirtualDeckGlyphs.InkRatio,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center };
            grid.Children.Add(art);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = row.Title, FontSize = font, Foreground = playing ? Green : Ink,
                FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
            if (artist && row.Artist.Length > 0) text.Children.Add(new TextBlock { Text = row.Artist,
                FontSize = Math.Max(1, font * .78), Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2 * scale, 0, 0) });
            Grid.SetColumn(text, 2); grid.Children.Add(text);
            var button = RowButton(grid);
            button.Margin = new Thickness(0, firstRow ? padding : 0, 0, lastRow ? padding : 0);
            button.Background = playing ? PlayingBackground : Brushes.Transparent;
            button.Tag = row.Id;
            button.ToolTip = row.Title + (row.Artist.Length > 0 ? " — " + row.Artist : "");
            System.Windows.Automation.AutomationProperties.SetName(button, row.Title);
            button.IsEnabled = row.Enabled;
            button.Opacity = row.Enabled ? 1 : .45;
            AttachSelect(button, row.Id, select);
            return button;
            });
        }
        if (state.Message.Length > 0)
            faces.Add(() => new TextBlock { Text = Message(state.Message), ToolTip = state.Error.Length > 0 ? state.Error : null,
                Foreground = Muted, FontSize = font, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 12, 8, 12) });
        _rows.ItemsSource = faces;
        _scroll?.ScrollToVerticalOffset(offset);
        if (contextChanged && faces.Count > 0) _rows.ScrollIntoView(faces[0]);
        _updating = false;
        if (recovered) Dispatcher.BeginInvoke((Action)RequestMore);
    }

    private void UpdateClips()
    {
        Clip = RoundedClip(RenderSize, _corner);
        var rowsClip = new RectangleGeometry(new Rect(-_rows.Margin.Left, 0,
            RenderSize.Width, RenderSize.Height), _corner, _corner);
        rowsClip.Freeze();
        _rows.Clip = rowsClip;
        UpdateArtworkClips();
    }

    private void UpdateArtworkClips()
    {
        foreach (Border art in _artworks) UpdateArtworkClip(art);
    }

    private void UpdateArtworkClip(Border art)
    {
        if (!art.IsDescendantOf(this) || art.Clip is not RectangleGeometry clip) return;
        Point origin = art.TransformToAncestor(this).Transform(new Point(0, 0));
        double top = Math.Clamp(-origin.Y, 0, art.Height);
        double bottom = Math.Clamp(ActualHeight - origin.Y, top, art.Height);
        clip.Rect = new Rect(0, top, art.Width, bottom - top);
    }

    private static RectangleGeometry RoundedClip(Size size, double radius)
    {
        var clip = new RectangleGeometry(new Rect(size), radius, radius);
        clip.Freeze();
        return clip;
    }

    private void ConfigureScrollBall()
    {
        if (_bar == null) return;
        _bar.Width = 24;
        _bar.Background = Brushes.Transparent;
        _bar.Tag = _ballDiameter;
        _bar.Template = (ControlTemplate)FindResource("VirtualDeckTrackListScrollBar");
        System.Windows.Automation.AutomationProperties.SetName(_bar,
            LocalizationManager.Text("捲動歌曲清單", "Scroll tracks"));
    }

    private async void RequestMore()
    {
        if (_updating || _scroll == null || _select == null || !_hasMore || _rows.Items.Count == 0
            || _scroll.ViewportHeight <= 0) return;
        // Rows, not pixels: the list scrolls a row at a time so it never
        // rests halfway through one, and these numbers count rows with it.
        // Two rows from the end, or half a screen for a tall key.
        double remaining = _scroll.ScrollableHeight - _scroll.VerticalOffset;
        if (remaining > Math.Max(2, _scroll.ViewportHeight * .5))
        {
            if (!_paging) _requestedPage = "";
            return;
        }
        if (_paging || _busy || _requestedPage == _pageToken) return;
        _requestedPage = _pageToken;
        _paging = true;
        try { await _select("more"); }
        finally { _paging = false; }
    }

    private sealed class RowFactoryConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is Func<UIElement> build ? build() : DependencyProperty.UnsetValue;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private static ScrollViewer? FindScroll(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScroll(VisualTreeHelper.GetChild(root, i)) is ScrollViewer found) return found;
        return null;
    }

    private static ScrollBar? FindVerticalBar(DependencyObject root)
    {
        if (root is ScrollBar { Orientation: Orientation.Vertical } bar) return bar;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindVerticalBar(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private void AttachSelect(Button button, string rowId, Func<string, Task>? select)
    {
        Point down = default;
        bool moved = false;
        button.PreviewMouseLeftButtonDown += (_, e) => { down = e.GetPosition(this); moved = false; };
        button.PreviewMouseMove += (_, e) =>
        {
            Point current = e.GetPosition(this);
            if (e.LeftButton == MouseButtonState.Pressed && ((current - down).Length > 8)) moved = true;
        };
        button.Click += async (_, e) =>
        {
            e.Handled = true;
            if (moved || _busy || select == null) return;
            _busy = true;
            try { await select(rowId); }
            finally { _busy = false; }
        };
    }

    private static Button RowButton(UIElement content)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            { RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(28, 180, 200, 210))));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(48, 50, 170, 200))));
        template.Triggers.Add(focus);
        var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(64, 50, 170, 200))));
        template.Triggers.Add(pressed);
        return new Button { Content = content, Template = template, Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(3), MinHeight = 44 };
    }

    private static BitmapImage? Cover(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https"
            || !(uri.Host.EndsWith(".scdn.co", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".spotifycdn.com", StringComparison.OrdinalIgnoreCase))) return null;
        if (Covers.TryGetValue(url, out BitmapImage? cached)) return cached;
        try
        {
            var image = new BitmapImage(); image.BeginInit(); image.DecodePixelWidth = 96;
            image.UriSource = uri; image.EndInit();
            if (Covers.Count >= 128) Covers.Remove(Covers.Keys.First());
            Covers[url] = image; return image;
        }
        catch (Exception error) when (error is UriFormatException or System.IO.IOException or NotSupportedException) { return null; }
    }

    public static string Message(string message) => message switch
    {
        "loading" => LocalizationManager.Text("載入歌曲…", "Loading tracks…"),
        "disconnected" => LocalizationManager.Text("請連接 Spotify", "Connect Spotify"),
        "idle" => LocalizationManager.Text("電腦上的 Spotify 尚未播放", "Start playback on this PC"),
        "unavailable" => LocalizationManager.Text("無法讀取歌曲清單", "Track list unavailable"),
        "rateLimited" => LocalizationManager.Text("Spotify 暫時限制請求，稍後自動重試", "Spotify is rate limiting requests. Retrying automatically."),
        "quotaExceeded" => LocalizationManager.Text("Spotify API 配額已用完。本機播放控制仍可使用。", "Spotify API quota exhausted. Local playback controls remain available."),
        _ => LocalizationManager.Text("沒有歌曲", "No tracks"),
    };

}
