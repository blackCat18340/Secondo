using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ScreenBridge.App;
using ScreenBridge.Host.SmartHome;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    private static void RenderConnectionUi(string output)
    {
        Directory.CreateDirectory(output);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        SmartHome.SeedForPreview([SmartHomeFixtures.SwitchBot("Color Bulb"),
            SmartHomeFixtures.SwitchBot("Plug Mini (US)"), SmartHomeFixtures.SwitchBot("Meter")]);
        int checks = 0;
        foreach (int width in new[] { 640, 700 })
        {
            var setup = new SmartHomeSetupWindow { Width = width, ShowInTaskbar = false,
                ShowActivated = false, Left = -4000, Top = -4000 };
            setup.Show(); Pump();
            if (setup.WindowStyle != WindowStyle.None) throw new InvalidOperationException("Smart home still uses native chrome.");
            if (!((Button)setup.FindName("CloseButton")).IsVisible) throw new InvalidOperationException("Close is not visible.");
            CheckConnectionLabels(setup);
            SaveAuditBitmap(Path.Combine(output, $"smart-home-{width}.png"),
                CaptureAuditElement(setup, (int)Math.Ceiling(setup.ActualWidth), (int)Math.Ceiling(setup.ActualHeight)));
            checks += 3; setup.Close();
        }

        var editor = new VirtualDeckEditor(Layout(), "Preview", 2400, 1080)
            { Width = 1120, Height = 700, ShowInTaskbar = false, ShowActivated = false, Left = -4000, Top = -4000 };
        editor.Show(); Pump();
        ((TabControl)editor.FindName("WorkspaceTabs")).SelectedIndex = 1; Pump();
        var state = typeof(VirtualDeckEditor).GetMethod("SetSpotifyConnectionState", flags)!;
        var spotify = (StackPanel)editor.FindName("SpotifyLibraryGroup");
        ((Panel)spotify.Parent).Children.Remove(spotify);
        var frame = new Border { Padding = new Thickness(8), Background = (Brush)editor.FindResource("PanelBrush"), Child = spotify };
        var host = new Window { Width = 240, SizeToContent = SizeToContent.Height, Content = frame,
            Resources = editor.Resources, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, Left = -4000, Top = -4000 };
        host.Show(); Pump();
        foreach (var entry in new[] { ("disconnected", false, false, false), ("connected", true, false, false),
            ("reconnect", true, true, false), ("authorizing", false, false, true) })
        {
            state.Invoke(editor, [entry.Item2, entry.Item3, entry.Item4]);
            Pump(); host.UpdateLayout();
            CheckConnectionLabels(frame);
            var button = (Button)editor.FindName("SpotifyLibraryConnectButton");
            if (button.IsEnabled == entry.Item4) throw new InvalidOperationException("Spotify authorizing state is interactive.");
            SaveAuditBitmap(Path.Combine(output, $"spotify-{entry.Item1}.png"),
                CaptureAuditElement(frame, (int)Math.Ceiling(frame.ActualWidth), (int)Math.Ceiling(frame.ActualHeight)));
            checks += 2;
        }
        frame.Child = null; host.Close();

        var smartHome = (StackPanel)editor.FindName("SmartHomeLibraryGroup");
        ((Panel)smartHome.Parent).Children.Remove(smartHome);
        frame = new Border { Padding = new Thickness(8), Background = (Brush)editor.FindResource("PanelBrush"), Child = smartHome };
        host = new Window { Width = 240, SizeToContent = SizeToContent.Height, Content = frame,
            Resources = editor.Resources, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, Left = -4000, Top = -4000 };
        host.Show(); Pump();
        foreach (bool busy in new[] { false, true })
        {
            typeof(VirtualDeckEditor).GetField("_smartHomeScanning", flags)!.SetValue(editor, busy);
            typeof(VirtualDeckEditor).GetMethod("RefreshSmartHomeLabels", flags)!.Invoke(editor, null);
            Pump(); host.UpdateLayout();
            CheckConnectionLabels(frame);
            if (((Button)editor.FindName("SmartHomeScanButton")).IsEnabled == busy
                || ((Button)editor.FindName("SmartHomeAccountButton")).IsEnabled == busy)
                throw new InvalidOperationException("Smart home actions must disable during a scan.");
            SaveAuditBitmap(Path.Combine(output, busy ? "devices-scanning.png" : "devices.png"),
                CaptureAuditElement(frame, (int)Math.Ceiling(frame.ActualWidth), (int)Math.Ceiling(frame.ActualHeight)));
            checks += 2;
        }
        frame.Child = null; host.Close(); editor.Close();
        File.WriteAllText(Path.Combine(output, "result.txt"), $"PASS: {checks} connection-state/chrome checks; 8 actual window/group renders.\n");
    }

    private static void CheckConnectionLabels(DependencyObject root)
    {
        foreach (TextBlock text in AuditChildren(root).OfType<TextBlock>().Where(t => t.IsVisible
            && t.Text.Length > 0 && t.TextWrapping == TextWrapping.NoWrap))
        {
            var measured = new FormattedText(text.Text, CultureInfo.CurrentCulture, text.FlowDirection,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
                text.FontSize, Brushes.White, 1);
            if (measured.Width > text.ActualWidth + 2)
                throw new InvalidOperationException($"Clipped label: {text.Text} ({measured.Width:0.0} > {text.ActualWidth:0.0}).");
        }
    }
}
