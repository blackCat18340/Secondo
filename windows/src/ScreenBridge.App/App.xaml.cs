using System.Windows.Interop;
using System.Windows.Threading;

namespace ScreenBridge.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceName =
        @"Local\ScreenBridge.App.SingleInstance";
    private const string ActivationEventName =
        @"Local\ScreenBridge.App.Activate";
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activationEvent;
    private RegisteredWaitHandle? _activationRegistration;
    private bool _pluginWorker;

    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        if (StreamDeckHtmlPluginHost.IsWorker(eventArgs.Args))
        {
            _pluginWorker = true;
            base.OnStartup(eventArgs);
            StreamDeckHtmlPluginHost.Start(this, eventArgs.Args);
            return;
        }
        ApplicationPreferences preferences =
            new ApplicationSettingsStore().Load();
        DiagnosticLog.Initialize("App", DiagnosticLogLevel.Debug);
        DiagnosticLog.Info(
            "ApplicationStarting",
            $"ScreenBridge is starting on {Environment.OSVersion.VersionString}.");
        LocalizationManager.Apply(preferences.Language);
        ScreenBridge.Host.Input.SpotifyBroker.Enable();
        // WPF's D3D9 composition thread can crash while tearing down a
        // hardware render target immediately after Windows changes the
        // monitor topology.  Keep only this lightweight controller window
        // on software rendering.  Screen capture and encoding run in the
        // separate ScreenBridge.Host process and remain GPU accelerated.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(eventArgs);

        _singleInstanceMutex = new Mutex(
            initiallyOwned: false,
            SingleInstanceName,
            out bool isPrimaryInstance);
        if (!isPrimaryInstance)
        {
            DiagnosticLog.Info(
                "SecondaryLaunch",
                "An existing ScreenBridge instance was activated.");
            SignalPrimaryInstance();
            Shutdown();
            return;
        }

        _activationEvent = new EventWaitHandle(
            initialState: false,
            EventResetMode.AutoReset,
            ActivationEventName);
        DispatcherUnhandledException += App_DispatcherUnhandledException;

        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            _activationRegistration =
                ThreadPool.RegisterWaitForSingleObject(
                    _activationEvent,
                    ActivationEventSignaled,
                    null,
                    Timeout.Infinite,
                    executeOnlyOnce: false);
        }
        catch (Exception error)
        {
            DiagnosticLog.Error(
                "ApplicationStartupFailed",
                "ScreenBridge failed to start.",
                error);
            MessageBox.Show(
                error.ToString(),
                LocalizationManager.Text(
                    "ScreenBridge 啟動失敗",
                    "ScreenBridge failed to start"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs eventArgs)
    {
        if (_pluginWorker) { base.OnExit(eventArgs); return; }
        ScreenBridge.Host.Input.SpotifyBroker.Stop();
        DiagnosticLog.Info(
            "ApplicationExiting",
            $"ScreenBridge is exiting with code {eventArgs.ApplicationExitCode}.");
        _activationRegistration?.Unregister(null);
        _activationRegistration = null;
        _activationEvent?.Dispose();
        _activationEvent = null;
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        DiagnosticLog.ShutdownAsync().GetAwaiter().GetResult();
        base.OnExit(eventArgs);
    }

    private static void SignalPrimaryInstance()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                using EventWaitHandle activationEvent =
                    EventWaitHandle.OpenExisting(ActivationEventName);
                activationEvent.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    private void ActivationEventSignaled(
        object? state,
        bool timedOut)
    {
        _ = state;
        if (timedOut || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (MainWindow is ScreenBridge.App.MainWindow window)
                {
                    window.ActivateFromExternalLaunch();
                }
            }));
    }

    private static void App_DispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        _ = sender;
        DiagnosticLog.Error(
            "UnhandledUiException",
            "An unhandled UI exception was caught.",
            eventArgs.Exception);
        MessageBox.Show(
            eventArgs.Exception.ToString(),
            LocalizationManager.Text(
                "ScreenBridge 發生錯誤",
                "ScreenBridge error"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        eventArgs.Handled = true;
    }
}
