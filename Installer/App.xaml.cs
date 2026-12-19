using System.Windows;

namespace CinderInstaller;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool uninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        string targetDir = e.Args.SkipWhile(a => !a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
        new MainWindow(uninstall, targetDir).Show();
    }
}
