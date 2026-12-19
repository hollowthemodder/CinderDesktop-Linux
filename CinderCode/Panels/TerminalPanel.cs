using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgentCode.Panels;

public record ShellInfo(string Name, string Exe, string Args, bool Available);

public class TerminalTabSession
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "Terminal";
    public string ShellName { get; set; } = "PowerShell";
    public string WorkingDir { get; set; } = "";
    public Process Proc { get; set; }
    public StringBuilder Output { get; } = new();
    public List<string> History { get; } = new();
    public int HistoryIdx { get; set; } = -1;
    public bool IsRunning => Proc is { HasExited: false };
    public event Action<string> OutputAppended;

    public void Append(string text, int maxLines)
    {
        lock (Output)
        {
            Output.Append(text);
            if (Output.Length > maxLines * 140)
            {
                var str = Output.ToString();
                var lines = str.Split('\n');
                if (lines.Length > maxLines)
                {
                    Output.Clear();
                    Output.Append(string.Join('\n', lines.Skip(lines.Length - maxLines)));
                }
            }
        }
        OutputAppended?.Invoke(text);
    }
}

public class TerminalPanel : Border, ITerminalHost
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    readonly ComboBox _shellBox = new() { Width = 120, FontSize = 12 };
    readonly TextBox _outputBox = new()
    {
        IsReadOnly = true, BorderThickness = new Thickness(0), TextWrapping = TextWrapping.NoWrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        AcceptsReturn = true
    };
    readonly TextBox _inputBox = new() { FontSize = 13, BorderThickness = new Thickness(0) };
    readonly TextBlock _cursorGlyph = new() { Text = "█", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
    readonly TextBlock _statusText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    readonly ConcurrentDictionary<string, TerminalTabSession> _sessions = new();
    TerminalTabSession _active;

    public event Action CloseRequested;

    public TerminalPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;

        SetResourceReference(BackgroundProperty, "TerminalBg");
        SetResourceReference(BorderBrushProperty, "Border");
        BorderThickness = new Thickness(0, 1, 0, 0);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // toolbar + tabs
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // output
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // input

        // Top bar
        var top = new DockPanel { Margin = new Thickness(8, 5, 8, 5) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var sh in DetectShells()) _shellBox.Items.Add(sh.Name + (sh.Available ? "" : " (missing)"));
        _shellBox.SelectedIndex = 0;

        var newBtn = SmallBtn("＋", "New terminal tab", () => CreateTab(null, null));
        var clearBtn = SmallBtn("Clear", "Clear terminal buffer (Ctrl+L)", ClearActive);
        var restartBtn = SmallBtn("Restart", "Restart active shell", RestartActive);
        var stopBtn = SmallBtn("Stop", "Stop active shell", StopActive);
        var closeBtn = SmallBtn("✕", "Hide terminal panel", () => CloseRequested?.Invoke());

        rightBtns.Children.Add(_shellBox);
        rightBtns.Children.Add(newBtn);
        rightBtns.Children.Add(clearBtn);
        rightBtns.Children.Add(restartBtn);
        rightBtns.Children.Add(stopBtn);
        rightBtns.Children.Add(closeBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        top.Children.Add(rightBtns);

        var tabScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tabStrip };
        top.Children.Add(tabScroll);
        top.Children.Add(_statusText);

        var topBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = top };
        topBorder.SetResourceReference(BorderBrushProperty, "Border");
        topBorder.SetResourceReference(BackgroundProperty, "SideBg");
        Grid.SetRow(topBorder, 0);
        root.Children.Add(topBorder);

        // Output
        _outputBox.SetResourceReference(Control.BackgroundProperty, "TerminalBg");
        _outputBox.SetResourceReference(Control.ForegroundProperty, "Text");
        _outputBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0) return; // allow Ctrl+C copy in output
            if (e.Key == Key.Enter || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.Left && e.Key != Key.Right && e.Key != Key.PageUp && e.Key != Key.PageDown)
                _inputBox.Focus();
        };
        Grid.SetRow(_outputBox, 1);
        root.Children.Add(_outputBox);

        // Input row
        var inGrid = new Grid { Margin = new Thickness(8, 4, 8, 6) };
        inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var prompt = new TextBlock { Text = "❯", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), FontWeight = FontWeights.Bold };
        prompt.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _cursorGlyph.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _inputBox.SetResourceReference(Control.BackgroundProperty, "TerminalBg");
        _inputBox.SetResourceReference(Control.ForegroundProperty, "Text");
        _inputBox.PreviewKeyDown += Input_KeyDown;

        Grid.SetColumn(prompt, 0);
        Grid.SetColumn(_cursorGlyph, 1);
        Grid.SetColumn(_inputBox, 2);
        inGrid.Children.Add(prompt);
        inGrid.Children.Add(_cursorGlyph);
        inGrid.Children.Add(_inputBox);

        var inBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = inGrid };
        inBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(inBorder, 2);
        root.Children.Add(inBorder);

        Child = root;
        ApplySettings();
        ThemeManager.ThemeChanged += ApplySettings;
    }

    static Button SmallBtn(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    static List<ShellInfo> _cachedShells;
    static readonly Regex AnsiRegex = new(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[()][A-Za-z0-9]|[@-Z\\-_])", RegexOptions.Compiled);

    static string CleanAnsi(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = AnsiRegex.Replace(s, "");
        if (s.Contains('\r'))
            s = s.Replace("\r\n", "\n").Replace("\r", "");
        return s;
    }

    public static List<ShellInfo> DetectShells()
    {
        if (_cachedShells != null) return _cachedShells;
        var list = new List<ShellInfo>();
        string pwsh = FindExe("pwsh.exe") ?? FindExe("powershell.exe") ?? "powershell.exe";
        list.Add(new("PowerShell", pwsh, "-NoLogo -NoExit -Command \"[Console]::InputEncoding = [Console]::OutputEncoding = [System.Text.Encoding]::UTF8\"", true));

        string cmd = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        list.Add(new("CMD", cmd, "/Q /K chcp 65001 >nul", File.Exists(cmd) || FindExe("cmd.exe") != null));

        string gitBash = @"C:\Program Files\Git\bin\bash.exe";
        string wsl = FindExe("wsl.exe");
        bool wslReady = wsl != null && CheckWslCmd(wsl, "true");
        if (File.Exists(gitBash))
            list.Add(new("Bash", gitBash, "--login", true));
        else if (wslReady)
            list.Add(new("Bash", wsl, "bash", true));
        else
            list.Add(new("Bash", "bash.exe", "", false));

        bool hasZsh = wslReady && CheckWslCmd(wsl, "which zsh");
        list.Add(new("Zsh", wsl ?? "zsh", hasZsh ? "zsh" : "", hasZsh));
        _cachedShells = list;
        return list;
    }

    static bool CheckWslCmd(string wsl, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(wsl, args) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(700);
            return p is { ExitCode: 0 };
        }
        catch { return false; }
    }

    static string FindExe(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var full = Path.Combine(dir.Trim(), name);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    public void ApplySettings()
    {
        var ts = _settings.Terminal;
        var ff = new FontFamily(string.IsNullOrWhiteSpace(ts.FontFamily) ? "Cascadia Mono, Consolas" : ts.FontFamily);
        double fz = Math.Clamp(ts.FontSize, 10, 24);
        var fw = ts.FontWeight switch { "Medium" => FontWeights.Medium, "SemiBold" => FontWeights.SemiBold, _ => FontWeights.Normal };

        _outputBox.FontFamily = ff;
        _outputBox.FontSize = fz;
        _outputBox.FontWeight = fw;
        _inputBox.FontFamily = ff;
        _inputBox.FontSize = fz;
        Opacity = Math.Clamp(ts.BackgroundOpacity, 0.5, 1.0);

        _cursorGlyph.Text = ts.CursorStyle switch { "Bar" => "│", "Underline" => "_", _ => "█" };
        if (ts.CursorBlinking) Anim.Pulse(_cursorGlyph);
        else Anim.StopPulse(_cursorGlyph);
    }

    public void FocusInput() => _inputBox.Focus();

    public void OnNewChatSession()
    {
        if (_settings.Terminal.ClearOnNewSession) ClearActive();
    }

    public TerminalTabSession EnsureActiveTab()
    {
        if (_active == null || !_active.IsRunning)
            return CreateTab(null, null);
        return _active;
    }

    public TerminalTabSession CreateTab(string shellOverride, string workDirOverride)
    {
        var ts = _settings.Terminal;
        var shells = DetectShells();
        string wanted = shellOverride ?? (ts.DefaultShell == "Auto" ? "PowerShell" : ts.DefaultShell);
        if (string.IsNullOrEmpty(shellOverride) && _shellBox.SelectedItem is string sName)
        {
            var clean = sName.Replace(" (missing)", "");
            if (shells.Any(x => x.Name == clean && x.Available)) wanted = clean;
        }
        var shell = shells.FirstOrDefault(s => s.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) && s.Available)
                    ?? shells.First(s => s.Available);

        var dir = !string.IsNullOrWhiteSpace(workDirOverride) && Directory.Exists(workDirOverride) ? workDirOverride
            : !string.IsNullOrWhiteSpace(ts.DefaultWorkingDir) && Directory.Exists(ts.DefaultWorkingDir) ? ts.DefaultWorkingDir
            : _getWorkspace();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            dir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var sess = new TerminalTabSession
        {
            Title = $"{shell.Name} ({_sessions.Count + 1})",
            ShellName = shell.Name,
            WorkingDir = dir
        };

        StartShellProcess(sess, shell, dir, ts);
        _sessions[sess.Id] = sess;
        SelectTab(sess);
        return sess;
    }

    void StartShellProcess(TerminalTabSession sess, ShellInfo shell, string dir, TerminalSettings ts)
    {
        var psi = new ProcessStartInfo(shell.Exe, shell.Args)
        {
            WorkingDirectory = dir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["TERM"] = "dumb";
        psi.Environment["NO_COLOR"] = "1";
        if (ts.EnvironmentVars != null)
            foreach (var kv in ts.EnvironmentVars)
                if (!string.IsNullOrWhiteSpace(kv.Key)) psi.Environment[kv.Key] = kv.Value ?? "";

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) Dispatcher.BeginInvoke(() => AppendToSession(sess, CleanAnsi(e.Data) + "\n")); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Dispatcher.BeginInvoke(() => AppendToSession(sess, CleanAnsi(e.Data) + "\n")); };
        proc.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            int code = 0; try { code = proc.ExitCode; } catch { }
            AppendToSession(sess, $"\n[Process exited with code {code}]\n");
            UpdateStatus();
        });

        try
        {
            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            sess.Proc = proc;
        }
        catch (Exception ex)
        {
            sess.Append($"Failed to start {shell.Name}: {ex.Message}\n", ts.ScrollbackLines);
        }
    }

    void AppendToSession(TerminalTabSession sess, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        int maxLines = Math.Clamp(_settings.Terminal.ScrollbackLines, 200, 20000);
        sess.Append(text, maxLines);
        if (_active == sess)
        {
            _outputBox.AppendText(text);
            int maxChars = maxLines * 140;
            if (_outputBox.Text.Length > maxChars + 8192)
            {
                lock (sess.Output) _outputBox.Text = sess.Output.ToString();
            }
            _outputBox.ScrollToEnd();
        }
    }

    void SelectTab(TerminalTabSession sess)
    {
        _active = sess;
        lock (sess.Output) _outputBox.Text = sess.Output.ToString();
        _outputBox.ScrollToEnd();
        UpdateStatus();
        RebuildTabs();
    }

    void UpdateStatus()
    {
        if (_active == null) { _statusText.Text = ""; return; }
        _statusText.Text = _active.IsRunning
            ? $"Running · {_active.WorkingDir}"
            : $"Stopped · {_active.WorkingDir}";
        _statusText.Foreground = _active.IsRunning ? Theme.Muted : Theme.Red;
    }

    void RebuildTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var kv in _sessions)
        {
            var s = kv.Value;
            bool active = s == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = s.Title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var close = new TextBlock { Text = "✕", FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            close.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTab(s); };
            sp.Children.Add(close);

            var b = new Border
            {
                Child = sp, Padding = new Thickness(9, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand
            };
            b.SetResourceReference(BackgroundProperty, active ? "Selected" : "Card");
            b.MouseLeftButtonUp += (_, _) => SelectTab(s);
            _tabStrip.Children.Add(b);
        }
    }

    void CloseTab(TerminalTabSession s)
    {
        _sessions.TryRemove(s.Id, out _);
        try { if (s.IsRunning) s.Proc.Kill(entireProcessTree: true); } catch { }
        if (_active == s)
        {
            _active = _sessions.Values.FirstOrDefault();
            _outputBox.Text = _active != null ? _active.Output.ToString() : "";
        }
        RebuildTabs();
    }

    void ClearActive()
    {
        if (_active == null) return;
        lock (_active.Output) _active.Output.Clear();
        _outputBox.Clear();
    }

    void RestartActive()
    {
        if (_active == null) { EnsureActiveTab(); return; }
        StopActive();
        var shells = DetectShells();
        var shell = shells.FirstOrDefault(s => s.Name.Equals(_active.ShellName, StringComparison.OrdinalIgnoreCase) && s.Available)
                    ?? shells.First(s => s.Available);
        var dir = Directory.Exists(_active.WorkingDir) ? _active.WorkingDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AppendToSession(_active, $"\n[Restarting {shell.Name}...]\n");
        StartShellProcess(_active, shell, dir, _settings.Terminal);
        UpdateStatus();
    }

    void StopActive()
    {
        if (_active == null) return;
        try { if (_active.IsRunning) _active.Proc.Kill(entireProcessTree: true); } catch { }
        UpdateStatus();
    }

    void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.L && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            ClearActive();
            return;
        }
        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && _inputBox.SelectionLength == 0)
        {
            e.Handled = true;
            StopActive();
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var cmd = _inputBox.Text;
            _inputBox.Clear();
            if (_active != null && !_active.IsRunning) RestartActive();
            var sess = EnsureActiveTab();
            if (_settings.Terminal.PreserveHistory && !string.IsNullOrWhiteSpace(cmd))
            {
                sess.History.Add(cmd);
                sess.HistoryIdx = sess.History.Count;
            }
            SendCommand(sess, cmd);
        }
        else if (e.Key == Key.Up && _active != null && _active.History.Count > 0)
        {
            _active.HistoryIdx = Math.Max(0, _active.HistoryIdx - 1);
            _inputBox.Text = _active.History[_active.HistoryIdx];
            _inputBox.CaretIndex = _inputBox.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _active != null && _active.History.Count > 0)
        {
            _active.HistoryIdx = Math.Min(_active.History.Count, _active.HistoryIdx + 1);
            _inputBox.Text = _active.HistoryIdx < _active.History.Count ? _active.History[_active.HistoryIdx] : "";
            _inputBox.CaretIndex = _inputBox.Text.Length;
            e.Handled = true;
        }
    }

    public void SendCommand(TerminalTabSession sess, string cmd)
    {
        if (sess == null || !sess.IsRunning) return;
        if (string.Equals(cmd?.Trim(), "cls", StringComparison.OrdinalIgnoreCase) || string.Equals(cmd?.Trim(), "clear", StringComparison.OrdinalIgnoreCase))
        {
            ClearActive();
            return;
        }
        AppendToSession(sess, $"❯ {cmd}\n");
        try
        {
            sess.Proc.StandardInput.WriteLine(cmd);
            sess.Proc.StandardInput.Flush();
        }
        catch (Exception ex)
        {
            AppendToSession(sess, $"[Input error: {ex.Message}]\n");
        }
    }

    // ---- Agent integration API ----
    public string AgentCreateSession(string shell, string workDir)
    {
        TerminalTabSession s = null;
        Dispatcher.Invoke(() => s = CreateTab(shell, workDir));
        return $"Created terminal session '{s.Id}' ({s.ShellName}) in {s.WorkingDir}";
    }

    public async Task<string> AgentExecAsync(string sessionId, string command, int timeoutSec, CancellationToken ct)
    {
        TerminalTabSession sess = null;
        Dispatcher.Invoke(() =>
        {
            if (!string.IsNullOrEmpty(sessionId) && _sessions.TryGetValue(sessionId, out var found))
                sess = found;
            else
                sess = EnsureActiveTab();
        });
        if (!sess.IsRunning) return "Terminal session is not running.";

        var marker = "__CINDER_END_" + Guid.NewGuid().ToString("N")[..8] + "__";
        var sb = new StringBuilder();
        var tcs = new TaskCompletionSource<bool>();
        void Handler(string chunk)
        {
            lock (sb)
            {
                sb.Append(chunk);
                if (sb.ToString().Contains(marker)) tcs.TrySetResult(true);
            }
        }

        sess.OutputAppended += Handler;
        try
        {
            Dispatcher.Invoke(() =>
            {
                SendCommand(sess, command);
                // Echo end marker in target shell
                var echoCmd = sess.ShellName == "PowerShell" ? $"Write-Output '{marker}'" : $"echo {marker}";
                sess.Proc.StandardInput.WriteLine(echoCmd);
                sess.Proc.StandardInput.Flush();
            });

            int waitSec = Math.Clamp(timeoutSec > 0 ? timeoutSec : _settings.Terminal.CommandTimeoutSeconds, 2, 600);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(waitSec));
            using (timeoutCts.Token.Register(() => tcs.TrySetResult(false)))
            {
                await tcs.Task;
            }
        }
        finally
        {
            sess.OutputAppended -= Handler;
        }

        var raw = sb.ToString();
        int idx = raw.IndexOf(marker, StringComparison.Ordinal);
        if (idx >= 0) raw = raw[..idx];
        return raw.Trim();
    }

    public string AgentReadOutput(string sessionId, int tailLines = 80)
    {
        TerminalTabSession sess = null;
        if (!string.IsNullOrEmpty(sessionId)) _sessions.TryGetValue(sessionId, out sess);
        sess ??= _active;
        if (sess == null) return "(no active terminal session)";
        lock (sess.Output)
        {
            var lines = sess.Output.ToString().Split('\n');
            return string.Join('\n', lines.TakeLast(Math.Clamp(tailLines, 1, 500)));
        }
    }

    public string AgentListSessions()
    {
        if (_sessions.IsEmpty) return "(no terminal sessions)";
        return string.Join("\n", _sessions.Values.Select(s => $"{s.Id} | {s.ShellName} | running={s.IsRunning} | dir={s.WorkingDir}"));
    }

    public string AgentStopSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return "Missing sessionId.";
        if (_sessions.TryGetValue(sessionId, out var s))
        {
            Dispatcher.Invoke(() => CloseTab(s));
            return $"Stopped and closed terminal session '{sessionId}'.";
        }
        return $"Session '{sessionId}' not found.";
    }

    public void DisposeAll()
    {
        foreach (var s in _sessions.Values)
            try { if (s.IsRunning) s.Proc.Kill(entireProcessTree: true); } catch { }
    }
}
