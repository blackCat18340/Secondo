using System.Text.Json;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using ScreenBridge.Host.Input;

namespace ScreenBridge.App;

internal sealed class StreamDeckPropertyInspectorWindow : Window
{
    private readonly StreamDeckPropertyInspectorInfo _info;
    private readonly WebView2 _browser = new();
    private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _closed;
    private ulong? _navigationId;
    internal Task<string> Ready => _ready.Task;
    private readonly TextBlock _status = new()
    {
        Margin = new Thickness(24),
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    internal StreamDeckPropertyInspectorWindow(
        StreamDeckPropertyInspectorInfo info,
        bool previewOnly = false,
        string actionName = "",
        string pluginName = "")
    {
        _info = info;
        Title = actionName.Length > 0
            ? actionName
            : (string)FindResource("VirtualDeck.PluginSettings");
        Width = 430;
        Height = 660;
        MinWidth = 360;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 52,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        FontFamily = (FontFamily)FindResource("EditorFontFamily");
        Background = (Brush)FindResource("EditorPanelBrush");
        Foreground = (Brush)FindResource("EditorInkBrush");
        _status.Foreground = (Brush)FindResource("EditorMutedBrush");
        _status.FontSize = TextScale.Caption;
        _status.TextAlignment = TextAlignment.Center;

        var root = new Grid
        {
            Background = (Brush)FindResource("EditorPanelBrush"),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The title says which action is being configured and which plugin
        // it belongs to; "Plugin settings" alone said neither.
        var header = new Grid { Height = 52, Margin = new Thickness(18, 0, 10, 0) };
        var heading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        heading.Children.Add(new TextBlock
        {
            Text = Title,
            Foreground = (Brush)FindResource("EditorInkBrush"),
            FontSize = TextScale.Subhead,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (pluginName.Length > 0)
        {
            heading.Children.Add(new TextBlock
            {
                Text = pluginName,
                Margin = new Thickness(12, 0, 0, 0),
                Foreground = (Brush)FindResource("EditorMutedBrush"),
                FontSize = TextScale.Caption,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        header.Children.Add(heading);
        var close = new Button
        {
            Content = new TextBlock
            {
                Text = "\uE711",
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 11,
                Foreground = (Brush)FindResource("EditorMutedBrush"),
            },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("IconButton"),
            ToolTip = FindResource("Common.Close"),
        };
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        close.Click += (_, _) => Close();
        header.Children.Add(close);
        root.Children.Add(new Border
        {
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            UseLayoutRounding = true,
            Child = header,
        });

        // The plugin's own page sits inside a boundary, so it is clear
        // where our window stops and the plugin's drawing starts.
        var surface = new Grid { Background = (Brush)FindResource("EditorWellBrush") };
        surface.Children.Add(_browser);
        surface.Children.Add(_status);
        var frame = new Border
        {
            Margin = new Thickness(16, 14, 16, 14),
            CornerRadius = new CornerRadius(8),
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            UseLayoutRounding = true,
            Child = surface,
        };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);

        var done = new Button
        {
            Content = FindResource("Common.Done"),
            MinWidth = 96,
            MinHeight = 36,
            Padding = new Thickness(18, 0, 18, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1A, 0x18, 0x16)),
            Background = (Brush)FindResource("EditorInkBrush"),
            Style = (Style)FindResource("RoundedButton"),
        };
        done.Click += (_, _) => Close();
        var footer = new Border
        {
            BorderBrush = (Brush)FindResource("EditorRuleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 13, 18, 13),
            UseLayoutRounding = true,
            Child = done,
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        DarkWindowChrome.Apply(this);
        if (previewOnly)
        {
            _browser.Visibility = Visibility.Collapsed;
            _status.Visibility = Visibility.Visible;
            _status.Text = LocalizationManager.Text(
                "外掛自己的設定畫面會顯示在這裡。",
                "The plugin draws its own settings here.");
        }
        else
        {
            Loaded += Window_Loaded;
        }
        Closed += (_, _) => { _closed = true; _ready.TrySetCanceled(); _browser.Dispose(); };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null,
                string.IsNullOrWhiteSpace(_info.UserDataFolder) ? null : _info.UserDataFolder);
            if (_closed) return;
            await _browser.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            _browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _browser.CoreWebView2.NavigationStarting += (_, navigation) => _navigationId = navigation.NavigationId;
            _browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;
            _browser.Source = new Uri(_info.HtmlPath);
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException
            or InvalidOperationException or FileNotFoundException or System.Runtime.InteropServices.COMException)
        {
            if (_closed) return;
            _ready.TrySetException(error);
            _browser.Visibility = Visibility.Collapsed;
            _status.Visibility = Visibility.Visible;
            _status.Text = (string)FindResource(
                "VirtualDeck.PluginSettingsUnavailable")
                + Environment.NewLine + Environment.NewLine + error.Message;
        }
    }

    private async void Browser_NavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs eventArgs)
    {
        _ = sender;
        if (_closed || _navigationId != eventArgs.NavigationId) return;
        if (!eventArgs.IsSuccess)
        {
            _ready.TrySetException(new InvalidOperationException("The Stream Deck property inspector navigation failed: " + eventArgs.WebErrorStatus));
            _status.Text = (string)FindResource(
                "VirtualDeck.PluginSettingsFailed");
            _status.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            string entryPoint = await StreamDeckHtmlBootstrap.ConnectAsync(_browser,
                _info.Port.ToString(CultureInfo.InvariantCulture), _info.Uuid,
                _info.RegistrationEvent, _info.RegistrationInfo, _info.ActionInfo);
            _ready.TrySetResult(entryPoint);
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException)
        {
            if (_closed) return;
            _ready.TrySetException(error);
            _status.Text = (string)FindResource("VirtualDeck.PluginSettingsFailed") + Environment.NewLine + error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }
}
