using Secondo.Host.Input;

namespace Secondo.App;

public partial class SpotifyAppDialog : Window
{
    internal static string? Choose(Window owner)
    {
        var dialog = new SpotifyAppDialog(SpotifyStore.Load().ClientId) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.ClientId : null;
    }

    internal SpotifyAppDialog(string current)
    {
        InitializeComponent();
        RedirectTextBox.Text = SpotifyClient.RedirectUri;
        ClientIdTextBox.Text = SpotifyClient.IsUserClientId(current) ? current.Trim() : string.Empty;
        ClientIdTextBox.CaretIndex = ClientIdTextBox.Text.Length;
        SetupExpander.IsExpanded = ClientIdTextBox.Text.Length == 0;
        UpdateConnectButton();
        ShowPairingState();
        Loaded += (_, _) =>
        {
            if (SetupExpander.IsExpanded) DashboardButton.Focus();
            else ClientIdTextBox.Focus();
        };
    }

    internal string? ClientId { get; private set; }

    private void UpdateConnectButton() =>
        ConnectButton.IsEnabled = SpotifyClient.IsUserClientId(ClientIdTextBox.Text);

    private void ClientIdTextBox_TextChanged(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        UpdateConnectButton();
        ClientIdHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "SpotifyApp.Step3Hint");
        ClientIdHint.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MutedTextBrush");
        ClientIdTextBox.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "BorderBrush");
    }

    private void ClientIdTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (ClientIdTextBox.Text.Trim().Length > 0 && !SpotifyClient.IsUserClientId(ClientIdTextBox.Text))
        {
            ClientIdHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "SpotifyApp.InvalidClientId");
            ClientIdHint.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "DangerBrush");
            ClientIdTextBox.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "DangerBrush");
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.Key == Key.Escape)
        {
            eventArgs.Handled = true;
            Close();
        }
    }

    private void DashboardButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            using Process? browser = Process.Start(new ProcessStartInfo
            {
                FileName = SpotifyClient.DashboardUrl,
                UseShellExecute = true,
            });
            _ = browser;
        }
        catch (Exception error) when (
            error is System.ComponentModel.Win32Exception
                or InvalidOperationException
                or System.IO.FileNotFoundException)
        {
            DashboardStatusText.Text = SpotifyClient.DashboardUrl;
            DashboardStatusText.Visibility = Visibility.Visible;
        }
    }

    private void CopyRedirectButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        try
        {
            Clipboard.SetText(SpotifyClient.RedirectUri);
            CopyRedirectButton.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty, "SpotifyApp.Copied");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            RedirectTextBox.Focus();
            RedirectTextBox.SelectAll();
        }
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        string id = ClientIdTextBox.Text.Trim();
        if (!SpotifyClient.IsUserClientId(id))
        {
            return;
        }
        ClientId = id;
        DialogResult = true;
    }

    private CancellationTokenSource? _pairing;

    private void ShowPairingState()
    {
        bool paired = SpotifyClient.ProtocolPaired;
        PairButton.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,
            paired ? "SpotifyApp.Unpair" : "SpotifyApp.Pair");
        if (!paired)
        {
            ShowPairStatus(null);
            return;
        }
        bool ready = SpotifyClient.ProtocolHelperPath() != null;
        ShowPairStatus(ready ? "SpotifyApp.PairDone" : "SpotifyApp.PairNoHelper", settled: ready);
    }

    private void ShowPairStatus(string? message, bool settled = false, string code = "")
    {
        bool waiting = code.Length > 0;
        PairCodeText.Text = code;
        PairCodeChip.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        PairDot.Visibility = settled ? Visibility.Visible : Visibility.Collapsed;
        PairStateText.Visibility = !waiting && message != null ? Visibility.Visible : Visibility.Collapsed;
        PairWhyText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
            waiting ? "SpotifyApp.PairWaiting" : "SpotifyApp.FullWhy");
        if (waiting || message == null) return;
        PairStateText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, message);
        PairStateText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            message == "SpotifyApp.PairFailed" ? "DangerBrush" : "MutedTextBrush");
    }

    private async void PairButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        if (_pairing != null) { _pairing.Cancel(); _pairing = null; ShowPairingState(); return; }
        if (SpotifyClient.ProtocolPaired)
        {
            SpotifyClient.ForgetProtocolPairing();
            ShowPairingState();
            return;
        }
        _pairing = new CancellationTokenSource();
        CancellationToken waiting = _pairing.Token;
        PairButton.IsEnabled = false;
        try
        {
            var started = await SpotifyClient.BeginProtocolPairingAsync(waiting);
            if (started is not var (code, url, device))
            {
                ShowPairStatus("SpotifyApp.PairFailed");
                return;
            }
            ShowPairStatus("SpotifyApp.PairWaiting", code: code);
            PairButton.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,
                "Common.Cancel");
            PairButton.IsEnabled = true;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { }
            bool done = await SpotifyClient.CompleteProtocolPairingAsync(device, waiting);
            if (waiting.IsCancellationRequested) return;
            if (!done)
            {
                ShowPairStatus("SpotifyApp.PairFailed");
                return;
            }
            _pairing = null;
            ShowPairingState();
        }
        finally
        {
            PairButton.IsEnabled = true;
            if (_pairing == null) ShowPairingState();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }
}
