using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using xRepoNotes.Services;

namespace xRepoNotes;

public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;

    /// <summary>Database opens on a worker thread while the window is being built.</summary>
    public static Task<Database> DbTask { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandled;
        TaskScheduler.UnobservedTaskException += OnTaskUnhandled;
        DispatcherUnhandledException += OnDispatcherUnhandled;

        try
        {
            Native.SetCurrentProcessExplicitAppUserModelID(Native.AppUserModelId);
        }
        catch { }

        bool createdNew = false;
        try
        {
            _singleInstanceMutex = new Mutex(true, @"Local\xRepoNotes_SingleInstance_Mutex_9832", out createdNew);
            _ownsMutex = createdNew;
        }
        catch (AbandonedMutexException)
        {
            createdNew = true;
            _ownsMutex = true;
        }
        catch
        {
            createdNew = false;
            _ownsMutex = false;
        }

        if (!createdNew)
        {
            try
            {
                var currentProc = Process.GetCurrentProcess();
                var existing = Process.GetProcessesByName(currentProc.ProcessName)
                    .FirstOrDefault(p => p.Id != currentProc.Id && !p.HasExited);

                if (existing != null)
                {
                    if (existing.MainWindowHandle != IntPtr.Zero)
                    {
                        Native.ActivateProcess(existing);
                        Native.SignalExistingInstance();
                        Environment.Exit(0);
                        return;
                    }
                    else
                    {
                        // Background zombie process without a visible window - terminate it and continue startup
                        existing.Kill();
                    }
                }
            }
            catch { }
        }

        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            UIElement.GotKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler((s, _) =>
            {
                if (s is FrameworkElement fe && fe.FocusVisualStyle != null)
                    fe.FocusVisualStyle = null;
            }),
            handledEventsToo: true);

        base.OnStartup(e);

        try
        {
            var db = new Database();
            DbTask = Task.FromResult(db);

            var win = new MainWindow(db);
            MainWindow = win;
            win.Show();
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            MessageBox.Show($"Startup Error:\n\n{ex.Message}\n\nStack trace logged to {Path.Combine(Database.DataDir, "crash.log")}", "xRepoNotes Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex != null && _ownsMutex)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        LogCrash(e.Exception);
        DarkDialog.Show(MainWindow, "Application Error", e.Exception.Message);
    }

    private void OnDomainUnhandled(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash(ex);
    }

    private void OnTaskUnhandled(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        if (e.Exception != null)
            LogCrash(e.Exception);
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Database.DataDir);
            var logPath = Path.Combine(Database.DataDir, "crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:O}] {ex}\n\n");
        }
        catch { }
    }
}
