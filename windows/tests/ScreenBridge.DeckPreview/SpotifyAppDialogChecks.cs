using System;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using ScreenBridge.App;
using ScreenBridge.Host.Input;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static SpotifyAppDialog CreateSpotifyAppPreview(string scenario)
    {
        // The pairing card reads a credential this machine may or may not
        // have, so both faces of it are rendered against a credential of
        // this preview's own rather than against whoever is logged in.
        if (scenario is "spotify-app-unpaired" or "spotify-app-paired" or "spotify-app-pairing")
        {
            SpotifyClient.ProtocolCredential = "ScreenBridge/Preview/" + Guid.NewGuid().ToString("N");
            if (scenario == "spotify-app-paired")
                SpotifyClient.SaveProtocolPairing(new SpotifyClient.ProtocolPairing
                {
                    AccessToken = "preview",
                    RefreshToken = "preview",
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
                });
        }
        var dialog = new SpotifyAppDialog(scenario is "spotify-app-filled"
            or "spotify-app-unpaired" or "spotify-app-paired" or "spotify-app-pairing"
            ? "0123456789abcdef0123456789abcdef" : string.Empty);
        if (scenario == "spotify-app-paired")
            dialog.Closed += (_, _) => SpotifyClient.ForgetProtocolPairing();
        // The waiting face: the code to type, and no settled dot yet.
        if (scenario == "spotify-app-pairing")
        {
            typeof(SpotifyAppDialog).GetMethod("ShowPairStatus",
                BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dialog, ["SpotifyApp.PairWaiting", false, "BZQK4T"]);
            ((Button)dialog.FindName("PairButton")).SetResourceReference(
                ContentControl.ContentProperty, "Common.Cancel");
        }
        if (scenario == "spotify-app-error")
        {
            ((TextBox)dialog.FindName("ClientIdTextBox")).Text = "invalid";
            typeof(SpotifyAppDialog).GetMethod("ClientIdTextBox_LostKeyboardFocus",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog,
                new object?[] { dialog.FindName("ClientIdTextBox"), null });
        }
        if (scenario == "spotify-app-small") dialog.MaxHeight = 420;
        return dialog;
    }

    private static void SpotifyAppDialogChecks()
    {
        int checks = 0;
        void Require(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            checks++;
        }
        const string valid = "0123456789abcdef0123456789abcdef";
        foreach (string current in new[] { string.Empty, "invalid", "ea6eb84206944ea4b50ba0a1e18e7ed7", valid })
        {
            var dialog = new SpotifyAppDialog(current);
            try
            {
                var input = (TextBox)dialog.FindName("ClientIdTextBox");
                var connect = (Button)dialog.FindName("ConnectButton");
                var hint = (TextBlock)dialog.FindName("ClientIdHint");
                var setup = (Expander)dialog.FindName("SetupExpander");
                var redirect = (TextBox)dialog.FindName("RedirectTextBox");
                var content = (FrameworkElement)dialog.Content;
                void Layout(double height = double.PositiveInfinity)
                {
                    content.Measure(new Size(dialog.Width, height));
                    content.Arrange(new Rect(new Point(), content.DesiredSize));
                    content.UpdateLayout();
                }
                Require(dialog.FindName("BuiltInButton") == null, "A shared-app option is still present.");
                Require(dialog.FindName("CancelButton") is Button, "Cancel is missing.");
                Require(input.Text == (current == valid ? valid : string.Empty), "Legacy or malformed IDs are prefilled.");
                Require(connect.IsEnabled == (current == valid), "Initial connection validation is wrong.");
                Require(AutomationProperties.GetLabeledBy(input) != null, "Client ID has no accessible label.");
                Require(setup.IsExpanded == (current != valid), "First-time setup is hidden or returning users cannot skip it.");
                Require(redirect.IsReadOnly && redirect.Text == "http://127.0.0.1:28187/spotify/",
                    "The redirect address is editable or incorrect.");
                Require((string?)((Button)dialog.FindName("PairButton")).Content
                    == (string)Application.Current.FindResource(
                        ScreenBridge.Host.Input.SpotifyClient.ProtocolPaired
                            ? "SpotifyApp.Unpair" : "SpotifyApp.Pair"),
                    "The pairing button opens without its caption.");
                Layout();
                var toggle = (ToggleButton)setup.Template.FindName("SetupToggle", setup);
                var setupBody = (ContentPresenter)setup.Template.FindName("SetupBody", setup);
                Require(AutomationProperties.GetName(toggle) == (string)Application.Current.FindResource("SpotifyApp.Setup"),
                    "The setup toggle is not labelled in the current language.");
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                Layout();
                Require(!setup.IsExpanded && setupBody.Visibility == Visibility.Collapsed,
                    "Collapsing setup does not hide the guide.");
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                Layout();
                Require(setup.IsExpanded && setupBody.Visibility == Visibility.Visible,
                    "Expanding setup does not reveal the guide.");

                input.Text = "invalid";
                Require(!connect.IsEnabled, "Malformed Client ID enabled Connect.");
                typeof(SpotifyAppDialog).GetMethod("ClientIdTextBox_LostKeyboardFocus",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog,
                    new object?[] { input, null });
                Require(hint.Text == (string)Application.Current.FindResource("SpotifyApp.InvalidClientId"),
                    "The validation hint is missing or not translated.");
                Require(hint.Foreground == Application.Current.FindResource("DangerBrush")
                    && input.BorderBrush == Application.Current.FindResource("DangerBrush"),
                    "Invalid input has no clear error styling.");
                input.Text = " " + valid + " ";
                Require(connect.IsEnabled, "Trimmed personal Client ID cannot connect.");
                Require(hint.Text == (string)Application.Current.FindResource("SpotifyApp.Step3Hint"),
                    "Correcting the ID leaves a stale validation error.");
                Require(hint.Foreground == Application.Current.FindResource("MutedTextBrush")
                    && input.BorderBrush == Application.Current.FindResource("BorderBrush"),
                    "Correcting input leaves stale error colours.");
                input.Text = "ea6eb84206944ea4b50ba0a1e18e7ed7";
                Require(!connect.IsEnabled, "The retired shared ID is still accepted.");

                Layout(380);
                var viewport = (ScrollViewer)dialog.FindName("BodyScrollViewer");
                Point buttonPosition = connect.TranslatePoint(new Point(), content);
                Require(buttonPosition.Y + connect.ActualHeight <= content.ActualHeight,
                    "The connection button is clipped on a small display.");
                Require(viewport.ScrollableHeight > 0,
                    "A constrained display cannot scroll the setup instructions.");

                using var source = new HwndSource(new HwndSourceParameters("Spotify dialog keyboard check")
                {
                    Width = 1, Height = 1, WindowStyle = 0,
                });
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                typeof(SpotifyAppDialog).GetMethod("Window_PreviewKeyDown",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, new object[] { dialog, escape });
                Require(escape.Handled && dialog.ClientId == null, "Escape does not cancel the dialog.");
            }
            finally { dialog.Close(); }
        }
        Console.WriteLine($"PASS {checks} Spotify application dialog checks ({LocalizationManager.CurrentLanguage}).");
    }
}
