using ScreenBridge.Audio;
using System.IO;
using System.Windows.Threading;

namespace ScreenBridge.App;

public partial class VirtualDeckEditor
{
    private bool _loadingDeckAudioDevices;
    private int _deckAudioRevision;
    private CancellationTokenSource? _masterVolumeChange;
    internal Func<int, CancellationToken, Task> SoundboardMasterVolumeWriter { get; set; } = SoundboardAudio.SetMasterVolumeAsync;

    private async Task RefreshDeckAudioAsync()
    {
        if (DeckAudioMicrophoneComboBox == null) return;
        _loadingDeckAudioDevices = true;
        SoundboardDeviceSettings settings = SoundboardDeviceStore.Load();
        var choices = new List<AudioEndpointChoice>
        {
            new("", LocalizationManager.Text("Windows 預設麥克風", "Windows default microphone")),
        };
        try
        {
            choices.AddRange(SoundboardAudio.RecordingDevices()
                .Select(device => new AudioEndpointChoice(device.Id, device.Name)));
            // A microphone that is configured but unplugged still has to show,
            // or the picker silently forgets the choice it is displaying.
            if (settings.MicrophoneDeviceId.Length != 0
                && !choices.Any(choice => choice.Id == settings.MicrophoneDeviceId))
            {
                choices.Add(new(settings.MicrophoneDeviceId,
                    LocalizationManager.Text("原麥克風未連接", "Original microphone disconnected")));
            }
            DeckAudioMicrophoneComboBox.ItemsSource = choices;
            DeckAudioMicrophoneComboBox.SelectedValue = settings.MicrophoneDeviceId;
            DeckAudioMasterVolumeSlider.Value = settings.MasterVolume;
            RefreshMasterVolumeText();
        }
        finally
        {
            _ = Dispatcher.BeginInvoke(
                new Action(() => _loadingDeckAudioDevices = false), DispatcherPriority.Background);
        }
        await UpdateDeckAudioStatusAsync();
    }

    private async Task UpdateDeckAudioStatusAsync()
    {
        // Every answer carries the revision it was asked under, so a slow
        // reply cannot overwrite the result of a later choice.
        int revision = ++_deckAudioRevision;
        ShowDeckAudioStatus(LocalizationManager.Text("檢查中…", "Checking…"));
        try
        {
            ApoAudioStatus status = await SoundboardAudio.MicrophoneStatusAsync();
            if (revision != _deckAudioRevision) return;
            if (status.Available && status.Attached)
                ShowDeckAudioStatus(LocalizationManager.Text("已就緒", "Ready"), details: status.EndpointName);
            else
                ShowDeckAudioStatus(LocalizationManager.Text("未就緒", "Unavailable"),
                    LocalizationManager.Text("請連接麥克風，或使用安裝程式修復。", "Connect your microphone or repair ScreenBridge."), status.Error);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or OperationCanceledException or UnauthorizedAccessException)
        {
            if (revision != _deckAudioRevision) return;
            ShowDeckAudioStatus(LocalizationManager.Text("未啟動", "Not running"),
                LocalizationManager.Text("請使用安裝程式修復音效服務。", "Repair ScreenBridge to start the audio service."), error.Message);
        }
    }

    private async void DeckAudioMicrophone_SelectionChanged(
        object sender, System.Windows.Controls.SelectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_loadingDeckAudioDevices || DeckAudioMicrophoneComboBox.SelectedValue is not string id) return;
        int revision = ++_deckAudioRevision;
        ShowDeckAudioStatus(LocalizationManager.Text("設定中…", "Applying…"));
        try
        {
            ApoAudioStatus status = await SoundboardAudio.ConfigureMicrophoneAsync(id);
            if (!status.Available || !status.Attached) throw new InvalidOperationException(status.Error);
            // Saved only once the effect is actually attached, so a stored
            // choice always names a microphone the soundboard can reach.
            SoundboardDeviceSettings settings = SoundboardDeviceStore.Load();
            settings.MicrophoneDeviceId = id;
            SoundboardDeviceStore.Save(settings);
            if (revision == _deckAudioRevision) await UpdateDeckAudioStatusAsync();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException
            or OperationCanceledException or UnauthorizedAccessException)
        {
            if (revision != _deckAudioRevision) return;
            ShowDeckAudioStatus(LocalizationManager.Text("設定失敗", "Could not apply"),
                LocalizationManager.Text("請重新連接麥克風後再試一次。", "Reconnect your microphone and try again."), error.Message);
        }
    }

    private void ShowDeckAudioStatus(string status, string? hint = null, string? details = null)
    {
        DeckAudioStatusText.Text = status;
        DeckAudioStatusText.ToolTip = details;
        if (hint is null) DeckAudioHintText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Audio.OriginalMicrophoneHint");
        else DeckAudioHintText.Text = hint;
    }

    private async void RefreshDeckAudio_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        await RefreshDeckAudioAsync();
    }

    private void RefreshMasterVolumeText()
    {
        if (DeckAudioMasterVolumeText is not null && DeckAudioMasterVolumeSlider is not null)
            DeckAudioMasterVolumeText.Text = DeckAudioMasterVolumeSlider.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void DeckAudioMasterVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        RefreshMasterVolumeText();
        if (_loadingDeckAudioDevices || !IsLoaded) return;
        _masterVolumeChange?.Cancel();
        var change = new CancellationTokenSource();
        _masterVolumeChange = change;
        _ = ApplyMasterVolumeAsync((int)Math.Round(args.NewValue), change);
    }

    private async Task ApplyMasterVolumeAsync(int percent, CancellationTokenSource change)
    {
        try
        {
            await Task.Delay(60, change.Token);
            await SoundboardMasterVolumeWriter(percent, change.Token);
            if (ReferenceEquals(_masterVolumeChange, change) && IsLoaded
                && DeckAudioStatusText.Text == LocalizationManager.Text("未就緒", "Unavailable"))
                await UpdateDeckAudioStatusAsync();
        }
        catch (OperationCanceledException) when (change.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (ReferenceEquals(_masterVolumeChange, change) && IsLoaded)
                ShowDeckAudioStatus(LocalizationManager.Text("未就緒", "Unavailable"),
                    LocalizationManager.Text("無法套用總音量，請重試或修復音效服務。", "Could not apply volume. Retry or repair ScreenBridge."), error.Message);
        }
        finally
        {
            if (ReferenceEquals(_masterVolumeChange, change)) _masterVolumeChange = null;
            change.Dispose();
        }
    }

    private void CommitMasterVolume()
    {
        if (double.TryParse(DeckAudioMasterVolumeText.Text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double value) && double.IsFinite(value))
            DeckAudioMasterVolumeSlider.Value = Math.Clamp(Math.Round(value), 0, 100);
        RefreshMasterVolumeText();
    }

    private void DeckAudioMasterVolumeText_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs args) => CommitMasterVolume();

    private void DeckAudioMasterVolumeText_PreviewKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) CommitMasterVolume();
        else if (args.Key == Key.Escape) RefreshMasterVolumeText();
        else return;
        args.Handled = true;
    }
}
