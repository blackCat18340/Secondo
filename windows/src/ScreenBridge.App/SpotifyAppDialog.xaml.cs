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

    private void CancelButton_Click(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        Close();
    }
}
