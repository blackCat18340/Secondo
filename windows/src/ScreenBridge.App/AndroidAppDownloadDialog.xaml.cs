using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace ScreenBridge.App;

public partial class AndroidAppDownloadDialog : Window
{
    private readonly LocalApkDownloadServer _downloadServer;
    private Uri? _downloadUri;

    internal AndroidAppDownloadDialog(string apkPath)
    {
        InitializeComponent();
        _downloadServer = LocalApkDownloadServer.Start(apkPath);
        _downloadServer.DownloadCompleted +=
            DownloadServer_DownloadCompleted;
        NetworkAddressComboBox.ItemsSource =
            _downloadServer.Addresses;
        // Picking an address only matters on multi-homed machines.
        NetworkAddressPanel.Visibility =
            _downloadServer.Addresses.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
        NetworkAddressComboBox.SelectedIndex = 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int attribute,
        ref int value,
        int size);

    protected override void OnSourceInitialized(EventArgs eventArgs)
    {
        base.OnSourceInitialized(eventArgs);
        IntPtr handle = new WindowInteropHelper(this).Handle;
        const int useImmersiveDarkMode = 20;
        const int windowCornerPreference = 33;
        const int systemBackdropType = 38;
        const int roundCorners = 2;
        const int acrylicBackdrop = 3;

        int darkMode = 1;
        _ = DwmSetWindowAttribute(
            handle,
            useImmersiveDarkMode,
            ref darkMode,
            sizeof(int));
        int corners = roundCorners;
        _ = DwmSetWindowAttribute(
            handle,
            windowCornerPreference,
            ref corners,
            sizeof(int));
        int backdrop = acrylicBackdrop;
        if (DwmSetWindowAttribute(
                handle,
                systemBackdropType,
                ref backdrop,
                sizeof(int)) == 0)
        {
            Background = Brushes.Transparent;
        }
    }

    private void NetworkAddressComboBox_SelectionChanged(
        object sender,
        System.Windows.Controls.SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (NetworkAddressComboBox.SelectedItem
            is not NetworkAddressChoice selected)
        {
            return;
        }

        _downloadUri =
            _downloadServer.GetDownloadUri(selected.Address);
        DownloadAddressText.Text = _downloadUri.AbsoluteUri;
        QrCodeImage.Source = CreateQrCode(_downloadUri);
        SetTransferStatus(
            completed: false,
            LocalizationManager.Text(
                "正在等待 Android 裝置下載，請保持此視窗開啟。",
                "Waiting for the Android device. Keep this window open."));
    }

    private void SetTransferStatus(bool completed, string text)
    {
        Brush brush = completed
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("MutedTextBrush");
        TransferStatusDot.Fill = brush;
        TransferStatusText.Foreground = brush;
        TransferStatusText.Text = text;
    }

    private void CopyLinkButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_downloadUri != null)
        {
            Clipboard.SetText(_downloadUri.AbsoluteUri);
        }
    }

    private void CloseButton_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }

    private void Window_Closed(
        object? sender,
        EventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        _downloadServer.DownloadCompleted -=
            DownloadServer_DownloadCompleted;
        _downloadServer.Dispose();
    }

    private void DownloadServer_DownloadCompleted()
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            SetTransferStatus(
                completed: true,
                LocalizationManager.Text(
                    "APK 已傳送，請在 Android 裝置開啟並安裝。",
                    "APK sent. Open it on the Android device to install."));
        });
    }

    private static BitmapImage CreateQrCode(Uri uri)
    {
        using QRCodeData data =
            QRCodeGenerator.GenerateQrCode(
                uri.AbsoluteUri,
                QRCodeGenerator.ECCLevel.Q);
        using var renderer = new PngByteQRCode(data);
        byte[] png = renderer.GetGraphic(12);
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
