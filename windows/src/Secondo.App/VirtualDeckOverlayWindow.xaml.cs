using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Secondo.Host.Input;
using Secondo.Monitoring;

namespace Secondo.App;

public partial class VirtualDeckOverlayWindow : Window
{
    private readonly VirtualDeckLayout _layout;
    private readonly DispatcherTimer _profileTimer = new()
    {
        Interval = TimeSpan.FromMilliseconds(300),
    };
    private readonly Stack<int> _history = [];
    private readonly Dictionary<string, double> _levels =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _queuedColors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _colorSentAt = new(StringComparer.OrdinalIgnoreCase);

    // The same three for a fader. A brightness or a colour temperature is
    // dragged exactly the way a colour is, and was the only one of them that
    // waited for the finger to come off before the light moved.
    private VirtualDeckButton? _scrubbing;
    private FrameworkElement? _scrubTrack;
    private sealed record SeekPreview(double Position, string Title, string Artist, long Expires);
    private readonly Dictionary<string, SeekPreview> _seekPreviews = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingLevels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _queuedLevels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _levelSentAt = new(StringComparer.OrdinalIgnoreCase);
    private VirtualDeckButton? _dragging;
    private Button? _dragButton;
    private Point _dragFrom;
    private double _dragStart;
    private double? _turnedFrom;
    private readonly Dictionary<string, bool> _toggleStates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, VirtualDeckState> _states =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly VirtualDeckStateFlow _stateFlow = new();
    private readonly VirtualDeckStateOrder _stateOrder = new();
    private readonly CancellationTokenSource _monitorLifetime = new();
    private Task? _monitorTask;
    private readonly Dictionary<string, Queue<double>> _monitorHistory =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _keyViews =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SemaphoreSlim> _actionGates =
        new(StringComparer.OrdinalIgnoreCase);
    private VirtualDeckProfile _profile;
    private int _pageIndex;
    private VirtualDeckButton? _heldKey;
    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private System.Windows.Threading.DispatcherTimer? _tapTimer;
    private bool _holdConsumed;
    private bool _allowClose;

