using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenBridge.Host.SmartHome;

namespace ScreenBridge.App;

public partial class SmartHomeSetupWindow : Window
{
    private IReadOnlyList<SmartHomeDevice> _devices;
    private bool _scanning;

    internal bool Changed { get; private set; }

    internal SmartHomeSetupWindow()
    {
        InitializeComponent();
        SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        _devices = SmartHome.Known;

        Title = LocalizationManager.Text("智慧家庭", "Smart home");
        TitleText.Text = Title;
        IntroText.Text = LocalizationManager.Text(
            "掃描區域網路裝置，或連結需要帳號的品牌。",
            "Scan local devices or connect brands that require an account.");
        ScanTitleText.Text = LocalizationManager.Text("掃描裝置", "Scan devices");
        ScanDescriptionText.Text = LocalizationManager.Text(
            "搜尋同一網路上的智慧家庭裝置",
            "Find smart-home devices on this network");
        AccountHeadingText.Text = LocalizationManager.Text("帳號", "Accounts");
        CloseButton.Content = LocalizationManager.Text("關閉", "Close");

        RefreshUi();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private void RefreshUi()
    {
        SmartHomeSettings settings = SmartHomeStore.Settings;
        bool xiaomiLinked = settings.XiaomiAccount is { IsLinked: true };
        bool switchBotLinked = settings.SwitchBotToken.Length > 0
            && settings.SwitchBotSecret.Length > 0;

        UpdateAccount(
            XiaomiStatusText,
            XiaomiActionButton,
            XiaomiRemoveButton,
            xiaomiLinked,
            settings.XiaomiDevices.Count);
        if (xiaomiLinked && XiaomiCloud.LastError is { Length: > 0 } xiaomiError)
            XiaomiStatusText.Text = xiaomiError;
        UpdateAccount(
            SwitchBotStatusText,
            SwitchBotActionButton,
            SwitchBotRemoveButton,
            switchBotLinked,
            DevicesFor("switchbot:").Count + DevicesFor("switchbot-ir:").Count);

        ScanActionText.Text = _scanning
            ? LocalizationManager.Text("掃描中…", "Scanning…")
            : LocalizationManager.Text("掃描", "Scan");
        ScanButton.IsEnabled = !_scanning;

        // Name what was found, rather than only counting it. "6 ready" with no
        // way to see which six is a dead end: the answer belongs where the
        // question is asked.
        string[] names = [.. _devices
            .Where(device => device.Readiness == SmartHomeReadiness.Ready)
            .Select(device => device.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))];
        ScanDescriptionText.Text = names.Length == 0
            ? LocalizationManager.Text(
                "搜尋同一網路上的智慧家庭裝置",
                "Look for smart home devices on this network")
            : Listed(names);

        int ready = _devices.Count(device => device.Readiness == SmartHomeReadiness.Ready);
        int pending = _devices.Count(device => device.Readiness == SmartHomeReadiness.NeedsCredential);
        StatusText.Text = _devices.Count == 0
            ? LocalizationManager.Text("尚未找到裝置", "No devices found yet")
            : string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Text(
                    "{0} 台可用 · {1} 台待授權",
                    "{0} ready · {1} need authorization"),
                ready,
                pending);
    }

    /// <summary>
    /// As many names as fit on one line, then how many more there are.
    /// </summary>
    /// <remarks>
    /// Four is what a single line holds at this width before it wraps and
    /// pushes the card taller than the one beside it.
    /// </remarks>
    private static string Listed(IReadOnlyList<string> names)
    {
        const int shown = 4;
        string separator = LocalizationManager.Text("、", ", ");
        if (names.Count <= shown)
        {
            return string.Join(separator, names);
        }
        return string.Join(separator, names.Take(shown))
            + string.Format(
                CultureInfo.CurrentCulture,
                LocalizationManager.Text("，另外 {0} 台", " and {0} more"),
                names.Count - shown);
    }

    private static void UpdateAccount(
        TextBlock status,
        Button action,
        Button remove,
        bool linked,
        int deviceCount)
    {
        status.Text = linked
            ? deviceCount > 0
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Text("已連結 · {0} 台裝置", "Connected · {0} devices"),
                    deviceCount)
                : LocalizationManager.Text("已連結", "Connected")
            : LocalizationManager.Text("尚未連結", "Not connected");
        status.Foreground = new SolidColorBrush(linked
            ? Color.FromRgb(0x52, 0xD2, 0xA0)
            : Color.FromRgb(0x92, 0x9C, 0xA2));
        action.Content = linked
            ? LocalizationManager.Text("重新登入", "Sign in again")
            : LocalizationManager.Text("登入", "Sign in");
        remove.Content = LocalizationManager.Text("移除", "Remove");
        remove.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
    }

    private IReadOnlyList<SmartHomeDevice> DevicesFor(string prefix) =>
        [.. _devices.Where(device =>
            device.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];

    private async void Scan_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        await ScanAsync().ConfigureAwait(true);
    }

    private async Task ScanAsync()
    {
        if (_scanning)
        {
            return;
        }

        _scanning = true;
        RefreshUi();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            _devices = await SmartHome.ScanAsync(timeout.Token).ConfigureAwait(true);
            Changed = true;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = LocalizationManager.Text(
                "掃描逾時，請確認裝置與電腦位於同一網路。",
                "The scan timed out. Check that the device is on this network.");
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
        }
        finally
        {
            _scanning = false;
            RefreshUi();
        }
    }

    private async void Account_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button { Tag: string brand })
        {
            return;
        }

        if (brand == "xiaomi")
        {
            var xiaomi = new XiaomiQrLoginWindow { Owner = this };
            if (xiaomi.ShowDialog() != true)
            {
                return;
            }
            Changed = true;
            StatusText.Text = xiaomi.Summary ?? LocalizationManager.Text("完成", "Done");
            await ScanAsync().ConfigureAwait(true);
            return;
        }

        var login = new SmartHomeLoginWindow(SmartHomeLoginWindow.Target.SwitchBot)
        {
            Owner = this,
        };
        if (login.ShowDialog() != true)
        {
            return;
        }

        Changed = true;
        StatusText.Text = login.Summary ?? LocalizationManager.Text("完成", "Done");
        await ScanAsync().ConfigureAwait(true);
    }

    private void RemoveAccount_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = eventArgs;
        if (sender is not Button { Tag: string brand })
        {
            return;
        }

        string name = brand == "xiaomi" ? "Xiaomi" : "SwitchBot";
        if (MessageBox.Show(
                this,
                string.Format(
                    CultureInfo.CurrentCulture,
                    LocalizationManager.Text(
                        "要移除 {0} 的授權嗎？",
                        "Remove the {0} credentials?"),
                    name),
                name,
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        SmartHomeSettings settings = SmartHomeStore.Settings;
        if (brand == "xiaomi")
        {
            settings.MiioTokens.Clear();
            settings.MiioNames.Clear();
            settings.MiioModels.Clear();
            settings.XiaomiAccount = null;
            settings.XiaomiDevices.Clear();
        }
        else
        {
            settings.SwitchBotToken = string.Empty;
            settings.SwitchBotSecret = string.Empty;
        }
        SmartHomeStore.Save(settings);
        Changed = true;
        RefreshUi();
    }

    private void Close_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }
}
