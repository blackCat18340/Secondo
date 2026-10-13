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
        bool previewOnly = false)
    {
        _info = info;
        Title = (string)FindResource("VirtualDeck.PluginSettings");
        Width = 430;
        Height = 660;
        MinWidth = 360;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 48,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        Background = (Brush)FindResource("PageBrush");
        Foreground = (Brush)FindResource("TextBrush");
        _status.Foreground = (Brush)FindResource("MutedTextBrush");
        _status.FontSize = TextScale.Body;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var header = new Grid
        {
            Height = 48,
            Margin = new Thickness(16, 0, 10, 0),
        };
        header.Children.Add(new TextBlock
        {
            Text = Title,
            Foreground = (Brush)FindResource("TextBrush"),
            FontSize = TextScale.Subhead,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var close = new Button
        {
            Content = "\uE711",
            FontFamily = new FontFamily("Segoe Fluent Icons"),
            Width = 34,
            Height = 34,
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
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        });
        var surface = new Grid();
        Grid.SetRow(surface, 1);
        surface.Background = (Brush)FindResource("WellBrush");
        surface.Children.Add(_browser);
        surface.Children.Add(_status);
        root.Children.Add(surface);
        Content = root;
        DarkWindowChrome.Apply(this);
        if (previewOnly)
        {
            _browser.Visibility = Visibility.Collapsed;
            _status.Visibility = Visibility.Visible;
            _status.Text = LocalizationManager.Text(
                "外掛設定會顯示在這裡。",
                "Plugin settings appear here.");
        }
        else
        {
            Loaded += Window_Loaded;
        }
        Closed += (_, _) => _browser.Dispose();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            await _browser.EnsureCoreWebView2Async();
            _browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            _browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _browser.CoreWebView2.NavigationCompleted += Browser_NavigationCompleted;
            _browser.Source = new Uri(_info.HtmlPath);
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException
            or InvalidOperationException or FileNotFoundException)
        {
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
        if (!eventArgs.IsSuccess)
        {
            _status.Text = (string)FindResource(
                "VirtualDeck.PluginSettingsFailed");
            _status.Visibility = Visibility.Visible;
            return;
        }
        string script = "window.connectElgatoStreamDeckSocket?.("
            + string.Join(",", new[]
            {
                JsonSerializer.Serialize(_info.Port.ToString(CultureInfo.InvariantCulture)),
                JsonSerializer.Serialize(_info.Uuid),
                JsonSerializer.Serialize(_info.RegistrationEvent),
                JsonSerializer.Serialize(_info.RegistrationInfo),
                JsonSerializer.Serialize(_info.ActionInfo),
            })
            + ");";
        await _browser.ExecuteScriptAsync(script);
    }
}
