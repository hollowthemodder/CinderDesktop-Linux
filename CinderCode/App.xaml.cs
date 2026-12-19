using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace AgentCode;

public partial class App : Application
{
    static readonly string CrashLogPath = Path.Combine(Storage.Dir, "crash.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash("UnobservedTask", args.Exception);
            args.SetObserved();
        };
        base.OnStartup(e);
    }

    static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("Dispatcher", e.Exception);
        // Keep the UI alive on transient dialog/render exceptions instead of killing the user's session
        e.Handled = true;
    }

    public static void LogCrash(string source, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n";
            File.AppendAllText(CrashLogPath, line);
            UsageLedger.LogAgent($"Handled {source} exception: {ex.GetType().Name}: {ex.Message}");
        }
        catch { }
    }
}
