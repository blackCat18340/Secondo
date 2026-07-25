using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ScreenBridge.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        // WPF's D3D9 composition thread can crash while tearing down a
        // hardware render target immediately after Windows changes the
        // monitor topology.  Keep only this lightweight controller window
        // on software rendering.  Screen capture and encoding run in the
        // separate ScreenBridge.Host process and remain GPU accelerated.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(eventArgs);
        DispatcherUnhandledException += App_DispatcherUnhandledException;

        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show(
                error.ToString(),
                "ScreenBridge 啟動失敗",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    private static void App_DispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        _ = sender;
        MessageBox.Show(
            eventArgs.Exception.ToString(),
            "ScreenBridge 發生錯誤",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        eventArgs.Handled = true;
    }
}
