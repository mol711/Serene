#nullable enable
using System.Windows;
using System.Windows.Threading;
using SereneMainWindow = Serene.Desktop.MainWindow;

namespace Serene.Desktop;

// Application entry: single-instance check, then the main window, with app-wide exception logging.
// Unexpected exceptions go to %LOCALAPPDATA%\Serene\crash.log (secrets redacted).
// UI-thread exceptions keep the app running; the third within one minute closes it cleanly.
public partial class App : Application
{
    private static readonly TimeSpan UnexpectedErrorWindow = TimeSpan.FromMinutes(1);
    private const int UnexpectedErrorLimit = 3;

    private readonly RestartPolicy unexpectedErrors = new(UnexpectedErrorLimit, UnexpectedErrorWindow, new[] { 0 });
    private SingleInstanceGuard? singleInstance;
    private SessionLog? crashLog;
    private SecretsStore? secretsStore;
    private UiStallWatchdog? stallWatchdog;
    private bool fatalShutdownStarted;

    protected override void OnStartup(StartupEventArgs e)
    {
        DesktopOptions options = DesktopOptions.FromEnvironment();
        crashLog = new SessionLog(options.SettingsDirectory, SessionLog.CrashFileName);
        secretsStore = new SecretsStore(options.SettingsDirectory);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        SessionEnding += (_, _) => (MainWindow as MainWindow)?.PrepareForSessionEnd();
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        singleInstance = SingleInstanceGuard.TryAcquire(options.PipeName,
            () => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ActivateFromOtherInstance()));
        if (singleInstance is null)
        {
            SingleInstanceGuard.SignalExistingInstance(options.PipeName);
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        stallWatchdog = new UiStallWatchdog(Dispatcher, crashLog);
        StartupOptions startup = StartupOptions.Parse(e.Args);
        try
        {
            var window = new MainWindow { StartHidden = startup.StartHidden };
            if (startup.StartHidden)
            {
                // Loaded must still run (pipes, agent, tray), so show it minimized and off the taskbar; it hides itself after loading.
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.WindowState = WindowState.Minimized;
            }
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            // Without a main window the process would stay alive with nothing on screen.
            LogException("Startup", ex);
            MessageBox.Show(SettingsStrings.Default.FormatFatalErrorDialog(crashLog.LogPath), options.DisplayName);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        stallWatchdog?.Dispose();
        stallWatchdog = null;
        singleInstance?.Dispose();
        singleInstance = null;
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        LogException("Dispatcher", e.Exception);
        if (fatalShutdownStarted) return;

        var window = MainWindow as MainWindow;
        if (unexpectedErrors.TryRecordCrash(out _))
        {
            window?.ReportUnexpectedError();
            return;
        }

        fatalShutdownStarted = true;
        string path = crashLog?.LogPath ?? SessionLog.CrashFileName;
        if (window is not null) window.ShutdownAfterFatalError(path);
        else Shutdown(1);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // Runtime is terminating (e.IsTerminating); only record it.
        if (e.ExceptionObject is Exception ex) LogException(e.IsTerminating ? "Fatal" : "Domain", ex);
        else crashLog?.Append($"[Fatal] Non-exception object thrown: {e.ExceptionObject}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogException("UnobservedTask", e.Exception);
        e.SetObserved();
    }

    private void LogException(string source, Exception exception)
    {
        if (crashLog is null) return;
        string text = exception.ToString();
        text = SereneMainWindow.RedactEnvironmentSecrets(text);
        if (secretsStore is not null)
        {
            foreach (string secret in secretsStore.GetAllSecretValuesForRedaction())
            {
                if (!string.IsNullOrWhiteSpace(secret))
                    text = GeminiModelProvider.RedactSecret(text, secret);
            }
        }
        crashLog.Append($"[{source}] {text}");
    }
}
