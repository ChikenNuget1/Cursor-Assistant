using System.Windows;
using System.Windows.Threading;
using CursorAssistant.App.Diagnostics;

namespace CursorAssistant.App;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private CompanionHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(initiallyOwned: true, @"Local\CursorAssistant.Broker", out bool createdNew);
        if (!createdNew)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show("Cursor Assistant is already running. Look for it in the notification area.", "Cursor Assistant", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => AppLog.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        try
        {
            _host = new CompanionHost(demo: e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase));
            _host.Start();
            if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
            {
                _host.OpenSettings();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup failed", ex);
            MessageBox.Show($"Cursor Assistant could not start:\n\n{ex.Message}", "Cursor Assistant", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        if (_singleInstance is not null)
        {
            _singleInstance.ReleaseMutex();
            _singleInstance.Dispose();
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception", e.Exception);

        // Fail safe: anything unexpected stops all assistant activity until the user resumes.
        _host?.EngageEmergencyStop("unexpected error");
        e.Handled = true;
    }
}
