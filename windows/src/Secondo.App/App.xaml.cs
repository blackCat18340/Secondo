using System.Windows.Interop;
using System.Windows.Threading;

namespace Secondo.App;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceName =
        @"Local\Secondo.App.SingleInstance";
    private const string ActivationEventName =
        @"Local\Secondo.App.Activate";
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
        string migrated = LegacyDataMigration.Run();
        ApplicationPreferences preferences =
            new ApplicationSettingsStore().Load();
        DiagnosticLog.Initialize("App", DiagnosticLogLevel.Debug);
        if (migrated.Length > 0)
        {
            DiagnosticLog.Info("LegacyDataMigrated", migrated);
        }
        DiagnosticLog.Info(
            "ApplicationStarting",
            $"Secondo is starting on {Environment.OSVersion.VersionString}.");
        LocalizationManager.Apply(preferences.Language);
        Secondo.Host.Input.SpotifyBroker.Enable();
        // WPF's D3D9 composition thread can crash while tearing down a
        // hardware render target immediately after Windows changes the
        // monitor topology.  Keep only this lightweight controller window
        // on software rendering.  Screen capture and encoding run in the
        // separate Secondo.Host process and remain GPU accelerated.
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
                "An existing Secondo instance was activated.");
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
                "Secondo failed to start.",
                error);
            MessageBox.Show(
                error.ToString(),
                LocalizationManager.Text(
                    "Secondo 啟動失敗",
                    "Secondo failed to start"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }

    protected override void OnExit(ExitEventArgs eventArgs)
    {
        if (_pluginWorker) { base.OnExit(eventArgs); return; }
        Secondo.Host.Input.SpotifyBroker.Stop();
        DiagnosticLog.Info(
            "ApplicationExiting",
            $"Secondo is exiting with code {eventArgs.ApplicationExitCode}.");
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
                if (MainWindow is Secondo.App.MainWindow window)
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
                "Secondo 發生錯誤",
                "Secondo error"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        eventArgs.Handled = true;
    }
}
