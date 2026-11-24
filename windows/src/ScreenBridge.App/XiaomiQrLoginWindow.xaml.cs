using System.Windows.Media.Imaging;
using QRCoder;
using ScreenBridge.Host.SmartHome;

namespace ScreenBridge.App;

public partial class XiaomiQrLoginWindow : Window
{
    private CancellationTokenSource? _login;
    private bool _closed;
    internal string? Summary { get; private set; }

    internal XiaomiQrLoginWindow(bool previewOnly = false)
    {
        InitializeComponent();
        SmartHomeText.UseEnglish = LocalizationManager.IsEnglish;
        Title = HeadingText.Text = LocalizationManager.Text("登入小米", "Sign in to Xiaomi");
        InstructionText.Text = LocalizationManager.Text(
            "使用米家 App 掃碼並確認登入，裝置將自動加入。",
            "Scan with the Mi Home app and approve sign-in. Your devices will be added automatically.");
        RegionLabel.Text = LocalizationManager.Text("地區", "Region");
        AutoRegionItem.Content = LocalizationManager.Text("自動偵測", "Automatic");
        string[] chineseRegions = ["自動偵測", "台灣", "中國大陸", "新加坡", "歐洲", "美國", "俄羅斯", "印度", "印度（i2）"];
        if (!LocalizationManager.IsEnglish)
            for (int index = 0; index < RegionBox.Items.Count; index++)
                ((ComboBoxItem)RegionBox.Items[index]).Content = chineseRegions[index];
        CancelButton.Content = LocalizationManager.Text("取消", "Cancel");
        RetryButton.Content = LocalizationManager.Text("重新產生", "New QR code");
        LoadingText.Text = LocalizationManager.Text("取得 QR Code…", "Getting QR code…");
        Closed += (_, _) => { _closed = true; _login?.Cancel(); };
        if (previewOnly)
        {
            QrImage.Source = QrCode(new Uri("https://account.xiaomi.com/"));
            LoadingText.Visibility = Visibility.Collapsed;
            StatusText.Text = LocalizationManager.Text("等待掃碼確認", "Waiting for approval");
        }
        else Loaded += async (_, _) => await SignInAsync();
    }

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        DarkWindowChrome.Apply(this);
    }

    private async Task SignInAsync()
    {
        _login?.Cancel();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        _login = cancellation;
        RetryButton.IsEnabled = false;
        RegionBox.IsEnabled = true;
        QrImage.Source = null;
        LoadingText.Visibility = Visibility.Visible;
        StatusText.Foreground = (Brush)FindResource("EditorMutedBrush");
        StatusText.Text = "";
        try
        {
            using var client = new XiaomiCloudClient();
            XiaomiCloudClient.QrLogin login = await client.BeginLoginAsync(
                LocalizationManager.IsEnglish, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested) return;
            QrImage.Source = FromBytes(await client.QrImageAsync(login, cancellation.Token));
            if (_closed || cancellation.IsCancellationRequested) return;
            LoadingText.Visibility = Visibility.Collapsed;
            StatusText.Text = LocalizationManager.Text("等待掃碼確認", "Waiting for approval");
            RetryButton.IsEnabled = true;
            XiaomiAccount account = await client.CompleteLoginAsync(login, "auto", cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested) return;
            account = account with { Region = (RegionBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto" };
            RegionBox.IsEnabled = false;
            RetryButton.IsEnabled = false;
            QrImage.Opacity = 0.3;
            StatusText.Text = LocalizationManager.Text("正在同步米家裝置…", "Syncing Mi Home devices…");
            var devices = await XiaomiCloud.DevicesAsync(account, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested) return;
            XiaomiCloud.Remember(devices, account);
            Summary = LocalizationManager.Text($"已連結 · {devices.Count} 台裝置",
                $"Connected · {devices.Count} devices");
            DialogResult = true;
        }
        catch (OperationCanceledException) when (_closed || !ReferenceEquals(_login, cancellation)) { }
        catch (Exception error)
        {
            if (_closed || !ReferenceEquals(_login, cancellation)) return;
            LoadingText.Visibility = Visibility.Collapsed;
            QrImage.Opacity = 0.3;
            StatusText.Foreground = (Brush)FindResource("WarningBrush");
            StatusText.Text = error is TimeoutException or OperationCanceledException
                ? LocalizationManager.Text("登入逾時，請重新產生 QR Code。", "Sign-in timed out. Generate a new QR code.")
                : error is System.Net.Http.HttpRequestException
                    ? LocalizationManager.Text("無法連線至小米，請檢查網路後重試。", "Could not reach Xiaomi. Check your connection and retry.")
                    : error.Message;
        }
        finally
        {
            if (!_closed && ReferenceEquals(_login, cancellation))
            {
                _login = null;
                RetryButton.IsEnabled = true;
                RegionBox.IsEnabled = true;
            }
        }
    }

    private static BitmapImage QrCode(Uri address)
    {
        using QRCodeData data = QRCodeGenerator.GenerateQrCode(address.AbsoluteUri, QRCodeGenerator.ECCLevel.Q);
        using var renderer = new PngByteQRCode(data);
        return FromBytes(renderer.GetGraphic(8));
    }

    private static BitmapImage FromBytes(byte[] data)
    {
        using var stream = new MemoryStream(data);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        QrImage.Opacity = 1;
        await SignInAsync();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