    internal VirtualDeckOverlayWindow(VirtualDeckLayout source)
    {
        _layout = JsonSerializer.Deserialize<VirtualDeckLayout>(
                JsonSerializer.SerializeToUtf8Bytes(source))
            ?? VirtualDeckSettingsStore.CreateDefaultLayout();
        _cellSize = VirtualDeckStyle.DesktopCell * _layout.KeyScale;
        Secondo.Host.SmartHome.SmartHomeDeckControls.Normalize(_layout);
        Secondo.Host.SmartHome.SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        VirtualDeckProfile[] profiles = Profiles().ToArray();
        _profile = profiles.FirstOrDefault(profile => profile.Id.Equals(
                _layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase))
            ?? profiles[0];
        InitializeComponent();
        ConfigureInitialSize();
        PanelFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(
            0x40,
            0,
            0,
            0));
        Color panel = Brush(_layout.FrameColor).Color;
        PanelFrame.Background = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(Math.Clamp(_layout.PanelOpacity, 0.3, 1) * 255),
            panel.R,
            panel.G,
            panel.B));
        _profileTimer.Tick += ProfileTimer_Tick;
        _profileTimer.Start();
        SourceInitialized += (_, _) => DarkWindowChrome.NoBackdrop(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        Loaded += (_, _) =>
        {
            RebuildLayout();
            RestartSpotifyObservation();
            EnsureMonitoring();
            _ = ObserveIntegrationsAsync(_monitorLifetime.Token);
            _ = ObserveAudioAsync(_monitorLifetime.Token);
            _ = ObservePluginsAsync(_monitorLifetime.Token);
            _ = ObserveSmartHomeAsync(_monitorLifetime.Token);
        };
    }

    /// <summary>The grid the window was last sized for.</summary>
    private (int Columns, int Rows) _sizedForGrid;
    private double _sizedForKeyScale;

    private void ConfigureInitialSize()
    {
        _sizedForGrid = (_layout.Columns, _layout.Rows);
        _sizedForKeyScale = _layout.KeyScale;
        Size size = InitialWindowSize(SystemParameters.WorkArea.Size);
        Width = size.Width;
        Height = size.Height;
    }

    private Size InitialWindowSize(Size workArea)
    {
        double ratio = VirtualDeckStyle.GapRatio;
        double padding = VirtualDeckStyle.PanelPaddingRatio;
        double widthUnits = _layout.Columns
            + ratio * (_layout.Columns - 1)
            + padding * 2;
        double heightUnits = _layout.Rows
            + ratio * (_layout.Rows - 1)
            + padding * 2;
        // Only the viewport is capped by the monitor. Keys keep their
        // physical WPF size and overflow remains reachable by scrolling.
        double cell = VirtualDeckStyle.DesktopCell * _layout.KeyScale;
        double maximumWidth = Math.Max(MinWidth, workArea.Width - 64);
        double maximumHeight = Math.Max(MinHeight, workArea.Height - 64);
        // Leave a DIP for native-pixel rounding. A fractional shortfall can
        // otherwise trigger one scrollbar, which then forces the other.
        double width = Math.Ceiling(cell * widthUnits + 2) + 1;
        double height = Math.Ceiling(cell * heightUnits + 34) + 1;
        bool vertical = height > maximumHeight;
        bool horizontal = width > maximumWidth;
        if (vertical) width += SystemParameters.VerticalScrollBarWidth;
        if (horizontal) height += SystemParameters.HorizontalScrollBarHeight;
        return new Size(
            Math.Clamp(width, MinWidth, maximumWidth),
            Math.Clamp(height, MinHeight, maximumHeight));
    }

    private void DeckHost_SizeChanged(
        object sender,
        SizeChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdateGridSize();
    }

    internal void ToggleDesktop()
    {
        // Hide only when the deck is already the window in front. Open but
        // buried behind something, or sitting unnoticed on another monitor,
        // the summon key has to surface it: pressing it and having nothing
        // appear is what reads as broken.
        if (IsVisible && IsInFront())
        {
            HideDesktopDeck();
            return;
        }
        ShowDesktopDeck();
    }

    internal void ShowDesktopDeck()
    {
        if (_placementHistory == null)
        {
            EnablePlacementTracking(new DesktopDeckPlacementHistory());
        }
        RememberDesktopPlacement();
        RestoreDesktopPlacement();
        bool wasLoaded = IsLoaded;
        Show();
        Activate();
        if (wasLoaded) EnsureMonitoring();
    }

    private bool IsInFront()
    {
        nint handle = new System.Windows.Interop.WindowInteropHelper(this)
            .Handle;
        return handle != 0 && GetForegroundWindow() == handle;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    internal void Shutdown()
    {
        StopPlacementTracking();
        _allowClose = true;
        _monitorLifetime.Cancel();
        _profileTimer.Stop();
        _spotifyObservation?.Cancel();
        Close();
    }

    protected override void OnClosing(
        System.ComponentModel.CancelEventArgs eventArgs)
    {
        if (!_allowClose)
        {
            eventArgs.Cancel = true;
            HideDesktopDeck();
        }
        base.OnClosing(eventArgs);
    }

    private IEnumerable<VirtualDeckProfile> Profiles()
    {
        return _layout.Profiles.Count > 0
            ? _layout.Profiles
            :
            [
                new VirtualDeckProfile
                {
                    Id = "default",
                    Name = "Default",
                    Pages = _layout.Pages,
                },
            ];
    }

    private void ProfileTimer_Tick(object? sender, EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        // A tweak tool can give any window a backdrop at any time, without
        // telling the window; take it back off.
        if (IsVisible) DarkWindowChrome.NoBackdrop(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        string foreground = VirtualDeckForegroundApplication.Name();
        VirtualDeckProfile next = Profiles().FirstOrDefault(profile =>
                VirtualDeckForegroundApplication.Matches(
                    profile.Application,
                    foreground))
            ?? Profiles().FirstOrDefault(profile => profile.Id.Equals(
                _layout.DefaultProfileId,
                StringComparison.OrdinalIgnoreCase))
            ?? Profiles().First();
        if (next.Id.Equals(_profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _profile = next;
        _pageIndex = 0;
        _history.Clear();
        RebuildLayout();
    }

    private void RebuildLayout()
    {
        if (KeysGrid == null || _profile.Pages.Count == 0)
        {
            return;
        }
        _cellSize = VirtualDeckStyle.DesktopCell * _layout.KeyScale;
        _pageIndex = Math.Clamp(_pageIndex, 0, _profile.Pages.Count - 1);
        VirtualDeckPage page = _profile.Pages[_pageIndex];
        RestartSpotifyObservation();
        ProfileNameText.Text = _profile.Name;
        PageNameText.Text = page.Name;
        PageNavigationPanel.Visibility = _profile.Pages.Count > 1
            ? Visibility.Visible
            : Visibility.Collapsed;
        ShowPageDots();
        _keyViews.Clear();
        KeysGrid.Children.Clear();
        KeysGrid.ColumnDefinitions.Clear();
        KeysGrid.RowDefinitions.Clear();
        for (int index = 0; index < _layout.Columns; index++)
        {
            KeysGrid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        for (int index = 0; index < _layout.Rows; index++)
        {
            KeysGrid.RowDefinitions.Add(new RowDefinition());
        }
        List<VirtualDeckButton> visible = VisibleKeys(page).ToList();
        if (!_layout.HideEmptyKeys)
        {
            for (int row = 0; row < _layout.Rows; row++)
            {
                for (int column = 0; column < _layout.Columns; column++)
                {
                    bool occupied = visible.Any(key =>
                        column >= key.Column
                        && column < key.Column + key.ColumnSpan
                        && row >= key.Row
                        && row < key.Row + key.RowSpan);
                    if (occupied)
                    {
                        continue;
                    }
                    VirtualDeckButton emptyKey = new()
                    {
                        Id = $"empty-{column}-{row}",
                        Column = column,
                        Row = row,
                        Icon = string.Empty,
                    };
                    Button emptyView = CreateEmptyKey(emptyKey);
                    Grid.SetColumn(emptyView, column);
                    Grid.SetRow(emptyView, row);
                    KeysGrid.Children.Add(emptyView);
                }
            }
        }
        foreach (VirtualDeckButton key in visible)
        {
            Button view = CreateKey(key);
            _keyViews[key.Id] = view;
            Grid.SetColumn(view, key.Column);
            Grid.SetRow(view, key.Row);
            Grid.SetColumnSpan(view, key.ColumnSpan);
            Grid.SetRowSpan(view, key.RowSpan);
            KeysGrid.Children.Add(view);
        }
        UpdateGridSize();
    }

    private void UpdateGridSize()
    {
        if (DeckHost == null
            || KeysViewport == null
            || KeysGrid == null
            || _layout.Columns <= 0
            || _layout.Rows <= 0
            || DeckHost.ActualWidth <= 0
            || DeckHost.ActualHeight <= 32)
        {
            return;
        }
        // A grid change resets the preferred viewport once. Ordinary window
        // resizes only change the visible area, leaving key sizes intact.
        if (_sizedForGrid != (_layout.Columns, _layout.Rows) || _sizedForKeyScale != _layout.KeyScale)
        {
            ConfigureInitialSize();
        }
        double ratio = VirtualDeckStyle.GapRatio;
        double padding = VirtualDeckStyle.PanelPaddingRatio;
        double cell = VirtualDeckStyle.DesktopCell * _layout.KeyScale;
        double gap = cell * ratio;
        KeysGrid.Width = (cell + gap) * _layout.Columns;
        KeysGrid.Height = (cell + gap) * _layout.Rows;
        // Each grid cell includes half a gap around the key. The remaining
        // inset completes the same frame padding at both ends of the grid.
        KeysViewport.Padding = new Thickness(Math.Max(0, cell * padding - gap / 2));
        PanelFrame.CornerRadius = new CornerRadius(
            cell * VirtualDeckStyle.PanelCornerRatio);
        // Keys are built before the viewport has a size, so their spec-driven
        // dimensions are applied here, once the cell is known.
        _cellSize = cell;
        ApplyKeyMetrics();
    }

    private double _cellSize = VirtualDeckStyle.DesktopCell;

    /// <summary>
    /// Applies the shared fixed cell metrics to every key.
    /// </summary>
    private void ApplyKeyMetrics()
    {
        foreach (object child in KeysGrid.Children)
        {
            if (child is not Button { Tag: VirtualDeckButton key } view)
            {
                continue;
            }
            ApplyKeyMetrics(view, key);
        }
    }

    private void ApplyKeyMetrics(Button view, VirtualDeckButton key)
    {
        double gap = _cellSize * VirtualDeckStyle.GapRatio;
        view.Margin = new Thickness(gap / 2);
        // The border band is the cap; what it frames is the LCD. A knob has
        // neither: it is drawn straight on the panel.
        bool knob = key.Control == VirtualDeckButton.DialControl;
        view.BorderThickness = new Thickness(knob ? 0 : VirtualDeckStyle.LcdInset(_cellSize));
        view.Template = KeyTemplate(_cellSize, lcd: !knob);
        ApplyKeyContentMetrics(view, key);
    }

    private void BuildDisplayKey(
        Grid content,
        VirtualDeckButton key,
        VirtualDeckState? state,
        BitmapImage? art,
        string color)
    {
        VirtualDeckDisplayKey.Build(
            content,
            key,
            state,
            art,
            Brush(color),
            _cellSize,
            VirtualDeckGlyphs.For(key.Icon));
    }

    private void ApplyKeyContentMetrics(Button view, VirtualDeckButton key)
    {
        if (!key.Control.Equals(
            VirtualDeckButton.KeyControl,
            StringComparison.OrdinalIgnoreCase))
        {
            // A knob or a fader sizes its own parts; the icon and title
            // rules here would blow its number up to glyph size.
            return;
        }
        _states.TryGetValue(key.Id, out VirtualDeckState? shown);
        if (shown != null && _seekPreviews.TryGetValue(key.Id, out SeekPreview? preview)
            && shown.Title == preview.Title && shown.Subtitle == preview.Artist)
        {
            shown = shown.Copy();
            shown.Progress = preview.Position;
        }
        if (IsDisplayKey(key))
        {
            if (_scrubbing?.Id != key.Id && view.Content is Grid display
                && (display.Tag is not ValueTuple<string, double> metrics
                    || Math.Abs(metrics.Item2 - _cellSize) > .01))
            {
                display.Children.Clear();
                BuildDisplayKey(display, key, shown, StateImage(shown?.IconData), shown?.Color ?? key.Color);
            }
            return;
        }
        bool bar = shown is { Progress: >= 0 };
        double scale = Math.Min(
            1.35,
            1 + (Math.Min(key.ColumnSpan, key.RowSpan) - 1) * 0.22);
        double visualUnit = _cellSize * scale;
        bool hasTitle = VirtualDeckButtonSemantics.HasVisibleTitle(key);
        double iconBox = visualUnit * (hasTitle
            ? VirtualDeckStyle.IconWithTitleRatio
            : VirtualDeckStyle.IconRatio) * key.IconSize;
        if (view.Content is not Grid content)
        {
            return;
        }
        foreach (UIElement item in content.Children)
        {
            // A photo fills the LCD; an app icon takes the icon box, a logo
            // the smaller box a built-in mark is drawn in.
            if (item is Image image && (image.Tag as string) != "keypicture")
            {
                image.Width = image.Height = iconBox * ((image.Tag as string) == "keylogo" ? VirtualDeckStyle.LogoShare : 1);
            }
            else if (item is Image picture)
            {
                // A photo zooms about its centre; the LCD's clip crops it.
                picture.RenderTransformOrigin = new Point(.5, .5);
                picture.RenderTransform = new ScaleTransform(key.IconSize, key.IconSize);
            }
            else if (item is TextBlock text
                && (text.Tag as string) == "title")
            {
                text.FontSize = Math.Max(
                    8,
                    visualUnit * VirtualDeckStyle.TitleRatio);
                text.Margin = new Thickness(
                    _cellSize * 0.08,
                    0,
                    _cellSize * 0.08,
                    _cellSize
                        * VirtualDeckStyle.TitleBaselineRatio
                        * 0.5
                        + (bar ? _cellSize * 0.09 : 0));
            }
            else if (item is System.Windows.Shapes.Path drawing)
            {
                // An icon is a shape now, and a shape with no size stretches
                // to whatever it is given -- which is the whole key, over
                // the title. The font it replaced was set to iconBox and
                // drew about two thirds of that in ink.
                drawing.Width = iconBox * VirtualDeckGlyphs.InkRatio;
                drawing.Height = iconBox * VirtualDeckGlyphs.InkRatio;
            }
            else if (item is TextBlock glyph && (glyph.Tag as string) != "statebadge")
            {
                glyph.FontSize = iconBox;
            }
        }
    }

    private IEnumerable<VirtualDeckButton> VisibleKeys(VirtualDeckPage page)
        => VirtualDeckVisibility.Buttons(_profile, page);

    private Button CreateKey(VirtualDeckButton key)
    {
        var button = new Button { Tag = key };
        UpdateKeyView(button, key);
        button.Click += Key_Click;
        button.PreviewMouseLeftButtonDown += Key_MouseDown;
        button.PreviewMouseLeftButtonUp += Key_MouseUp;
        button.PreviewMouseMove += Key_MouseMove;
        return button;
    }

    private void UpdateKeyView(Button button, VirtualDeckButton key)
    {
        if (_scrubbing?.Id == key.Id) return;
        bool colorFocused = button.Content is Grid existingContent
            && existingContent.Children.OfType<VirtualDeckColorFace>().Any(face => face.IsKeyboardFocused);
        _states.TryGetValue(key.Id, out VirtualDeckState? state);
        if (state != null && _seekPreviews.TryGetValue(key.Id, out SeekPreview? preview)
            && state.Title == preview.Title && state.Subtitle == preview.Artist)
        {
            state = state.Copy();
            state.Progress = preview.Position;
        }
        bool toggle = VirtualDeckButtonSemantics.HasToggleState(key);
        bool lit = VirtualDeckButtonSemantics.LightsWhenActive(key);
        bool knownToggle = !_toggleStates.ContainsKey(key.Id)
            && (state is { Enabled: true, StateKnown: true, Quality: "confirmed" }
                || lit && state is { Enabled: true, Quality: "stale" });
        bool active = _toggleStates.TryGetValue(key.Id, out bool toggled)
            ? toggled
            : state?.Active ?? false;
        if (lit && !knownToggle) active = false;
        string iconName = !string.IsNullOrWhiteSpace(state?.Icon)
            ? state.Icon
            : active && !string.IsNullOrWhiteSpace(key.ActiveIcon)
                ? key.ActiveIcon
                : key.Icon;
        string color = !string.IsNullOrWhiteSpace(state?.Color)
            ? state.Color
            : active && !string.IsNullOrWhiteSpace(key.ActiveColor)
                ? key.ActiveColor
                : key.Color;
        bool colored = VirtualDeckColor.Mode(key) is "rgb" or "temperature" || key.Control == VirtualDeckButton.ColorControl;
        double level = ReferenceEquals(_dragging, key) || _pendingLevels.Contains(key.Id)
            ? _levels.GetValueOrDefault(key.Id, .5) : state?.Level is >= 0
                ? state.Level : _levels.GetValueOrDefault(key.Id, .5);
        if (!ReferenceEquals(_dragging, key) && state is { Level: < 0 }
            && NeedsSpotify(key) && SpotifyClient.ButtonOperation(key) is "volume" or "volumeup" or "volumedown")
            level = -1;
        if (VirtualDeckColor.Mode(key) == "temperature")
        {
            var (minimum, maximum) = VirtualDeckColor.TemperatureRange(key);
            color = VirtualDeckColor.Hex(VirtualDeckColor.Temperature(minimum + level * (maximum - minimum)));
        }
        var content = new Grid();
        string? assetId = VirtualDeckAsset.ReferencedId(iconName);
        VirtualDeckAsset? asset = assetId == null
            ? null
            : _layout.Assets.FirstOrDefault(candidate => candidate.Id.Equals(
                assetId,
                StringComparison.OrdinalIgnoreCase));
        BitmapImage? stateImage = StateImage(state?.IconData);
        if (state?.Monitor != null)
        {
            content.Children.Add(new VirtualDeckMonitorView(state.Monitor, color, key.ShowTitle));
        }
        else if (key.Control == VirtualDeckButton.TrackListControl)
        {
            VirtualDeckTrackListFace? list = button.Content is Grid previous
                ? previous.Children.OfType<VirtualDeckTrackListFace>().FirstOrDefault() : null;
            if (list != null && button.Content is Grid previousContent) previousContent.Children.Remove(list);
            list ??= new VirtualDeckTrackListFace();
            list.Update(key, state?.TrackList, _cellSize, rowId => SelectTrackAsync(key, rowId));
            content.Children.Add(list);
        }
        else if (key.Control == VirtualDeckButton.ColorControl)
        {
            int rgb = VirtualDeckColor.TryParse(color, out int selected) ? selected : VirtualDeckColor.Initial(key);
            VirtualDeckColorFace? picker = button.Content is Grid previous
                ? previous.Children.OfType<VirtualDeckColorFace>().FirstOrDefault() : null;
            if (picker != null && button.Content is Grid previousContent)
            {
                previousContent.Children.Remove(picker);
                picker.UpdateColor(rgb);
            }
            else
            {
                picker = new VirtualDeckColorFace(rgb) { Title = key.Title, ShowTitle = key.ShowTitle };
                picker.ColorChanged += selectedColor =>
                {
                    key.Color = selectedColor;
                    VirtualDeckStyle.ShowLed(button, true, LedColor(selectedColor));
                    _ = SendColorAsync(key, selectedColor);
                };
                picker.ColorCommitted += selectedColor => _ = SendColorAsync(key, selectedColor);
            }
            content.Children.Add(picker);
        }
        else if (!key.Control.Equals(
            VirtualDeckButton.KeyControl,
            StringComparison.OrdinalIgnoreCase))
        {
            VirtualDeckDialFace.Build(
                content,
                key,
                level,
                Brush(color),
                _cellSize);
        }
        else if (IsDisplayKey(key))
        {
            BuildDisplayKey(content, key, state, stateImage, color);
        }
        else if (stateImage != null)
        {
            content.Children.Add(new Image
            {
                Source = stateImage,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = "keyimage",
            });
        }
        else if (asset != null
            && !asset.Mime.Equals(
                "image/svg+xml",
                StringComparison.OrdinalIgnoreCase)
            && File.Exists(asset.Path))
        {
            // A photo is the key's face, edge to edge; an app icon or a logo
            // stands on the LCD (see VirtualDeckAsset.Art).
            content.Children.Add(asset.Art == "photo"
                ? new Image
                {
                    Source = new BitmapImage(new Uri(asset.Path)),
                    Stretch = Stretch.UniformToFill,
                    Tag = "keypicture",
                }
                : new Image
                {
                    Source = new BitmapImage(new Uri(asset.Path)),
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Tag = asset.Art == "logo" ? "keylogo" : "keyimage",
                });
        }
        else
        {
            // A switch that is off greys its mark; it does not go red.
            bool switchedOff = toggle && knownToggle && !active && !lit;
            content.Children.Add(new System.Windows.Shapes.Path
            {
                Data = GlyphGeometryConverter.For(VirtualDeckGlyphs.For(iconName)),
                Fill = switchedOff ? VirtualDeckStyle.GlyphOffBrush : Brush(color),
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }
        if (state?.Monitor == null
            && !IsDisplayKey(key)
            && key.Control.Equals(
                VirtualDeckButton.KeyControl,
                StringComparison.OrdinalIgnoreCase)
            && VirtualDeckButtonSemantics.HasVisibleTitle(key))
        {
            content.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(state?.Title)
                    ? key.Title
                    : state.Title,
                Margin = new Thickness(
                    4,
                    0,
                    4,
                    state is { Progress: >= 0 } ? 9 : 5),
                Foreground = System.Windows.Media.Brushes.White,
                FontWeight = FontWeights.SemiBold,
                Effect = VirtualDeckStyle.TitleShadow(),
                Tag = "title",
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
            });
        }
        button.Tag = key;
        System.Windows.Automation.AutomationProperties.SetName(button, key.Title);
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, toggle && knownToggle && !lit
            ? active ? LocalizationManager.Text("開啟", "On") : LocalizationManager.Text("關閉", "Off") : "");
        // A key that only reports "this is the one playing" lights when it is
        // and is an ordinary key when it is not: no red face for a playlist
        // that simply is not the one running.
        toggle = toggle && knownToggle && (active || !lit);
        // The glass over the art; a knob, drawn on the panel, has none.
        if (key.Control != VirtualDeckButton.DialControl)
            content.Children.Add(VirtualDeckStyle.Glass(_layout.LcdStyle, _cellSize));
        button.Content = content;
        if (colorFocused) _ = content.Children.OfType<VirtualDeckColorFace>().FirstOrDefault()?.Focus();
        button.IsEnabled = state?.Enabled ?? true;
        button.Opacity = button.IsEnabled ? 1 : .38;
        // The LCD: lit in the key's colour while it is switched on, dark
        // glass otherwise. A colour key's art is its colour already.
        button.Background = !button.IsEnabled
            ? VirtualDeckStyle.LcdBrush(VirtualDeckStyle.LcdDisabled, VirtualDeckStyle.LcdDisabled)
            : toggle && active && !colored
                ? VirtualDeckStyle.LitLcd(((SolidColorBrush)Brush(color)).Color)
                : VirtualDeckStyle.LcdBrush();
        button.BorderBrush = VirtualDeckStyle.CapBrush;
        VirtualDeckStyle.ShowLed(button, colored || toggle, colored
            ? button.IsEnabled ? LedColor(color) : null
            : active ? VirtualDeckStyle.FromSpec(VirtualDeckStyle.SwitchOn) : null);
        button.Effect = VirtualDeckStyle.CapShadow();
        if (key.Control == VirtualDeckButton.DialControl)
        {
            // The knob is drawn straight on the panel: no LCD, no cap.
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            button.Effect = null;
        }
        ApplyKeyContentMetrics(button, key);
    }

    private static Color? LedColor(string color) =>
        VirtualDeckColor.TryParse(color, out int rgb) ? VirtualDeckColorFace.ColorFromRgb(rgb) : null;

    private async Task SendColorAsync(VirtualDeckButton key, string color)
    {
        _queuedColors[key.Id] = color;
        if (!_pendingColors.Add(key.Id)) return;
        try
        {
            while (_queuedColors.ContainsKey(key.Id))
            {
                if (_colorSentAt.TryGetValue(key.Id, out long sentAt))
                {
                    double remaining = 80 - Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                    if (remaining > 0) await Task.Delay(TimeSpan.FromMilliseconds(remaining), _monitorLifetime.Token);
                }
                if (!_queuedColors.Remove(key.Id, out string? selected)) break;
                _colorSentAt[key.Id] = Stopwatch.GetTimestamp();
                using var command = _stateFlow.BeginCommand(key.Id);
                VirtualDeckState? state = await VirtualDeckActionExecutor.ExecuteColorAsync(key, selected, _monitorLifetime.Token);
                command.Dispose();
                if (state != null)
                {
                    state.ButtonId = key.Id;
                    ApplyState(state);
                }
            }
        }
        catch (OperationCanceledException) when (_monitorLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _ = MessageBox.Show(this, error.Message, key.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _ = _pendingColors.Remove(key.Id);
            RefreshKey(key.Id);
        }
    }

    private Button CreateEmptyKey(VirtualDeckButton key)
    {
        return new Button
        {
            Tag = key,
            Content = new Grid { Children = { VirtualDeckStyle.Glass(_layout.LcdStyle, _cellSize) } },
            IsHitTestVisible = false,
            // An empty slot is still a key: a cap around an LCD with
            // nothing on it.
            Background = VirtualDeckStyle.LcdBrush(VirtualDeckStyle.LcdEmpty, VirtualDeckStyle.LcdEmpty),
            BorderBrush = VirtualDeckStyle.CapBrush,
            Effect = VirtualDeckStyle.CapShadow(),
        };
    }

    private void RefreshKey(string buttonId)
    {
        if (_keyViews.TryGetValue(buttonId, out Button? view)
            && view.Tag is VirtualDeckButton key)
        {
            if (_pendingColors.Contains(buttonId)
                || view.Content is Grid content && content.Children.OfType<VirtualDeckColorFace>().Any(face => face.IsManipulating))
                return;
            UpdateKeyView(view, key);
        }
    }

    private void ApplyState(VirtualDeckState state) => ApplyObservedState(state, null);

    private void ApplyObservedState(VirtualDeckState state, VirtualDeckStateFlow.Read? read)
    {
        if (!_stateFlow.Stamp(state, read ?? _stateFlow.BeginRead(state.ButtonId), "desktop")
            || !_stateOrder.Accept(state)) return;
        // Canonical readings remain untouched by a drag preview. Drawing code
        // uses a copy; an unconfirmed observation cannot manufacture ON/OFF.
        if (state.Quality != "confirmed") state.StateKnown = false;
        VirtualDeckState canonical = JsonSerializer.Deserialize<VirtualDeckState>(JsonSerializer.Serialize(state))!;
        state = canonical.Copy();
        if (_seekPreviews.TryGetValue(state.ButtonId, out SeekPreview? seek))
        {
            bool dragging = _scrubbing?.Id == state.ButtonId;
            bool pending = _pendingLevels.Contains(state.ButtonId);
            bool sameTrack = state.Title == seek.Title && state.Subtitle == seek.Artist;
            bool confirmed = !dragging && !pending && Math.Abs(state.Progress - seek.Position) < .05;
            if (!sameTrack || state.Progress < 0 || confirmed
                || !dragging && !pending && Stopwatch.GetTimestamp() >= seek.Expires)
                _seekPreviews.Remove(state.ButtonId);
            else state.Progress = seek.Position;
        }
        if (_pendingColors.Contains(state.ButtonId))
        {
            _states[state.ButtonId] = canonical;
            return;
        }
        bool pendingChanged = false;
        if (_toggleStates.TryGetValue(state.ButtonId, out bool expected)
            && state.StateKnown && expected == state.Active)
        {
            pendingChanged = _toggleStates.Remove(state.ButtonId);
        }
        bool changed = !_states.TryGetValue(
                state.ButtonId,
                out VirtualDeckState? previous)
            || !SameVisualState(previous, state);
        _states[state.ButtonId] = canonical;
        // Artwork or metadata may arrive during a drag. Keep the captured
        // visual tree alive until release; otherwise its coordinate space
        // disappears even if progress itself was updated in place.
        if (_scrubbing?.Id == state.ButtonId)
        {
            if (_scrubTrack is Grid heldTrack && state.Progress >= 0)
                VirtualDeckDisplayKey.UpdateProgress(heldTrack, state.Progress);
            return;
        }
        if (changed && previous != null && previous.Title == state.Title && previous.Subtitle == state.Subtitle
            && previous.IconData == state.IconData && previous.Active == state.Active && previous.Enabled == state.Enabled
            && previous.Icon == state.Icon
            && previous.StateKnown == state.StateKnown && previous.Quality == state.Quality
            && previous.Color == state.Color && state.Progress >= 0
            && _keyViews.TryGetValue(state.ButtonId, out Button? display)
            && Tagged(display, "progress") is Grid track)
        {
            VirtualDeckDisplayKey.UpdateProgress(track, state.Progress);
            return;
        }
        if (changed || pendingChanged)
        {
            RefreshKey(state.ButtonId);
        }
        // The backend log already says which context Tracks is following.
        // This says whether that ever reached the screen, so "the list is
        // stale" stops being a comparison between a log and a memory.
        if (state.TrackList != null)
        {
            DiagnosticLog.Debug("VirtualDeckTrackListPainted",
                $"{state.ButtonId}: context {state.TrackList.ContextId}, "
                + $"{state.TrackList.Rows.Count} rows, "
                + $"message '{state.TrackList.Message}', "
                + (changed || pendingChanged ? "repainted" : "skipped as unchanged"));
        }
    }

    private static bool SameVisualState(
        VirtualDeckState left,
        VirtualDeckState right)
    {
        return left.Monitor == null
            && right.Monitor == null
            && left.Active == right.Active
            && left.Enabled == right.Enabled
            && left.StateKnown == right.StateKnown
            && left.Quality == right.Quality
            && left.Title == right.Title
            && left.Subtitle == right.Subtitle
            && left.Icon == right.Icon
            && left.IconData == right.IconData
            && JsonSerializer.Serialize(left.TrackList) == JsonSerializer.Serialize(right.TrackList)
            && Math.Abs(left.Progress - right.Progress) < 0.01
            && Math.Abs(left.Level - right.Level) < 0.005
            && left.Color == right.Color;
    }

    /// <summary>
    /// A button template whose chrome is a single rounded, filled border, so
    /// the key face matches the receiver and the editor exactly.
    /// </summary>
    private static ControlTemplate KeyTemplate(double cell, bool lcd = true)
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        root.Name = "Key";
        root.SetValue(
            UIElement.RenderTransformOriginProperty,
            new Point(0.5, 0.5));
        root.SetValue(
            UIElement.RenderTransformProperty,
            new ScaleTransform(1, 1));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Face";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(cell * VirtualDeckStyle.CornerRatio));
        border.SetValue(UIElement.ClipToBoundsProperty, true);
        border.SetBinding(
            Border.BackgroundProperty,
            new System.Windows.Data.Binding(nameof(Control.Background))
            {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
            });
        border.SetBinding(
            Border.BorderBrushProperty,
            new System.Windows.Data.Binding(nameof(Control.BorderBrush))
            {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
            });
        border.SetBinding(
            Border.BorderThicknessProperty,
            new System.Windows.Data.Binding(nameof(Control.BorderThickness))
            {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
            });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(
            FrameworkElement.HorizontalAlignmentProperty,
            HorizontalAlignment.Stretch);
        presenter.SetValue(
            FrameworkElement.VerticalAlignmentProperty,
            VerticalAlignment.Stretch);
        // Art that runs to the LCD's edge -- a fill, a photo, a history --
        // keeps the LCD's rounded corners rather than squaring them off.
        presenter.SetValue(FrameworkElement.TagProperty, VirtualDeckStyle.LcdCorner(cell));
        presenter.AddHandler(FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, e) =>
        {
            if (sender is FrameworkElement lcd && lcd.Tag is double radius)
                lcd.Clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
        }));
        border.AppendChild(presenter);
        root.AppendChild(border);
        // The status LED, set into the cap's lower band below the glass. Its
        // glow is a blurred copy of it, drawn outside the cap's clip so the
        // light spills onto the cap and the panel the way a lit LED's does.
        double ledWidth = cell * VirtualDeckStyle.LedWidthRatio;
        double ledHeight = Math.Max(2, cell * VirtualDeckStyle.LedHeightRatio);
        double ledBottom = (VirtualDeckStyle.LcdInset(cell) - ledHeight) / 2;
        FrameworkElementFactory Led(DependencyProperty fill, double grow, double blur)
        {
            var led = new FrameworkElementFactory(typeof(System.Windows.Shapes.Rectangle));
            led.SetValue(FrameworkElement.WidthProperty, ledWidth + grow * 2);
            led.SetValue(FrameworkElement.HeightProperty, ledHeight + grow);
            led.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
            led.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            led.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, ledBottom - grow / 2));
            led.SetValue(System.Windows.Shapes.Rectangle.RadiusXProperty, (ledHeight + grow) / 2);
            led.SetValue(System.Windows.Shapes.Rectangle.RadiusYProperty, (ledHeight + grow) / 2);
            led.SetValue(UIElement.IsHitTestVisibleProperty, false);
            if (blur > 0) led.SetValue(UIElement.EffectProperty, new System.Windows.Media.Effects.BlurEffect { Radius = blur });
            led.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding
            {
                Path = new PropertyPath(fill),
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent,
            });
            return led;
        }
        if (lcd)
        {
            root.AppendChild(Led(VirtualDeckStyle.LedGlowProperty, ledHeight * 2, cell * .12));
            root.AppendChild(Led(VirtualDeckStyle.LedGlowProperty, ledHeight * .6, cell * .04));
            root.AppendChild(Led(VirtualDeckStyle.LedProperty, 0, 0));
        }
        var template = new ControlTemplate(typeof(Button))
        {
            VisualTree = root,
        };
        var hover = new Trigger
        {
            Property = UIElement.IsMouseOverProperty,
            Value = true,
        };
        hover.Setters.Add(new Setter(
            Border.BackgroundProperty,
            VirtualDeckStyle.LcdBrush(VirtualDeckStyle.LcdHover),
            "Face"));
        // A knob has no LCD to light up under the pointer.
        if (lcd) template.Triggers.Add(hover);

        var pressed = new Trigger
        {
            Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty,
            Value = true,
        };
        pressed.Setters.Add(new Setter(
            UIElement.RenderTransformProperty,
            new ScaleTransform(
                VirtualDeckStyle.PressedScale,
                VirtualDeckStyle.PressedScale),
            "Key"));
        if (lcd)
        {
            pressed.Setters.Add(new Setter(
                Border.BackgroundProperty,
                VirtualDeckStyle.LcdBrush(VirtualDeckStyle.LcdPressed, VirtualDeckStyle.LcdPressedEdge),
                "Face"));
        }
        template.Triggers.Add(pressed);
        return template;
    }

    internal static BitmapImage? StateImage(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded)
            || encoded.Length > 2 * 1024 * 1024)
        {
            return null;
        }
        int comma = encoded.StartsWith("data:", StringComparison.Ordinal)
            ? encoded.IndexOf(',')
            : -1;
        if (comma >= 0)
        {
            encoded = encoded[(comma + 1)..];
        }
        try
        {
            byte[] bytes = Convert.FromBase64String(encoded);
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (
            error is FormatException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Holding a key runs its long press. The timer is only armed for keys
    /// that have one, so an ordinary key still fires the moment it is let go.
    /// </summary>
    /// <summary>
    /// A knob or a fader is dragged, not pressed. The whole key is the
    /// control, so there is nothing small to aim at.
    /// </summary>
    /// <summary>
    /// The progress bar of a now-playing key, if the pointer is on it.
    /// </summary>
    /// <remarks>
    /// Found by looking for the element the display key tagged, so the place
    /// that scrubs is the place that was drawn and the two cannot drift apart.
    /// Only the bar scrubs: the rest of the key is the play/pause.
    /// </remarks>
    private static FrameworkElement? ProgressTrack(Button button, Point at)
    {
        // The track is nested: the key holds a grid, the grid a column of
        // text, and the bar sits under that. Looking only at the key's own
        // children found nothing, so the whole subtree is searched.
        if (Tagged(button, "progress") is not FrameworkElement element)
        {
            return null;
        }
        Point local = button.TranslatePoint(at, element);

        // The band reaches well past the line, which is a few pixels tall.
        return local.X >= -6
            && local.X <= element.ActualWidth + 6
            && local.Y >= -12
            && local.Y <= element.ActualHeight + 12
                ? element
                : null;
    }

    private static FrameworkElement? Tagged(DependencyObject root, string tag)
    {
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < children; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element
                && (element.Tag as string) == tag)
            {
                return element;
            }
            if (Tagged(child, tag) is FrameworkElement found)
            {
                return found;
            }
        }
        return null;
    }

    private bool BeginScrub(Button button, VirtualDeckButton key, Point at)
    {
        if (ProgressTrack(button, at) is not FrameworkElement track)
        {
            return false;
        }
        _scrubbing = key;
        _scrubTrack = track;
        _dragButton = button;
        _ = button.CaptureMouse();
        Scrub(button, at);
        return true;
    }

    private void Scrub(Button button, Point at)
    {
        if (_scrubbing == null || _scrubTrack == null || _scrubTrack.ActualWidth <= 0)
        {
            return;
        }
        Point local = button.TranslatePoint(at, _scrubTrack);
        double position = Math.Clamp(local.X / _scrubTrack.ActualWidth, 0, 1);
        _levels[_scrubbing.Id] = position;
        if (_states.TryGetValue(_scrubbing.Id, out VirtualDeckState? shown))
        {
            // Move the bar under the pointer straight away; the reading it
            // came from is about to be a second out of date anyway.
            _seekPreviews[_scrubbing.Id] = new(position, shown.Title, shown.Subtitle,
                Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency);
            if (_scrubTrack is Grid track) VirtualDeckDisplayKey.UpdateProgress(track, position);
        }
    }

    private bool BeginDrag(Button button, VirtualDeckButton key, Point at)
    {
        if (BeginScrub(button, key, at))
        {
            return true;
        }
        if (key.Control is VirtualDeckButton.ColorControl or VirtualDeckButton.TrackListControl || key.Control.Equals(
            VirtualDeckButton.KeyControl,
            StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        _dragging = key;
        _dragButton = button;
        _dragFrom = at;
        _dragStart = _states.TryGetValue(key.Id, out VirtualDeckState? state) && state.Level >= 0
            ? state.Level : _levels.GetValueOrDefault(key.Id, 0.5);
        _turnedFrom = VirtualDeckDialFace.KnobAngle(button, at);
        _ = button.CaptureMouse();
        return true;
    }

    private void Key_MouseMove(object sender, MouseEventArgs eventArgs)
    {
        if (_scrubbing != null
            && sender is Button scrubbed
            && ReferenceEquals(scrubbed, _dragButton))
        {
            Scrub(scrubbed, eventArgs.GetPosition(scrubbed));
            return;
        }
        if (_dragging == null
            || sender is not Button button
            || !ReferenceEquals(button, _dragButton))
        {
            return;
        }
        Point at = eventArgs.GetPosition(button);
        double level;
        if (_dragging.Control == VirtualDeckButton.DialControl)
        {
            // A knob turns: the angle swept round its centre moves it, the
            // drawn 270 degrees being the whole range, clockwise up.
            double? previous = _turnedFrom;
            _turnedFrom = VirtualDeckDialFace.KnobAngle(button, at);
            if (_turnedFrom is not double now || previous is not double from)
            {
                return;
            }
            double swept = now - from;
            if (swept > Math.PI) swept -= 2 * Math.PI;
            if (swept < -Math.PI) swept += 2 * Math.PI;
            level = Math.Clamp(_dragStart + swept / (1.5 * Math.PI), 0, 1);
            _dragStart = level;
        }
        else
        {
            bool upright = _dragging.RowSpan >= _dragging.ColumnSpan;
            // A drag across the whole key is the whole range, so a small key is
            // still usable and a large one is finer.
            double span = Math.Max(
                24,
                upright ? button.ActualHeight : button.ActualWidth);
            double moved = upright
                ? (_dragFrom.Y - at.Y) / span
                : (at.X - _dragFrom.X) / span;
            level = Math.Clamp(_dragStart + moved, 0, 1);
        }
        if (Math.Abs(level - _levels.GetValueOrDefault(_dragging.Id, -1))
            < 0.005)
        {
            return;
        }
        _levels[_dragging.Id] = level;
        UpdateKeyView(button, _dragging);

        // Follow the drag. The light should move under the finger, the way the
        // colour picker does, rather than jumping once the key is let go.
        _ = SendLevelAsync(_dragging);
    }

    private async void Key_MouseUp(object sender, MouseButtonEventArgs eventArgs)
    {
        if (_scrubbing is VirtualDeckButton scrubbed
            && sender is Button scrubButton
            && ReferenceEquals(scrubButton, _dragButton))
        {
            eventArgs.Handled = true;
            await FinishScrubAsync(scrubButton, scrubbed, eventArgs.GetPosition(scrubButton));
            return;
        }
        _ = eventArgs;
        if (_dragging is VirtualDeckButton dragged
            && sender is Button button
            && ReferenceEquals(button, _dragButton))
        {
            button.ReleaseMouseCapture();
            VirtualDeckButton key = dragged;
            _dragging = null;
            _dragButton = null;
            await SendLevelAsync(key);
            return;
        }
        Key_MouseUpCore(sender, eventArgs);
    }

    private async Task FinishScrubAsync(Button button, VirtualDeckButton key, Point at)
    {
        Scrub(button, at);
        _scrubbing = null;
        _scrubTrack = null;
        _dragButton = null;
        button.ReleaseMouseCapture();
        RefreshKey(key.Id);
        await SendLevelAsync(key);
    }

    /// <summary>
    /// Send where the fader is now, and keep sending while it moves.
    /// </summary>
    /// <remarks>
    /// Written the way <see cref="SendColorAsync"/> is, because it is the same
    /// problem: a drag produces far more positions than a bulb can be told
    /// about. One request per key is in flight at a time, the queue holds only
    /// the latest position, and they are spaced out, so the light follows the
    /// finger without a queue of stale values building up behind it.
    ///
    /// Before this the level was sent once, from the mouse-up, so a brightness
    /// or a colour temperature only moved after the drag had finished.
    /// </remarks>
    private async Task SendLevelAsync(VirtualDeckButton key)
    {
        _queuedLevels[key.Id] = (int)Math.Round(
            _levels.GetValueOrDefault(key.Id, 0.5) * 100);
        if (!_pendingLevels.Add(key.Id))
        {
            return;
        }
        try
        {
            while (_queuedLevels.ContainsKey(key.Id))
            {
                if (_levelSentAt.TryGetValue(key.Id, out long sentAt))
                {
                    double interval = NeedsSpotify(key)
                        ? (await SpotifyWorkAsync(() => SpotifyClient.ContinuousControlIntervalAsync(key, _monitorLifetime.Token))).TotalMilliseconds : 80;
                    double remaining = interval
                        - Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                    if (remaining > 0)
                    {
                        await Task.Delay(
                            TimeSpan.FromMilliseconds(remaining),
                            _monitorLifetime.Token);
                    }
                }
                if (!_queuedLevels.Remove(key.Id, out int level))
                {
                    break;
                }
                _levelSentAt[key.Id] = Stopwatch.GetTimestamp();
                using var command = _stateFlow.BeginCommand(key.Id);
                Task<VirtualDeckState?> Execute() => VirtualDeckActionExecutor.ExecuteLevelAsync(
                        key,
                        level,
                        null,
                        _monitorLifetime.Token);
                VirtualDeckState? state = await (NeedsSpotify(key) ? SpotifyWorkAsync(Execute) : Execute());
                command.Dispose();
                if (state != null)
                {
                    state.ButtonId = key.Id;
                    if (_seekPreviews.TryGetValue(key.Id, out SeekPreview? seek))
                        _seekPreviews[key.Id] = seek with { Expires = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency };
                    ApplyState(state);
                }
            }
        }
        catch (OperationCanceledException)
            when (_monitorLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _seekPreviews.Remove(key.Id);
            // A drag makes many of these a second. A dialog box for each
            // would bury the deck, so a failed step is recorded and the
            // next position is tried.
            DiagnosticLog.Warning("VirtualDeckLevelFailed", error.Message);
        }
        finally
        {
            _ = _pendingLevels.Remove(key.Id);
            if (IsDisplayKey(key))
            {
                RequestSpotifyRefresh();
            }
        }
    }

    private void Key_MouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button button
            || button.Tag is not VirtualDeckButton key)
        {
            return;
        }
        _holdConsumed = false;
        _holdTimer?.Stop();
        _heldKey = null;
        if (key.Control is VirtualDeckButton.ColorControl or VirtualDeckButton.TrackListControl) return;
        if (BeginDrag(button, key, eventArgs.GetPosition(button)))
        {
            eventArgs.Handled = true;
            return;
        }
        if (!HasPress(key, VirtualDeckAction.LongPress))
        {
            return;
        }
        _heldKey = key;
        _holdConsumed = false;
        _holdTimer?.Stop();
        _holdTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(600),
        };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer?.Stop();
            if (!ReferenceEquals(_heldKey, key))
            {
                return;
            }
            _holdConsumed = true;
            _ = RunKeyAsync(key, VirtualDeckAction.LongPress);
        };
        _holdTimer.Start();
    }

    private void Key_MouseUpCore(
        object sender,
        MouseButtonEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _holdTimer?.Stop();
        _heldKey = null;
    }

    private CancellationTokenSource? _spotifyObservation;
    private long _spotifyObservationGeneration;
    private string _spotifyObservedPage = "";

    private void RestartSpotifyObservation()
    {
        if (!IsLoaded || _monitorLifetime.IsCancellationRequested || _profile.Pages.Count == 0) return;
        VirtualDeckPage page = _profile.Pages[Math.Clamp(_pageIndex, 0, _profile.Pages.Count - 1)];
        string view = _profile.Id + "\n" + page.Id;
        if (_spotifyObservedPage == view) return;
        _spotifyObservedPage = view;
        _spotifyObservation?.Cancel();
        _spotifyObservation?.Dispose();
        _spotifyObservation = CancellationTokenSource.CreateLinkedTokenSource(_monitorLifetime.Token);
        long generation = ++_spotifyObservationGeneration;
        var keys = VisibleKeys(page).Where(NeedsSpotify).ToArray();
        _ = ObserveSpotifyAsync(keys, generation, _spotifyObservation.Token);
    }

    private async Task ObserveSpotifyAsync(VirtualDeckButton[] keys, long generation, CancellationToken ct)
    {
        try
        {
            await SpotifyWorkAsync(() => SpotifyClient.ObserveDeckAsync(keys, state => Dispatcher.InvokeAsync(() =>
            {
                if (!ct.IsCancellationRequested && generation == _spotifyObservationGeneration)
                    ApplyState(state);
            }, DispatcherPriority.Background, ct).Task, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            DiagnosticLog.Warning("VirtualDeckSpotifyRefreshFailed", error.Message);
        }
    }

    private static void RequestSpotifyRefresh() => SpotifyClient.RequestObserverRefresh();

    // async methods can do synchronous credential/cache/native work before
    // their first incomplete await. None of that belongs on the dispatcher.
    private Task SpotifyWorkAsync(Func<Task> work) => Task.Run(work, _monitorLifetime.Token);
    private Task<T> SpotifyWorkAsync<T>(Func<Task<T>> work) => Task.Run(work, _monitorLifetime.Token);

    private async Task SelectTrackAsync(VirtualDeckButton key, string rowId)
    {
        using var command = _stateFlow.BeginCommand(key.Id);
        try
        {
            VirtualDeckState state = await SpotifyWorkAsync(() => SpotifyClient.SelectTrackAsync(key, rowId, _monitorLifetime.Token));
            command.Dispose();
            ApplyState(state);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            command.Dispose();
            VirtualDeckState state;
            try { state = await SpotifyWorkAsync(() => SpotifyClient.ReadTrackListAsync(key, _monitorLifetime.Token)); }
            catch (OperationCanceledException) { return; }
            if (state.TrackList!.Rows.Count == 0) state.TrackList.Message = "unavailable";
            state.TrackList.Error = error.Message;
            ApplyState(state);
            DiagnosticLog.Warning("VirtualDeckTrackSelectionFailed", error.Message);
        }
    }

    /// <summary>
    /// Keys that show something rather than just doing something: what is
    /// playing, and the playlist a key starts, which wears its own cover.
    /// </summary>
    private static bool IsDisplayKey(VirtualDeckButton key)
    {
        return key.EffectiveActions().Any(action =>
            action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase)
            && (action.Value.Equals(
                    "nowPlaying",
                    StringComparison.OrdinalIgnoreCase)
                || action.Value.Equals(
                    "play",
                    StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A playlist key with nothing chosen yet. Telling someone to paste a
    /// link is not an answer when the account already knows its playlists.
    /// </summary>
    private static bool NeedsPlaylist(VirtualDeckButton key)
    {
        VirtualDeckAction? action = key.EffectiveActions().FirstOrDefault(
            candidate => candidate.Type.Equals(
                    "spotify",
                    StringComparison.OrdinalIgnoreCase)
                && candidate.Value.Equals(
                    "play",
                    StringComparison.OrdinalIgnoreCase));
        return action != null
            && (!action.Settings.TryGetValue("uri", out string? uri)
                || string.IsNullOrWhiteSpace(uri));
    }

    private async Task ChoosePlaylistAsync(
        VirtualDeckButton key,
        string press)
    {
        IReadOnlyList<SpotifyClient.SpotifyPlaylist> library;
        try
        {
            library = await SpotifyWorkAsync(() => SpotifyClient.LibraryAsync(_monitorLifetime.Token));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _ = MessageBox.Show(
                this,
                error.Message,
                key.Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        if (library.Count == 0)
        {
            _ = MessageBox.Show(
                this,
                LocalizationManager.Text(
                    "\u4f60\u7684 Spotify \u5e33\u865f\u88e1\u6c92\u6709\u64ad\u653e\u6e05\u55ae\u3002",
                    "This Spotify account has no playlists yet."),
                key.Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        var chooser = new VirtualDeckPlaylistWindow(library, key.EffectiveActions()
            .FirstOrDefault(action => action.Type.Equals("spotify", StringComparison.OrdinalIgnoreCase))
            ?.GetSetting("uri")) { Owner = this };
        if (chooser.ShowDialog() != true || chooser.Chosen == null)
        {
            return;
        }
        foreach (VirtualDeckAction action in key.EffectiveActions())
        {
            if (action.Type.Equals(
                    "spotify",
                    StringComparison.OrdinalIgnoreCase)
                && action.Value.Equals(
                    "play",
                    StringComparison.OrdinalIgnoreCase))
            {
                action.Settings["uri"] = chooser.Chosen.Uri;
            }
        }
        RememberPlaylist(key.Id, chooser.Chosen.Uri);
        await RunKeyAsync(key, press);
    }

    /// <summary>Keep the choice, so the key only has to be set up once.</summary>
    private static void RememberPlaylist(string buttonId, string uri)
    {
        try
        {
            var store = new VirtualDeckSettingsStore();
            VirtualDeckPreference preference = store.Load();
            bool changed = false;
            foreach (VirtualDeckButton key in preference.Layout.Profiles
                .SelectMany(profile => profile.Pages)
                .Concat(preference.Layout.Pages)
                .SelectMany(page => page.Buttons)
                .Where(candidate => candidate.Id.Equals(
                    buttonId,
                    StringComparison.OrdinalIgnoreCase)))
            {
                foreach (VirtualDeckAction action in key.Actions)
                {
                    if (action.Type.Equals(
                            "spotify",
                            StringComparison.OrdinalIgnoreCase)
                        && action.Value.Equals(
                            "play",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        action.Settings["uri"] = uri;
                        changed = true;
                    }
                }
            }
            if (changed)
            {
                store.Save(preference);
            }
        }
        catch (Exception error) when (
            error is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(error);
        }
    }

    private static bool NeedsSpotify(VirtualDeckButton key)
    {
        return key.Action.Equals("spotify", StringComparison.OrdinalIgnoreCase)
            || key.Actions.Any(action => action.Type.Equals(
                "spotify",
                StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasPress(VirtualDeckButton key, string press)
    {
        return key.Actions.Any(action => string.Equals(
            action.Press,
            press,
            StringComparison.OrdinalIgnoreCase));
    }

    private void Key_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button { Tag: VirtualDeckButton key })
        {
            return;
        }
        if (!key.Control.Equals(
            VirtualDeckButton.KeyControl,
            StringComparison.OrdinalIgnoreCase))
        {
            // Dragging a knob is the whole interaction; the click that ends
            // the drag would otherwise send the value a second time.
            return;
        }
        if (_holdConsumed)
        {
            _holdConsumed = false;
            return;
        }
        if (!HasPress(key, VirtualDeckAction.DoublePress))
        {
            _ = RunKeyAsync(key, VirtualDeckAction.SinglePress);
            return;
        }
        // Only a key with a double press waits to see whether a second click
        // is coming; everything else keeps its immediate response.
        if (_tapTimer != null)
        {
            _tapTimer.Stop();
            _tapTimer = null;
            _ = RunKeyAsync(key, VirtualDeckAction.DoublePress);
            return;
        }
        _tapTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(280),
        };
        _tapTimer.Tick += (_, _) =>
        {
            _tapTimer?.Stop();
            _tapTimer = null;
            _ = RunKeyAsync(key, VirtualDeckAction.SinglePress);
        };
        _tapTimer.Start();
    }

    private async Task RunKeyAsync(VirtualDeckButton key, string press)
    {
        if (key.Action.Equals("page", StringComparison.OrdinalIgnoreCase))
        {
            int target = _profile.Pages.FindIndex(page =>
                page.Id.Equals(key.Value, StringComparison.OrdinalIgnoreCase)
                || page.Name.Equals(key.Value, StringComparison.OrdinalIgnoreCase));
            if (target >= 0)
            {
                _history.Push(_pageIndex);
                _pageIndex = target;
                RebuildLayout();
            }
            return;
        }
        if (key.Action.Equals("back", StringComparison.OrdinalIgnoreCase))
        {
            if (_history.TryPop(out int previous))
            {
                _pageIndex = previous;
                RebuildLayout();
            }
            return;
        }
        if (key.Action.Equals("home", StringComparison.OrdinalIgnoreCase))
        {
            // The history is cleared as well as the page reset: after Home a
            // stray Back should not walk back down into pages already left.
            _history.Clear();
            _pageIndex = 0;
            RebuildLayout();
            return;
        }
        if (!_actionGates.TryGetValue(key.Id, out SemaphoreSlim? gate))
        {
            gate = new SemaphoreSlim(1, 1);
            _actionGates[key.Id] = gate;
        }
        bool acquired = false;
        long actionStarted = Stopwatch.GetTimestamp();
        try
        {
            await gate.WaitAsync(_monitorLifetime.Token);
            acquired = true;
            using var command = _stateFlow.BeginCommand(key.Id);
            DiagnosticLog.Debug("VirtualDeckActionStarted", $"Desktop Deck action '{key.Action}' started.");
            bool active = _toggleStates.TryGetValue(key.Id, out bool toggled)
                ? toggled
                : _states.TryGetValue(
                    key.Id,
                    out VirtualDeckState? existing)
                        && existing.Active;
            if (VirtualDeckButtonSemantics.HasToggleState(key)
                && !NeedsSpotify(key)
                && !key.Actions.Any(action => action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase)))
            {
                active = !active;
                _toggleStates[key.Id] = active;
                RefreshKey(key.Id);
            }
            Task<VirtualDeckState?> Execute() => VirtualDeckActionExecutor.ExecuteWithStateAsync(
                    key,
                    active,
                    press,
                    PluginContext(key),
                    _monitorLifetime.Token);
            VirtualDeckState? state = await (NeedsSpotify(key) ? SpotifyWorkAsync(Execute) : Execute());
            command.Dispose();
            if (state != null)
            {
                state.ButtonId = key.Id;
                if (NeedsSpotify(key))
                {
                    _toggleStates.Remove(key.Id);
                    if (SpotifyClient.ButtonOperation(key) == "play")
                        state.IconData = _states.GetValueOrDefault(key.Id)?.IconData ?? string.Empty;
                }
                ApplyState(state);
            }
            DiagnosticLog.Debug("VirtualDeckActionCompleted",
                $"Desktop Deck action '{key.Action}' completed in {Stopwatch.GetElapsedTime(actionStarted).TotalMilliseconds:F0} ms.");
            if (NeedsSpotify(key))
            {
                RequestSpotifyRefresh();
            }
        }
        catch (OperationCanceledException)
            when (_monitorLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (acquired)
            {
                gate.Release();
                acquired = false;
            }
            DiagnosticLog.Warning("VirtualDeckActionFailed", $"Desktop Deck action '{key.Action}' failed: {error.Message}");
            _toggleStates.Remove(key.Id);
            RefreshKey(key.Id);
            Debug.WriteLine(error);
            string caption = key.Title.Length > 0
                ? key.Title
                : (string)FindResource("VirtualDeck.Title");
            // Telling someone to go and find a button is not help. The key
            // that needs the account connected offers to connect it, and
            // then does what was asked.
            if (NeedsPlaylist(key) && SpotifyClient.IsConnected)
            {
                await ChoosePlaylistAsync(key, press);
                return;
            }
            if (NeedsSpotify(key)
                && (!SpotifyClient.IsConnected
                    || SpotifyClient.NeedsReconnect))
            {
                if (MessageBox.Show(
                        this,
                        LocalizationManager.Text(
                            "\u9019\u9846\u9375\u8981\u5148\u9023\u63a5 Spotify\u3002"
                                + "\u73fe\u5728\u9023\u63a5\uff1f"
                                + "\u6703\u958b\u555f\u700f\u89bd\u5668\u8b93\u4f60\u6388\u6b0a\u3002",
                            "This key needs Spotify connected. Connect now? "
                                + "A browser will open for you to approve."),
                        caption,
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    return;
                }
                if (SpotifyAppDialog.Choose(this) is not { } clientId)
                {
                    return;
                }
                try
                {
                    _ = await SpotifyClient.ConnectAsync(
                        clientId,
                        CancellationToken.None);
                }
                catch (Exception failure) when (
                    failure is InvalidOperationException or IOException
                        or TimeoutException or OperationCanceledException
                        or System.Net.Http.HttpRequestException)
                {
                    _ = MessageBox.Show(
                        this,
                        failure.Message,
                        caption,
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
                if (SpotifyClient.IsConnected)
                {
                    await RunKeyAsync(key, press);
                }
                return;
            }
            System.Media.SystemSounds.Beep.Play();
            if (NeedsSpotify(key))
            {
                SecondoDialog.ShowNotice(this,
                    error is SpotifyRateLimitException { Limit: { } spotifyLimit }
                        ? spotifyLimit.UserMessage(LocalizationManager.IsEnglish) : error.Message,
                    caption, MessageBoxImage.Warning);
                return;
            }
            // A beep into a debug listener nobody reads made a failing key
            // look like a dead key. Whatever went wrong, say it out loud.
            _ = MessageBox.Show(
                this,
                error is SpotifyRateLimitException { Limit: { } limit } ? limit.UserMessage(LocalizationManager.IsEnglish) : error.Message,
                caption,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            if (acquired)
            {
                gate.Release();
            }
        }
    }

    /// <summary>
    /// One dot per page, the one you are on larger and brighter.
    /// </summary>
    /// <remarks>
    /// The phone has shown these all along and the desktop showed the page's
    /// name instead, so how many pages there were, and where in them you
    /// were, was something only one of the two screens told you. At most
    /// nine, windowed around the current page -- the same rule the phone
    /// uses, so a deck with twenty pages does not grow a ribbon of dots.
    /// </remarks>
    private void ShowPageDots()
    {
        PageDots.Items.Clear();
        int count = Math.Min(9, _profile.Pages.Count);
        if (count <= 1) return;
        int start = Math.Min(Math.Max(0, _pageIndex - count / 2), _profile.Pages.Count - count);
        for (int index = 0; index < count; index++)
        {
            bool current = index + start == _pageIndex;
            PageDots.Items.Add(new System.Windows.Shapes.Ellipse
            {
                Width = current ? 5 : 4,
                Height = current ? 5 : 4,
                Margin = new Thickness(2, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(current
                    ? Color.FromRgb(0xF2, 0xF5, 0xF7)
                    : Color.FromRgb(0x5F, 0x6B, 0x73)),
            });
        }
    }

    /// <summary>Back to the first page, the way the phone's home mark does.</summary>
    private void HomePageButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_pageIndex == 0) return;
        _pageIndex = 0;
        _history.Clear();
        RebuildLayout();
    }

    private void PreviousPageButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _pageIndex = (_pageIndex - 1 + _profile.Pages.Count)
            % _profile.Pages.Count;
        _history.Clear();
        RebuildLayout();
    }

    private void NextPageButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _pageIndex = (_pageIndex + 1) % _profile.Pages.Count;
        _history.Clear();
        RebuildLayout();
    }

    private void DragBar_MouseLeftButtonDown(
        object sender,
        System.Windows.Input.MouseButtonEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void Overlay_MouseLeftButtonDown(
        object sender,
        System.Windows.Input.MouseButtonEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.ChangedButton != System.Windows.Input.MouseButton.Left
            || eventArgs.ButtonState
                != System.Windows.Input.MouseButtonState.Pressed
            || IsKeyOrResizeControl(eventArgs.OriginalSource as DependencyObject))
        {
            return;
        }

        DragMove();
        eventArgs.Handled = true;
    }

    private static bool IsKeyOrResizeControl(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.Thumb
                or ScrollViewer)
            {
                return true;
            }
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void HideButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        HideDesktopDeck();
    }

    private void Overlay_PreviewKeyDown(
        object sender,
        System.Windows.Input.KeyEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Key != System.Windows.Input.Key.Escape)
        {
            return;
        }
        HideDesktopDeck();
        eventArgs.Handled = true;
    }

    private void PinButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Topmost = !Topmost;
        PinGlyph.Opacity = Topmost ? 1 : 0.45;
    }

    private static SolidColorBrush Brush(string value)
    {
        try
        {
            return new SolidColorBrush(
                (Color)ColorConverter.ConvertFromString(value));
        }
        catch (FormatException)
        {
            return new SolidColorBrush(Color.FromRgb(0x66, 0xE3, 0xFF));
        }
    }

    private void EnsureMonitoring()
    {
        if (!_monitorLifetime.IsCancellationRequested && (_monitorTask == null || _monitorTask.IsCompleted))
        {
            // A failed read ends the observer. Showing the same window again
            // must restart it even though WPF does not raise Loaded again.
            _monitorTask = MonitorAsync(_monitorLifetime.Token);
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        (VirtualDeckButton Button, VirtualDeckAction Action)[] monitored = Profiles()
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .Select(button => (
                Button: button,
                Action: button.EffectiveActions().FirstOrDefault(action =>
                    action.Type.Equals("monitor", StringComparison.OrdinalIgnoreCase))))
            .Where(item => item.Action != null)
            .Select(item => (item.Button, item.Action!))
            .ToArray();
        if (monitored.Length == 0)
        {
            return;
        }
        string[] metrics = monitored
            .Select(item => item.Action.Value)
            .Where(HardwareMetricKeys.IsSupported)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (metrics.Length == 0)
        {
            return;
        }
        try
        {
            await using HardwareMetricsSession session =
                await HardwareMetricsSession.OpenAsync(metrics, cancellationToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            do
            {
                var reads = monitored.ToDictionary(item => item.Button.Id, item => _stateFlow.BeginRead(item.Button.Id));
                IReadOnlyDictionary<string, double> values =
                    await session.ReadAsync(cancellationToken);
                var updates = new List<VirtualDeckState>(monitored.Length);
                foreach ((VirtualDeckButton button, VirtualDeckAction action) in monitored)
                {
                    double? value = values.TryGetValue(action.Value, out double reading)
                        ? reading : null;
                    double[] history = AddHistory(action.Value, value);
                    string statistic = action.GetSetting("statistic", "current");
                    value = VirtualDeckMonitorIdentity.Statistic(history, value, statistic);
                    updates.Add(new VirtualDeckState
                    {
                        ButtonId = button.Id,
                        Enabled = value.HasValue,
                        Color = VirtualDeckColor.Threshold(action, value, button.Color),
                        Monitor = new VirtualDeckMonitorState
                        {
                            Metric = action.Value,
                            Visualization = action.GetSetting("visualization", "text"),
                            Value = value,
                            Minimum = action.GetNumber("minimum", 0),
                            Maximum = action.GetNumber("maximum", 100),
                            Unit = action.GetSetting("unit"),
                            Label = VirtualDeckMonitorIdentity.ResolveLabel(action, button.Title,
                                _layout.DisplayLanguage == "zh-TW"),
                            Decimals = Math.Clamp(action.GetInteger("decimals", 0), 0, 3),
                            History = history,
                            TrackColor = action.GetSetting("trackColor", "#2B393F"),
                        },
                    });
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    foreach (VirtualDeckState state in updates)
                    {
                        ApplyObservedState(state, reads[state.ButtonId]);
                    }
                });
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Secondo.Windows.Diagnostics.DiagnosticLog.Warning(
                "DesktopDeckMonitoringStopped", error.Message);
            Debug.WriteLine(error);
        }
    }

    private async Task ObservePluginsAsync(CancellationToken cancellationToken)
    {
        var registrations = Profiles()
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .SelectMany(button => button.EffectiveActions()
                .Where(action => action.Type.Equals(
                    "plugin",
                    StringComparison.OrdinalIgnoreCase))
                .Select(action => (
                    button.Id,
                    Action: action,
                    Context: PluginContext(button))))
            .ToArray();
        if (registrations.Length == 0)
        {
            return;
        }
        try
        {
            await StreamDeckPluginRuntime.ObserveAsync(
                registrations,
                async state =>
                {
                    await Dispatcher.InvokeAsync(() => ApplyState(state));
                },
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }

    private StreamDeckPluginContext PluginContext(VirtualDeckButton button)
    {
        return StreamDeckPluginContext.Create(
            "secondo-desktop",
            _layout.Name,
            _layout,
            button);
    }

    /// <summary>
    /// The machine's volume and mute, and the microphone's, on the keys that
    /// show them, read the way the phone's session reads them. Without it a
    /// volume knob here opened at half way, whatever the volume was.
    /// </summary>
    private async Task ObserveAudioAsync(CancellationToken cancellationToken)
    {
        VirtualDeckButton[] keys = Profiles()
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .Where(button => button.EffectiveActions().Any(action =>
                action.Type.Equals("volume", StringComparison.OrdinalIgnoreCase)
                || action.Type.Equals("microphone", StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (keys.Length == 0) return;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            do
            {
                var reads = keys.ToDictionary(key => key.Id, key => _stateFlow.BeginRead(key.Id));
                SystemAudioState.Reading? playback = SystemAudioState.TryRead();
                SystemAudioState.Reading? capture = SystemAudioState.TryReadCapture();
                VirtualDeckState[] updates = [.. keys.Select(key => SystemAudioState.StateFor(key, playback, capture)
                    ?? new VirtualDeckState { ButtonId = key.Id, Enabled = false, StateKnown = false })];
                await Dispatcher.InvokeAsync(() =>
                {
                    foreach (VirtualDeckState state in updates) ApplyObservedState(state, reads[state.ButtonId]);
                });
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ObserveIntegrationsAsync(
        CancellationToken cancellationToken)
    {
        var registrations = Profiles()
            .SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons)
            .SelectMany(button => button.EffectiveActions()
                .Where(action => action.Type.Equals(
                    "obs",
                    StringComparison.OrdinalIgnoreCase))
                .Select(action => (Button: button, Action: action)))
            .ToArray();
        if (registrations.Length == 0)
        {
            return;
        }
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                foreach ((VirtualDeckButton button, VirtualDeckAction action)
                    in registrations)
                {
                    VirtualDeckStateFlow.Read read = _stateFlow.BeginRead(button.Id);
                    VirtualDeckState? state = null;
                    try
                    {
                        state = await VirtualDeckNetworkActions.ReadObsStateAsync(
                            action,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Debug.WriteLine(error);
                        state = new VirtualDeckState { Enabled = false, StateKnown = false };
                    }
                    if (state == null)
                    {
                        continue;
                    }
                    state.ButtonId = button.Id;
                    await Dispatcher.InvokeAsync(() => ApplyObservedState(state, read));
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken)
                .ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ObserveSmartHomeAsync(CancellationToken cancellationToken)
    {
        var registrations = Profiles().SelectMany(profile => profile.Pages)
            .SelectMany(page => page.Buttons).DistinctBy(button => button.Id)
            .SelectMany(button => button.EffectiveActions()
                .Where(action => action.Type.Equals("smarthome", StringComparison.OrdinalIgnoreCase))
                .Take(1).Select(action => (button.Id, Action: action))).ToArray();
        try
        {
            await Secondo.Host.SmartHome.SmartHome.ObserveAsync(registrations,
                async state => await Dispatcher.InvokeAsync(() => ApplyState(state)), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            DiagnosticLog.Warning("VirtualDeckSmartHomeStateUnavailable", error.Message);
        }
    }

    private double[] AddHistory(string metric, double? value)
    {
        if (string.IsNullOrWhiteSpace(metric))
        {
            return [];
        }
        if (!_monitorHistory.TryGetValue(metric, out Queue<double>? history))
        {
            history = new Queue<double>();
            _monitorHistory[metric] = history;
        }
        if (value.HasValue)
        {
            history.Enqueue(value.Value);
            while (history.Count > 60)
            {
                history.Dequeue();
            }
        }
        return history.ToArray();
    }

}
