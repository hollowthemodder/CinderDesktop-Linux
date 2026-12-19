using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AgentCode;

public partial class App : Application
{
    static readonly string CrashLogPath = Path.Combine(Storage.Dir, "crash.log");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        ThemeManager.Apply(Storage.LoadSettings());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    public static void LogCrash(string source, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            File.AppendAllText(CrashLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n");
        }
        catch { }
    }
}
