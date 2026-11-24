namespace ScreenBridge.App;

/// <summary>
/// Sending the packaged Android app to devices that are behind, started
/// from the status pill rather than from the middle of starting a stream.
/// </summary>
public partial class MainWindow
{
    private async void DeviceStatus_Click(
        object sender,
        RoutedEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Handled = true;
        if (_busy)
        {
            return;
        }
        AdbDeviceInfo[] stale = _adbDevices
            .Where(device => device.RequiresUpdate)
            .ToArray();
        if (stale.Length == 0)
        {
            return;
        }

        _busy = true;
        UpdateActionStates();
        try
        {
            foreach (AdbDeviceInfo device in stale)
            {
                await PushUpdateAsync(device);
            }
        }
        finally
        {
            _busy = false;
            UpdateActionStates();
            UpdateDeviceStatus();
        }
    }

    /// <summary>
    /// Sends the packaged APK to one device over its authenticated Wi-Fi
    /// connection. A device this app has never paired with has no key to
    /// send it under, so that one gets the download window instead.
    /// </summary>
    private async Task PushUpdateAsync(AdbDeviceInfo device)
    {
        TrustedAndroidDevice? trusted =
            _pairingStore.Find(device.Serial)
            ?? (device.Serial.StartsWith(
                    "network:",
                    StringComparison.OrdinalIgnoreCase)
                ? _pairingStore.FindByDeviceId(
                    device.Serial["network:".Length..])
                : null);
        if (!device.SupportsNetworkUpdate || trusted == null)
        {
            OfferDownload(device);
            return;
        }

        SetStreamStatus(
            StreamStatusKind.Busy,
            LocalizationManager.Text(
                $"正在傳送更新至「{device.Model}」…",
                $"Sending the update to “{device.Model}”…"));
        var service = new NetworkUpdateService(
            device.NetworkAddress,
            device.NetworkPort);
        try
        {
            await service.SendAsync(
                _pairingStore.HostId,
                trusted.PairingToken,
                ToolLocator.FindAndroidApk(),
                device.TakesUpdateLink,
                CancellationToken.None);
        }
        catch (AndroidAlreadyCurrentException)
        {
            // The device knows better than discovery does. Remember that so
            // the prompt stops coming back.
            MarkDeviceCurrent(device);
            SetStreamStatus(
                StreamStatusKind.Idle,
                LocalizationManager.Text(
                    $"「{device.Model}」已是最新版本",
                    $"“{device.Model}” is already up to date"));
            return;
        }
        catch (Exception error) when (
            error is InvalidOperationException
                or InvalidDataException
                or IOException
                or TimeoutException
                or UnauthorizedAccessException)
        {
            DiagnosticLog.Warning(
                "AndroidUpdatePushFailed",
                $"The Wi-Fi update for '{device.Model}' failed: "
                    + error.Message,
                CreateNetworkUpdateLogContext(device));
            SetStreamStatus(StreamStatusKind.Error, error.Message);
            OfferDownload(device);
            return;
        }

        InvalidateNetworkDevice(device);
        SetStreamStatus(
            StreamStatusKind.Idle,
            LocalizationManager.Text(
                $"更新已送至「{device.Model}」，請在裝置上確認安裝",
                $"Update sent to “{device.Model}”; confirm it on the device"));
    }

    private void OfferDownload(AdbDeviceInfo device)
    {
        if (MessageBox.Show(
                this,
                LocalizationManager.Text(
                    $"無法透過 Wi-Fi 更新「{device.Model}」。"
                        + Environment.NewLine
                        + "是否開啟 QR 下載視窗改用手動安裝？",
                    $"“{device.Model}” cannot be updated over Wi-Fi."
                        + Environment.NewLine
                        + "Open the QR download window to install it by "
                        + "hand?"),
                LocalizationManager.Text(
                    "更新 Android ScreenBridge",
                    "Update Android ScreenBridge"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                affirmativeLabel: LocalizationManager.Text("開啟下載", "Open download"),
                negativeLabel: LocalizationManager.Text("取消", "Cancel")) != MessageBoxResult.Yes)
        {
            return;
        }
        var download = new AndroidAppDownloadDialog(
            ToolLocator.FindAndroidApk())
        {
            Owner = this,
        };
        ModalBlur.ShowDialog(download, RootLayout);
    }
}
