using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using ScreenBridge.Host.SmartHome;

namespace ScreenBridge.App;

public partial class SmartHomeLoginWindow : Window
{
    internal enum Target
    {
        SwitchBot,
    }

    private const string SwitchBotAuthorize =
        "https://sp.oauth.switchbot.net/login";

    private static readonly string SwitchBotClientId = ScreenBridge.Host.SmartHome.SwitchBotSecrets.ClientId;
    private const string SwitchBotRedirect = "http://127.0.0.1:53245/callback";

    private readonly string _switchBotState = Convert.ToHexString(
        RandomNumberGenerator.GetBytes(24));
    private bool _finished;

    internal string? Summary { get; private set; }

    internal SmartHomeLoginWindow(Target target)
        : this(target, previewOnly: false)
    {
    }

    internal SmartHomeLoginWindow(Target target, bool previewOnly)
    {
        InitializeComponent();
        _ = target;
        Title = "SwitchBot";
        StatusText.Text = LocalizationManager.Text(
            "請在下方的官方頁面登入。ScreenBridge 不會取得密碼。",
            "Sign in on the official page below. ScreenBridge never receives "
                + "your password.");
        Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(
            0x10,
            0x13,
            0x15);

        if (previewOnly)
        {
            StatusText.Text = LocalizationManager.Text(
                "登入頁面會在這裡開啟。ScreenBridge 不會取得您的密碼。",
                "The sign-in page opens here. ScreenBridge never receives your password.");
        }
        else
        {
            Loaded += Start;
        }
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }

    private async void Start(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            string userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ScreenBridge",
                "WebView2",
                "SmartHome");
            Directory.CreateDirectory(userData);
            CoreWebView2Environment environment = await CoreWebView2Environment
                .CreateAsync(userDataFolder: userData)
                .ConfigureAwait(true);
            await Browser.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
            await Browser.CoreWebView2.Profile.ClearBrowsingDataAsync()
                .ConfigureAwait(true);
        }
        catch (Exception error) when (error is IOException
            or UnauthorizedAccessException
            or WebView2RuntimeNotFoundException
            or InvalidOperationException
            or COMException)
        {
            StatusText.Text = LocalizationManager.Text(
                "無法啟動登入頁面：",
                "The sign-in page could not start: ") + error.Message;
            return;
        }

        // Those flows also open a window of their own. Unhandled, the window
        // is simply never created and whatever it was carrying is lost, so it
        // is routed into this one instead.
        Browser.CoreWebView2.NewWindowRequested += (_, request) =>
        {
            request.NewWindow = Browser.CoreWebView2;
            request.Handled = true;
        };

        Browser.CoreWebView2.NavigationStarting += NavigationStarting;
        Browser.CoreWebView2.NavigationCompleted += Navigated;
        Browser.CoreWebView2.Navigate(SwitchBotLoginUrl());
    }

    private string SwitchBotLoginUrl() =>
        SwitchBotAuthorize
        + "?client_id=" + Uri.EscapeDataString(SwitchBotClientId)
        + "&response_type=code"
        + "&scope=api_login"
        + "&redirect_uri=" + Uri.EscapeDataString(SwitchBotRedirect)
        + "&state=" + Uri.EscapeDataString(_switchBotState);

    /// <summary>
    /// SwitchBot finishes by sending the browser to an address on this
    /// machine. The authorization code rides on it, so the navigation is
    /// stopped before it is attempted and the code read off it.
    /// </summary>
    private async void NavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs eventArgs)
    {
        _ = sender;
        if (!eventArgs.Uri.StartsWith(
                SwitchBotRedirect,
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        eventArgs.Cancel = true;
        try
        {
            await SwitchBotStepAsync(eventArgs.Uri).ConfigureAwait(true);
        }
        catch (Exception error)
        {
            _finished = false;
            StatusText.Text = error.Message;
        }
    }

    private void Navigated(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs eventArgs)
    {
        _ = sender;

        // A page that failed to load is the thing most likely to be wrong
        // here, and the browser only shows its own error text. Recording the
        // address and the reason turns "the address does not exist" into
        // something that names which address.
        if (!eventArgs.IsSuccess)
        {
            string failed = Browser.CoreWebView2.Source;
            DiagnosticLog.Debug(
                "SmartHomeLoginFailed",
                failed + "  -> " + eventArgs.WebErrorStatus);
            StatusText.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                LocalizationManager.Text(
                    "這個網址打不開：{0}（{1}）",
                    "This address would not load: {0} ({1})"),
                failed,
                eventArgs.WebErrorStatus);
            return;
        }

    }

    private async Task SwitchBotStepAsync(string url)
    {
        if (_finished)
        {
            return;
        }

        Dictionary<string, string> query = Query(new Uri(url));
        if (!query.TryGetValue("state", out string? state)
            || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(state),
                System.Text.Encoding.UTF8.GetBytes(_switchBotState)))
        {
            StatusText.Text = LocalizationManager.Text(
                "SwitchBot 登入驗證失敗，請重試。",
                "SwitchBot sign-in validation failed. Try again.");
            return;
        }

        if (!query.TryGetValue("code", out string? code))
        {
            StatusText.Text = query.TryGetValue("error_description", out string? detail)
                ? detail
                : LocalizationManager.Text(
                    "SwitchBot 沒有傳回授權碼。",
                    "SwitchBot returned no authorization code.");
            return;
        }

        _finished = true;
        StatusText.Text = LocalizationManager.Text(
            "正在完成 SwitchBot 授權…",
            "Finishing SwitchBot authorization…");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        SwitchBotAccount.OAuthResult result = await SwitchBotAccount
            .ExchangeAsync(code, SwitchBotRedirect, timeout.Token)
            .ConfigureAwait(true);
        if (!result.Succeeded)
        {
            StatusText.Text = result.Problem ?? LocalizationManager.Text(
                "SwitchBot 拒絕了這次授權。",
                "SwitchBot refused this authorization.");
            _finished = false;
            return;
        }

        List<SmartHomeDevice> devices = await SwitchBotCloud
            .DiscoverAsync(result.Token, result.Secret, timeout.Token)
            .ConfigureAwait(true);

        SmartHomeSettings settings = SmartHomeStore.Settings;
        settings.SwitchBotToken = result.Token;
        settings.SwitchBotSecret = result.Secret;
        SmartHomeStore.Save(settings);

        Summary = devices.Count == 0
            ? LocalizationManager.Text(
                "SwitchBot 已連結；目前沒有可用裝置。",
                "SwitchBot is connected; no supported devices were found.")
            : string.Join(", ", devices.Select(device => device.Name));
        DialogResult = true;
        Close();
    }

    private static Dictionary<string, string> Query(Uri uri) =>
        uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .ToDictionary(
                pair => Uri.UnescapeDataString(pair[0]),
                pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')),
                StringComparer.OrdinalIgnoreCase);
}
