using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows.Threading;

namespace ScreenBridge.App;

// A separate WebView lifetime per HTML plugin, with no ScreenBridge main
// window, account services, singleton activation or dependency on an HTTP ACL.
internal static class StreamDeckHtmlPluginHost
{
    internal static bool IsWorker(IReadOnlyList<string> args) => args.Count > 0 && args[0] == "--stream-deck-plugin";

    internal static void Start(System.Windows.Application application, string[] args)
    {
        if (args.Length != 7 || !int.TryParse(args[2], out int port) || port is < 1 or > 65535
            || !VirtualDeckPluginManifest.ValidId(args[3]) || !int.TryParse(args[6], out int parentId)
            || !Path.IsPathFullyQualified(args[1]) || !File.Exists(args[1])
            || !Path.GetExtension(args[1]).Equals(".html", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(args[5]))
        { application.Shutdown(2); return; }
        Process parent;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { application.Shutdown(2); return; }
        var browser = new WebView2();
        var window = new Window
        {
            Title = "ScreenBridge HTML plugin host", Content = browser,
            Width = 320, Height = 240, Left = -32000, Top = -32000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
        };
        application.MainWindow = window;
        var parentWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        parentWatch.Tick += (_, _) => { if (parent.HasExited) window.Close(); };
        window.Closed += (_, _) => { parentWatch.Stop(); parent.Dispose(); browser.Dispose(); };
        window.Loaded += async (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(args[5]);
                var options = new CoreWebView2EnvironmentOptions("--disable-background-timer-throttling --disable-renderer-backgrounding");
                var environment = await CoreWebView2Environment.CreateAsync(null, args[5], options);
                await browser.EnsureCoreWebView2Async(environment);
                browser.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
                browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
                browser.CoreWebView2.NewWindowRequested += (_, request) => request.Handled = true;
                browser.CoreWebView2.ProcessFailed += (_, _) => application.Shutdown(3);
                bool connected = false;
                ulong? navigationId = null;
                browser.CoreWebView2.NavigationStarting += (_, navigation) =>
                {
                    if (connected && !navigation.Uri.Equals(new Uri(args[1]).AbsoluteUri, StringComparison.OrdinalIgnoreCase)) navigation.Cancel = true;
                    else navigationId = navigation.NavigationId;
                };
                browser.CoreWebView2.NavigationCompleted += async (_, navigation) =>
                {
                    if (navigationId != navigation.NavigationId) return;
                    if (!navigation.IsSuccess) { application.Shutdown(3); return; }
                    try
                    {
                        await StreamDeckHtmlBootstrap.ConnectAsync(browser, args[2], args[3], "registerPlugin", args[4]);
                        connected = true;
                    }
                    catch (Exception error) when (error is InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
                    {
                        try { await File.WriteAllTextAsync(Path.Combine(args[5], "host-error.txt"), error.ToString()); }
                        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
                        application.Shutdown(3);
                    }
                };
                browser.Source = new Uri(args[1]);
                parentWatch.Start();
            }
            catch (Exception error)
            {
                try { await File.WriteAllTextAsync(Path.Combine(args[5], "host-error.txt"), error.ToString()); }
                catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
                application.Shutdown(3);
            }
        };
        window.Show();
    }
}
