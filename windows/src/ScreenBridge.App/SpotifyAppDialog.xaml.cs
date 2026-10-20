using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using ScreenBridge.Host.Input;

namespace ScreenBridge.App;

/// <summary>
/// Walks someone through registering their own Spotify application, which is
/// what the connect flow needs before it can open the consent page.
/// </summary>
public partial class SpotifyAppDialog : Window
{
    /// <summary>
    /// Returns the user's application Client ID, or null when cancelled.
    /// </summary>
    /// <remarks>
    /// Shown every time, not only on a first connect, because this is also
    /// the screen for changing the user's application. When an ID is already
    /// stored the Connect button is the default,
    /// so carrying on is one keystroke.
    /// </remarks>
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
        // The pairing card gets its wording here and nowhere else, so until
        // it was pressed the button it describes had no caption at all.
        ShowPairingState();
        Loaded += (_, _) =>
        {
            if (SetupExpander.IsExpanded) DashboardButton.Focus();
            else ClientIdTextBox.Focus();
        };
    }

    /// <summary>
    /// The user's Client ID, or null when the dialog was cancelled.
    /// </summary>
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
            // Another process is holding the clipboard. Selecting the text
            // leaves Ctrl+C working, which is what they were going to do.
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

    /// <summary>
    /// The pairing that reads the playlists Spotify's Web API refuses.
    /// </summary>
    /// <remarks>
    /// A device code, so there is no port to keep free and no browser
    /// redirect to register: Spotify shows a six-character code, the person
    /// types it on Spotify's own site, and this waits. It is a second login
    /// in its own credential -- changing the application above does not
    /// disturb it, and removing it leaves the deck working on the Web API
    /// alone.
    /// </remarks>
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

    /// <summary>
    /// Where the card stands, said in the card it already has: a word beside
    /// the heading, or the code to type and what to do with it.
    /// </summary>
    /// <remarks>
    /// Waiting used to add a third line of its own under the wording, with
    /// the code at the far left and the button it belonged to up on the
    /// right. The card says one thing at a time, so the line that explains
    /// why anybody would pair gives way to the one instruction that matters
    /// while it is happening, and the card keeps its height throughout.
    /// </remarks>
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
            // The button is what stops the waiting, so it says so.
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
