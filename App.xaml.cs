using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace DriverGuard;

public partial class App : System.Windows.Application
{
    public App()
    {
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
    }

    private static void LogCrash(string source, Exception? ex)
    {
        var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}]\n{ex}\n\n";
        try
        {
            var localLog = Path.Combine(AppContext.BaseDirectory, "crash_diagnostics.log");
            File.AppendAllText(localLog, entry);
        }
        catch { }
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DriverGuard");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash_diagnostics.log"), entry);
        }
        catch { }
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("DispatcherUnhandledException", e.Exception);
        if (Current?.MainWindow is { IsLoaded: true })
        {
            e.Handled = true;
        }
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        LogCrash("CurrentDomain_UnhandledException", e.ExceptionObject as Exception);
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogCrash("UnobservedTaskException", e.Exception);
        e.SetObserved();
    }
}
