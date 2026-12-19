using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace CinderInstaller;

public partial class MainWindow : Window
{
    readonly bool _uninstall;
    readonly string _uninstallDir;
    bool _finished;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    const string AppName = "Cinder Code";
    const string AppVersion = "1.0.0";
    const string UninstallRegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CinderCode";

    public MainWindow(bool uninstall = false, string uninstallDir = null)
    {
        _uninstall = uninstall;
        _uninstallDir = !string.IsNullOrWhiteSpace(uninstallDir)
            ? uninstallDir
            : Path.GetDirectoryName(Environment.ProcessPath) ?? "";

        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            try
            {
                var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int on = 1;
                DwmSetWindowAttribute(h, 20, ref on, sizeof(int));
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(h, 33, ref round, sizeof(int));
            }
            catch { }
        };

        if (_uninstall)
        {
            Title = "Uninstall Cinder Code";
            WindowTitleText.Text = "Uninstall Cinder Code";
            HeadingText.Text = "Uninstall Cinder Code";
            SubHeadingText.Text = "Remove application files and shortcuts";
            FooterHint.Text = "Removes shortcuts and registry entries";
            FeaturePills.Visibility = Visibility.Collapsed;
            InstallPanel.Visibility = Visibility.Collapsed;
            UninstallPanel.Visibility = Visibility.Visible;
            UninstallTargetText.Text = $"This will remove Cinder Code from:\n{_uninstallDir}";
            ActionBtn.Content = "Uninstall";
        }
        else
        {
            PathBox.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "CinderCode");
        }
    }

    void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose install folder" };
        if (Directory.Exists(PathBox.Text)) dlg.InitialDirectory = PathBox.Text;
        if (dlg.ShowDialog(this) == true) PathBox.Text = Path.Combine(dlg.FolderName, "CinderCode");
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            if (!_uninstall && LaunchCheck.IsChecked == true)
            {
                var exe = Path.Combine(PathBox.Text.Trim(), "CinderCode.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            }
            Close();
            return;
        }

        ActionBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;

        if (_uninstall)
            await RunUninstallAsync();
        else
            await RunInstallAsync();
    }

    async Task RunInstallAsync()
    {
        var target = PathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            StatusText.Text = "Please choose an install folder.";
            ActionBtn.IsEnabled = true; CancelBtn.IsEnabled = true;
            return;
        }

        BrowseBtn.IsEnabled = false;
        PathBox.IsEnabled = false;
        IdleStatusText.Text = "";
        ProgressHeader.Visibility = Visibility.Visible;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 5;
        ProgressPct.Text = "5%";
        StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Muted");
        StatusText.Text = "Preparing installation…";

        try
        {
            foreach (var proc in Process.GetProcessesByName("CinderCode"))
            {
                try
                {
                    if (!proc.HasExited) { proc.CloseMainWindow(); proc.WaitForExit(1500); }
                    if (!proc.HasExited) proc.Kill();
                }
                catch { }
            }

            Directory.CreateDirectory(target);
            Progress.Value = 15;
            StatusText.Text = "Extracting application files…";

            await Task.Run(() =>
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")
                    ?? throw new Exception("Installer payload is missing.");
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
                int total = Math.Max(1, archive.Entries.Count);
                int done = 0;
                foreach (var entry in archive.Entries)
                {
                    var dest = Path.GetFullPath(Path.Combine(target, entry.FullName));
                    if (!dest.StartsWith(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(dest);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        entry.ExtractToFile(dest, overwrite: true);
                    }
                    done++;
                    double pct = 15 + (done * 65.0 / total);
                    Dispatcher.BeginInvoke(() => { Progress.Value = pct; ProgressPct.Text = $"{(int)pct}%"; });
                }
            });

            Progress.Value = 85;
            ProgressPct.Text = "85%";
            StatusText.Text = "Creating shortcuts and uninstaller…";

            var exePath = Path.Combine(target, "CinderCode.exe");
            var uninstPath = Path.Combine(target, "Uninstall.exe");
            var selfPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(selfPath) && !string.Equals(selfPath, uninstPath, StringComparison.OrdinalIgnoreCase))
                File.Copy(selfPath, uninstPath, overwrite: true);

            if (DesktopCheck.IsChecked == true)
                CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Cinder Code.lnk"), exePath, target);

            if (StartMenuCheck.IsChecked == true)
            {
                var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs");
                Directory.CreateDirectory(startDir);
                CreateShortcut(Path.Combine(startDir, "Cinder Code.lnk"), exePath, target);
            }

            RegisterUninstall(target, exePath, uninstPath);

            Progress.Value = 100;
            ProgressPct.Text = "100%";
            StatusText.Foreground = System.Windows.Media.Brushes.LightGreen;
            StatusText.Text = "Cinder Code installed successfully.";
            ActionBtn.Content = LaunchCheck.IsChecked == true ? "Launch & Finish" : "Finish";
            ActionBtn.IsEnabled = true;
            _finished = true;
        }
        catch (Exception ex)
        {
            ProgressHeader.Visibility = Visibility.Collapsed;
            Progress.Visibility = Visibility.Collapsed;
            IdleStatusText.Foreground = System.Windows.Media.Brushes.IndianRed;
            IdleStatusText.Text = "Install failed: " + ex.Message;
            BrowseBtn.IsEnabled = true;
            PathBox.IsEnabled = true;
            ActionBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    async Task RunUninstallAsync()
    {
        UninstallStatus.Text = "Removing Cinder Code…";
        try
        {
            foreach (var proc in Process.GetProcessesByName("CinderCode"))
            {
                try
                {
                    if (!proc.HasExited) { proc.CloseMainWindow(); proc.WaitForExit(1500); }
                    if (!proc.HasExited) proc.Kill();
                }
                catch { }
            }

            await Task.Run(() =>
            {
                TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Cinder Code.lnk"));
                TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Cinder Code.lnk"));
                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegKey, throwOnMissingSubKey: false);

                if (Directory.Exists(_uninstallDir))
                {
                    foreach (var file in Directory.GetFiles(_uninstallDir))
                    {
                        if (string.Equals(file, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                        TryDelete(file);
                    }
                }
            });

            if (PurgeDataCheck.IsChecked == true)
            {
                var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CinderCode");
                if (Directory.Exists(dataDir))
                    try { Directory.Delete(dataDir, recursive: true); } catch { }
            }

            if (Directory.Exists(_uninstallDir))
            {
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{_uninstallDir}\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }

            UninstallStatus.Foreground = System.Windows.Media.Brushes.LightGreen;
            UninstallStatus.Text = "Cinder Code has been uninstalled.";
            ActionBtn.Content = "Close";
            ActionBtn.IsEnabled = true;
            _finished = true;
        }
        catch (Exception ex)
        {
            UninstallStatus.Foreground = System.Windows.Media.Brushes.IndianRed;
            UninstallStatus.Text = "Uninstall failed: " + ex.Message;
            ActionBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    static void CreateShortcut(string lnkPath, string targetExe, string workDir)
    {
        var t = Type.GetTypeFromProgID("WScript.Shell");
        if (t == null) return;
        dynamic shell = Activator.CreateInstance(t)!;
        dynamic sc = shell.CreateShortcut(lnkPath);
        sc.TargetPath = targetExe;
        sc.WorkingDirectory = workDir;
        sc.IconLocation = targetExe + ",0";
        sc.Description = AppName;
        sc.Save();
    }

    static void RegisterUninstall(string installDir, string exePath, string uninstPath)
    {
        long bytes = Directory.Exists(installDir)
            ? Directory.GetFiles(installDir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
            : 0;
        using var key = Registry.CurrentUser.CreateSubKey(UninstallRegKey);
        key.SetValue("DisplayName", AppName);
        key.SetValue("DisplayVersion", AppVersion);
        key.SetValue("Publisher", "Cinder Code");
        key.SetValue("DisplayIcon", exePath + ",0");
        key.SetValue("InstallLocation", installDir);
        key.SetValue("UninstallString", $"\"{uninstPath}\" --uninstall \"{installDir}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)Math.Max(1, bytes / 1024), RegistryValueKind.DWord);
    }
}
