using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AgentCode;

internal static class LinuxPty
{
    const string BridgeScript = @"
import os, pty, select, struct, fcntl, termios, sys
cols, rows = int(sys.argv[1]), int(sys.argv[2])
exe = sys.argv[3]
master, slave = pty.openpty()
fcntl.ioctl(master, termios.TIOCSWINSZ, struct.pack('HHHH', rows, cols, 0, 0))
pid = os.fork()
if pid == 0:
    os.close(master)
    os.setsid()
    fcntl.ioctl(slave, termios.TIOCSCTTY, 0)
    os.dup2(slave, 0); os.dup2(slave, 1); os.dup2(slave, 2)
    if slave > 2: os.close(slave)
    os.execvp(exe, [exe])
os.close(slave)
while True:
    r, _, _ = select.select([master, 0], [], [])
    if master in r:
        try: d = os.read(master, 4096)
        except OSError: break
        if not d: break
        os.write(1, d)
    if 0 in r:
        d = os.read(0, 4096)
        if not d: break
        os.write(master, d)
";

    public static Process Spawn(string exe, string workDir, ushort cols, ushort rows, Dictionary<string, string> env)
    {
        var psi = new ProcessStartInfo("python3")
        {
            WorkingDirectory = workDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(BridgeScript);
        psi.ArgumentList.Add(Math.Max((ushort)20, cols).ToString());
        psi.ArgumentList.Add(Math.Max((ushort)5, rows).ToString());
        psi.ArgumentList.Add(exe);
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        psi.Environment["TERM_PROGRAM"] = "CinderCode";
        if (env != null)
        {
            foreach (var kv in env)
                if (!string.IsNullOrWhiteSpace(kv.Key)) psi.Environment[kv.Key] = kv.Value ?? "";
        }
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.Start();
        return proc;
    }

    public static void Terminate(Process proc)
    {
        if (proc == null) return;
        try { if (!proc.HasExited) proc.Kill(true); } catch { }
        try { proc.Dispose(); } catch { }
    }
}

public sealed class VtCell
{
    public char Ch = ' ';
    public Color? Fg;
    public Color? Bg;
    public bool Bold;
    public bool Dim;
    public bool Italic;
    public bool Underline;
}

public sealed class VtTerminalBuffer
{
    public int Cols { get; private set; } = 100;
    public int Rows { get; private set; } = 24;
    public int CursorRow { get; private set; }
    public int CursorCol { get; private set; }
    public readonly List<List<VtCell>> Scrollback = new();
    List<List<VtCell>> _screen = new();
    List<List<VtCell>> _altScreen;
    bool _inAltScreen;
    int _savedRow, _savedCol;
    readonly int _maxScrollback;

    Color? _curFg, _curBg;
    bool _bold, _dim, _italic, _underline, _reverse;
    readonly StringBuilder _esc = new();
    int _escState; // 0 = normal, 1 = ESC, 2 = CSI, 3 = OSC

    public VtTerminalBuffer(int cols = 100, int rows = 24, int maxScrollback = 2000)
    {
        _maxScrollback = maxScrollback;
        Resize(cols, rows);
    }

    static List<VtCell> BlankLine(int cols)
    {
        var l = new List<VtCell>(cols);
        for (int i = 0; i < cols; i++) l.Add(new VtCell());
        return l;
    }

    public void Resize(int cols, int rows)
    {
        Cols = Math.Max(20, cols);
        Rows = Math.Max(4, rows);
        while (_screen.Count < Rows) _screen.Add(BlankLine(Cols));
        while (_screen.Count > Rows)
        {
            if (!_inAltScreen)
            {
                Scrollback.Add(_screen[0]);
                if (Scrollback.Count > _maxScrollback) Scrollback.RemoveAt(0);
            }
            _screen.RemoveAt(0);
        }
        foreach (var line in _screen)
        {
            while (line.Count < Cols) line.Add(new VtCell());
        }
        CursorRow = Math.Clamp(CursorRow, 0, Rows - 1);
        CursorCol = Math.Clamp(CursorCol, 0, Cols - 1);
    }

    public void ClearAll()
    {
        Scrollback.Clear();
        for (int r = 0; r < Rows; r++) _screen[r] = BlankLine(Cols);
        CursorRow = 0;
        CursorCol = 0;
    }

    public void Feed(string text)
    {
        foreach (char ch in text)
        {
            if (_escState == 1)
            {
                if (ch == '[') { _esc.Clear(); _escState = 2; }
                else if (ch == ']') { _esc.Clear(); _escState = 3; }
                else if (ch == '7') { _savedRow = CursorRow; _savedCol = CursorCol; _escState = 0; }
                else if (ch == '8') { CursorRow = Math.Clamp(_savedRow, 0, Rows - 1); CursorCol = Math.Clamp(_savedCol, 0, Cols - 1); _escState = 0; }
                else if (ch == 'c') { ClearAll(); _curFg = _curBg = null; _bold = _dim = _italic = _underline = _reverse = false; _escState = 0; }
                else _escState = 0;
                continue;
            }
            if (_escState == 2)
            {
                if (ch >= '@' && ch <= '~')
                {
                    HandleCsi(_esc.ToString(), ch);
                    _escState = 0;
                }
                else if (_esc.Length < 128) _esc.Append(ch);
                else _escState = 0;
                continue;
            }
            if (_escState == 3)
            {
                if (ch == '\x07' || (_esc.Length > 0 && _esc[^1] == '\x1b' && ch == '\\'))
                    _escState = 0;
                else if (_esc.Length < 512) _esc.Append(ch);
                else _escState = 0;
                continue;
            }

            switch (ch)
            {
                case '\x1b': _escState = 1; break;
                case '\r': CursorCol = 0; break;
                case '\n': LineFeed(); break;
                case '\b': if (CursorCol > 0) CursorCol--; break;
                case '\t':
                    int nextTab = ((CursorCol / 8) + 1) * 8;
                    CursorCol = Math.Min(Cols - 1, nextTab);
                    break;
                case '\x07': break;
                default:
                    if (ch >= ' ') PutChar(ch);
                    break;
            }
        }
    }

    void LineFeed()
    {
        if (CursorRow < Rows - 1) { CursorRow++; return; }
        if (!_inAltScreen)
        {
            Scrollback.Add(_screen[0]);
            if (Scrollback.Count > _maxScrollback) Scrollback.RemoveAt(0);
        }
        _screen.RemoveAt(0);
        _screen.Add(BlankLine(Cols));
    }

    void PutChar(char ch)
    {
        if (CursorCol >= Cols)
        {
            CursorCol = 0;
            LineFeed();
        }
        var line = _screen[CursorRow];
        while (line.Count <= CursorCol) line.Add(new VtCell());
        var cell = line[CursorCol];
        cell.Ch = ch;
        cell.Fg = _reverse ? _curBg : _curFg;
        cell.Bg = _reverse ? _curFg : _curBg;
        cell.Bold = _bold;
        cell.Dim = _dim;
        cell.Italic = _italic;
        cell.Underline = _underline;
        CursorCol++;
    }

    void HandleCsi(string seq, char cmd)
    {
        bool priv = seq.StartsWith('?');
        var clean = priv ? seq[1..] : seq;
        var parts = clean.Length == 0 ? Array.Empty<int>() : clean.Split(';').Select(s => int.TryParse(s, out int n) ? n : 0).ToArray();
        int P(int i, int def = 1) => i < parts.Length && parts[i] > 0 ? parts[i] : def;
        int P0(int i, int def = 0) => i < parts.Length ? parts[i] : def;

        if (priv)
        {
            int code = P0(0, 0);
            if (code is 1049 or 1047 or 47)
            {
                if (cmd == 'h' && !_inAltScreen)
                {
                    _altScreen = _screen;
                    _screen = Enumerable.Range(0, Rows).Select(_ => BlankLine(Cols)).ToList();
                    _inAltScreen = true;
                    CursorRow = 0; CursorCol = 0;
                }
                else if (cmd == 'l' && _inAltScreen && _altScreen != null)
                {
                    _screen = _altScreen;
                    _altScreen = null;
                    _inAltScreen = false;
                }
            }
            return;
        }

        switch (cmd)
        {
            case 'A': CursorRow = Math.Max(0, CursorRow - P(0)); break;
            case 'B': CursorRow = Math.Min(Rows - 1, CursorRow + P(0)); break;
            case 'C': CursorCol = Math.Min(Cols - 1, CursorCol + P(0)); break;
            case 'D': CursorCol = Math.Max(0, CursorCol - P(0)); break;
            case 'G': CursorCol = Math.Clamp(P(0) - 1, 0, Cols - 1); break;
            case 'H':
            case 'f':
                CursorRow = Math.Clamp(P(0) - 1, 0, Rows - 1);
                CursorCol = Math.Clamp(P(1) - 1, 0, Cols - 1);
                break;
            case 'J':
                int jm = P0(0, 0);
                if (jm == 2 || jm == 3)
                {
                    for (int r = 0; r < Rows; r++) _screen[r] = BlankLine(Cols);
                    if (jm == 3) Scrollback.Clear();
                    CursorRow = 0; CursorCol = 0;
                }
                else if (jm == 0)
                {
                    for (int c = CursorCol; c < _screen[CursorRow].Count; c++) _screen[CursorRow][c] = new VtCell();
                    for (int r = CursorRow + 1; r < Rows; r++) _screen[r] = BlankLine(Cols);
                }
                break;
            case 'K':
                int km = P0(0, 0);
                var line = _screen[CursorRow];
                if (km == 0) { for (int c = CursorCol; c < line.Count; c++) line[c] = new VtCell(); }
                else if (km == 1) { for (int c = 0; c <= Math.Min(CursorCol, line.Count - 1); c++) line[c] = new VtCell(); }
                else if (km == 2) _screen[CursorRow] = BlankLine(Cols);
                break;
            case 'm':
                ApplySgr(parts);
                break;
        }
    }

    static readonly Color[] Ansi16 =
    {
        Color.Parse("#1E1E1E"), Color.Parse("#E06C75"), Color.Parse("#98C379"), Color.Parse("#E5C07B"),
        Color.Parse("#61AFEF"), Color.Parse("#C678DD"), Color.Parse("#56B6C2"), Color.Parse("#ABB2BF"),
        Color.Parse("#5C6370"), Color.Parse("#FF7A85"), Color.Parse("#A9DC76"), Color.Parse("#FFD866"),
        Color.Parse("#78DCE8"), Color.Parse("#AB9DF2"), Color.Parse("#78DCE8"), Color.Parse("#FFFFFF")
    };

    static Color Color256(int n)
    {
        if (n < 16) return Ansi16[Math.Clamp(n, 0, 15)];
        if (n < 232)
        {
            int idx = n - 16;
            int r = idx / 36, g = (idx % 36) / 6, b = idx % 6;
            static byte C(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return Color.FromRgb(C(r), C(g), C(b));
        }
        byte gray = (byte)(8 + (n - 232) * 10);
        return Color.FromRgb(gray, gray, gray);
    }

    void ApplySgr(int[] p)
    {
        if (p.Length == 0) { _curFg = _curBg = null; _bold = _dim = _italic = _underline = _reverse = false; return; }
        for (int i = 0; i < p.Length; i++)
        {
            int v = p[i];
            if (v == 0) { _curFg = _curBg = null; _bold = _dim = _italic = _underline = _reverse = false; }
            else if (v == 1) _bold = true;
            else if (v == 2) _dim = true;
            else if (v == 3) _italic = true;
            else if (v == 4) _underline = true;
            else if (v == 7) _reverse = true;
            else if (v == 22) { _bold = false; _dim = false; }
            else if (v == 23) _italic = false;
            else if (v == 24) _underline = false;
            else if (v == 27) _reverse = false;
            else if (v is >= 30 and <= 37) _curFg = Ansi16[v - 30];
            else if (v == 39) _curFg = null;
            else if (v is >= 40 and <= 47) _curBg = Ansi16[v - 40];
            else if (v == 49) _curBg = null;
            else if (v is >= 90 and <= 97) _curFg = Ansi16[v - 90 + 8];
            else if (v is >= 100 and <= 107) _curBg = Ansi16[v - 100 + 8];
            else if (v is 38 or 48)
            {
                bool fg = v == 38;
                if (i + 2 < p.Length && p[i + 1] == 5)
                {
                    var c = Color256(p[i + 2]);
                    if (fg) _curFg = c; else _curBg = c;
                    i += 2;
                }
                else if (i + 4 < p.Length && p[i + 1] == 2)
                {
                    var c = Color.FromRgb((byte)Math.Clamp(p[i + 2], 0, 255), (byte)Math.Clamp(p[i + 3], 0, 255), (byte)Math.Clamp(p[i + 4], 0, 255));
                    if (fg) _curFg = c; else _curBg = c;
                    i += 4;
                }
            }
        }
    }

    public List<List<VtCell>> AllVisibleLines()
    {
        var all = new List<List<VtCell>>(Scrollback.Count + _screen.Count);
        if (!_inAltScreen) all.AddRange(Scrollback);
        all.AddRange(_screen);
        return all;
    }
}

public sealed class LinuxTerminalSession
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "bash";
    public string Shell { get; set; } = "bash";
    public string WorkingDir { get; set; } = "";
    public Process Proc { get; set; }
    public VtTerminalBuffer Vt { get; } = new();
    public StringBuilder CleanOutput { get; } = new();
    public bool IsRunning => Proc is { HasExited: false };
    public event Action<string> CleanOutputAppended;
    public event Action ScreenUpdated;

    static readonly Regex StripAnsi = new(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[()][A-Za-z0-9]|[@-Z\\-_])", RegexOptions.Compiled);

    public void AppendRaw(string raw, int maxChars = 200_000)
    {
        lock (Vt) Vt.Feed(raw);
        var clean = StripAnsi.Replace(raw, "").Replace("\r", "");
        if (clean.Length > 0)
        {
            lock (CleanOutput)
            {
                CleanOutput.Append(clean);
                if (CleanOutput.Length > maxChars) CleanOutput.Remove(0, CleanOutput.Length - (maxChars * 3 / 5));
            }
            CleanOutputAppended?.Invoke(clean);
        }
        ScreenUpdated?.Invoke();
    }

    public void WriteBytes(byte[] data)
    {
        if (!IsRunning || data == null || data.Length == 0) return;
        try
        {
            var s = Proc.StandardInput.BaseStream;
            s.Write(data, 0, data.Length);
            s.Flush();
        }
        catch { }
    }

    public void WriteText(string text) => WriteBytes(Encoding.UTF8.GetBytes(text));
}

public sealed class LinuxTerminalPanel : Border, ITerminalHost
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly ConcurrentDictionary<string, LinuxTerminalSession> _sessions = new();
    readonly StackPanel _tabBar = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly ComboBox _shellPick = new() { Width = 96, FontSize = 11.5, Padding = new Thickness(6, 2) };
    readonly SelectableTextBlock _screen = new()
    {
        FontFamily = CTheme.Mono, FontSize = 13, TextWrapping = TextWrapping.NoWrap,
        Padding = new Thickness(10, 8), Focusable = true
    };
    readonly ScrollViewer _scroll;
    readonly TextBlock _status = new() { FontSize = 11.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _renderTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    LinuxTerminalSession _active;
    bool _dirtyRender;

    public event Action CloseRequested;

    public LinuxTerminalPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;
        CTheme.Bind(this, Border.BackgroundProperty, "TerminalBg");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(0, 1, 0, 0);

        CTheme.Bind(_screen, TextBlock.ForegroundProperty, "Text");

        var shells = new List<string>();
        if (File.Exists("/bin/zsh") || File.Exists("/usr/bin/zsh")) shells.Add("zsh");
        if (File.Exists("/bin/bash") || File.Exists("/usr/bin/bash")) shells.Add("bash");
        if (File.Exists("/bin/sh")) shells.Add("sh");
        _shellPick.ItemsSource = shells;
        var defShell = _settings.Terminal.DefaultShell;
        _shellPick.SelectedItem = shells.FirstOrDefault(s => string.Equals(s, defShell, StringComparison.OrdinalIgnoreCase)) ?? shells.FirstOrDefault();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var top = new DockPanel { Margin = new Thickness(8, 5) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        btns.Children.Add(_shellPick);
        var addTab = new Button { Content = "+ Tab", FontSize = 11.5, Padding = new Thickness(8, 3) };
        addTab.Click += (_, _) => NewTab();
        var stopBtn = new Button { Content = "Stop", FontSize = 11.5, Padding = new Thickness(8, 3) };
        stopBtn.Click += (_, _) => StopActive();
        var clr = new Button { Content = "Clear", FontSize = 11.5, Padding = new Thickness(8, 3) };
        clr.Click += (_, _) => ClearActive();
        var rst = new Button { Content = "Restart", FontSize = 11.5, Padding = new Thickness(8, 3) };
        rst.Click += (_, _) => RestartActive();
        var cls = new Button { Content = "✕", FontSize = 11.5, Padding = new Thickness(8, 3) };
        cls.Click += (_, _) => CloseRequested?.Invoke();
        btns.Children.Add(addTab); btns.Children.Add(stopBtn); btns.Children.Add(clr); btns.Children.Add(rst); btns.Children.Add(cls);
        DockPanel.SetDock(btns, Dock.Right);
        top.Children.Add(btns);

        var leftTop = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        leftTop.Children.Add(_tabBar);
        leftTop.Children.Add(_status);
        top.Children.Add(leftTop);

        var topBar = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = top };
        CTheme.Bind(topBar, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(topBar, Border.BorderBrushProperty, "Border");
        Grid.SetRow(topBar, 0); root.Children.Add(topBar);

        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _screen,
            Focusable = true
        };
        CTheme.Bind(_scroll, ScrollViewer.BackgroundProperty, "TerminalBg");
        _scroll.PointerPressed += (_, _) => _screen.Focus();
        _scroll.SizeChanged += (_, _) => ResizeActivePty();

        _screen.TextInput += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Text)) return;
            var s = EnsureTab();
            s.WriteText(e.Text);
            e.Handled = true;
        };
        _screen.KeyDown += OnTerminalKeyDown;

        _renderTimer.Tick += (_, _) =>
        {
            if (!_dirtyRender) return;
            _dirtyRender = false;
            RenderScreen();
        };
        _renderTimer.Start();

        Grid.SetRow(_scroll, 1); root.Children.Add(_scroll);
        Child = root;
        ApplySettings();
        ThemeManager.ThemeChanged += ApplySettings;
    }

    async void OnTerminalKeyDown(object sender, KeyEventArgs e)
    {
        var s = _active;
        if (s == null) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && shift && e.Key == Key.V)
        {
            e.Handled = true;
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb && await cb.GetTextAsync() is { Length: > 0 } txt)
                s.WriteText(txt);
            return;
        }
        if (ctrl && shift && e.Key == Key.C)
        {
            e.Handled = true;
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb && !string.IsNullOrEmpty(_screen.SelectedText))
                await cb.SetTextAsync(_screen.SelectedText);
            return;
        }
        if (ctrl && e.Key is >= Key.A and <= Key.Z)
        {
            e.Handled = true;
            byte code = (byte)(e.Key - Key.A + 1);
            s.WriteBytes(new[] { code });
            return;
        }

        string seq = e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => "\t",
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Delete => "\x1b[3~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            _ => null
        };
        if (seq != null)
        {
            e.Handled = true;
            s.WriteText(seq);
        }
    }

    (ushort cols, ushort rows) ComputeGridSize()
    {
        double w = Math.Max(300, _scroll.Bounds.Width - 24);
        double h = Math.Max(100, _scroll.Bounds.Height - 16);
        double charW = Math.Max(6.0, _screen.FontSize * 0.6);
        double lineH = Math.Max(12.0, _screen.FontSize * 1.35);
        return ((ushort)Math.Clamp((int)(w / charW), 40, 240), (ushort)Math.Clamp((int)(h / lineH), 6, 100));
    }

    void ResizeActivePty()
    {
        if (_active == null) return;
        var (cols, rows) = ComputeGridSize();
        lock (_active.Vt) _active.Vt.Resize(cols, rows);
        _dirtyRender = true;
    }

    public void ApplySettings()
    {
        var fs = Math.Clamp(_settings.Terminal.FontSize, 9, 22);
        _screen.FontSize = fs;
        if (!string.IsNullOrWhiteSpace(_settings.Terminal.FontFamily) &&
            !_settings.Terminal.FontFamily.Contains("Cascadia", StringComparison.OrdinalIgnoreCase) &&
            !_settings.Terminal.FontFamily.Contains("Consolas", StringComparison.OrdinalIgnoreCase))
        {
            try { _screen.FontFamily = new FontFamily(_settings.Terminal.FontFamily + ", Noto Sans Mono, DejaVu Sans Mono, monospace"); }
            catch { _screen.FontFamily = CTheme.Mono; }
        }
        else
        {
            _screen.FontFamily = CTheme.Mono;
        }
        Opacity = Math.Clamp(_settings.Terminal.BackgroundOpacity, 0.5, 1.0);
        if (_shellPick.ItemsSource is IEnumerable<string> list)
        {
            var match = list.FirstOrDefault(s => string.Equals(s, _settings.Terminal.DefaultShell, StringComparison.OrdinalIgnoreCase));
            if (match != null) _shellPick.SelectedItem = match;
        }
        ResizeActivePty();
    }

    public void OnNewChatSession()
    {
        if (_settings.Terminal.ClearOnNewSession) ClearActive();
    }

    public LinuxTerminalSession NewTab() => CreateTab(ResolveWorkDir(), _shellPick.SelectedItem as string);

    string ResolveWorkDir()
    {
        var d = !string.IsNullOrWhiteSpace(_settings.Terminal.DefaultWorkingDir) && Directory.Exists(_settings.Terminal.DefaultWorkingDir)
            ? _settings.Terminal.DefaultWorkingDir
            : _getWorkspace();
        if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d))
            d = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return d;
    }

    void ClearActive()
    {
        if (_active == null) return;
        lock (_active.Vt) _active.Vt.ClearAll();
        lock (_active.CleanOutput) _active.CleanOutput.Clear();
        _active.WriteText("\x0c");
        _dirtyRender = true;
    }

    public void StopActive()
    {
        if (_active == null) return;
        _active.WriteBytes(new byte[] { 0x03 }); // Ctrl+C SIGINT
    }

    void RestartActive()
    {
        if (_active == null) { NewTab(); return; }
        var s = _active;
        LinuxPty.Terminate(s.Proc);
        s.Proc = null;
        lock (s.Vt) s.Vt.ClearAll();
        StartPty(s);
        SwitchTab(s);
    }

    public void FocusInput() => Dispatcher.UIThread.Post(() => _screen.Focus());
    public LinuxTerminalSession EnsureTab() => _active is { IsRunning: true } ? _active : CreateTab(ResolveWorkDir(), _shellPick.SelectedItem as string);

    LinuxTerminalSession CreateTab(string dir, string shell = null)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) dir = ResolveWorkDir();
        shell = string.IsNullOrWhiteSpace(shell) ? _shellPick.SelectedItem as string ?? _settings.Terminal.DefaultShell : shell;
        if (string.IsNullOrWhiteSpace(shell)) shell = "bash";
        var s = new LinuxTerminalSession { WorkingDir = dir, Shell = shell, Title = $"{shell} #{_sessions.Count + 1}" };
        _sessions[s.Id] = s;
        StartPty(s);
        SwitchTab(s);
        return s;
    }

    void StartPty(LinuxTerminalSession s)
    {
        string exe = s.Shell switch
        {
            "zsh" when File.Exists("/usr/bin/zsh") => "/usr/bin/zsh",
            "zsh" when File.Exists("/bin/zsh") => "/bin/zsh",
            "sh" => "/bin/sh",
            _ => File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh"
        };
        var (cols, rows) = ComputeGridSize();
        lock (s.Vt) s.Vt.Resize(cols, rows);
        var proc = LinuxPty.Spawn(exe, s.WorkingDir, cols, rows, _settings.Terminal.EnvironmentVars);
        s.Proc = proc;
        s.ScreenUpdated += () =>
        {
            if (_active == s) _dirtyRender = true;
        };

        _ = Task.Run(() =>
        {
            var buf = new byte[4096];
            var dec = Encoding.UTF8.GetDecoder();
            var charBuf = new char[4096];
            int maxChars = Math.Clamp(_settings.Terminal.ScrollbackLines, 200, 50_000) * 120;
            var stream = proc.StandardOutput.BaseStream;
            while (true)
            {
                int n;
                try { n = stream.Read(buf, 0, buf.Length); }
                catch { break; }
                if (n <= 0) break;
                int cc = dec.GetChars(buf, 0, n, charBuf, 0, flush: false);
                if (cc > 0) s.AppendRaw(new string(charBuf, 0, cc), maxChars);
            }
            s.AppendRaw("\n[Process exited]\n", maxChars);
            Dispatcher.UIThread.Post(() =>
            {
                if (_active == s)
                {
                    _status.Text = $"{s.WorkingDir} · exited";
                    _status.Foreground = CTheme.Red;
                }
            });
        });
    }

    void RenderScreen()
    {
        var s = _active;
        if (s == null) { _screen.Inlines?.Clear(); return; }
        List<List<VtCell>> lines;
        int curRow, curCol;
        lock (s.Vt)
        {
            lines = s.Vt.AllVisibleLines();
            curRow = s.Vt.Scrollback.Count + s.Vt.CursorRow;
            curCol = s.Vt.CursorCol;
        }

        int lastLine = lines.Count - 1;
        while (lastLine > curRow && lines[lastLine].All(c => c.Ch == ' ' && c.Bg == null))
            lastLine--;

        _screen.Inlines?.Clear();
        for (int r = 0; r <= lastLine; r++)
        {
            var line = lines[r];
            int lastNonSpace = line.Count - 1;
            while (lastNonSpace >= 0 && line[lastNonSpace].Ch == ' ' && line[lastNonSpace].Bg == null && !(r == curRow && lastNonSpace == curCol))
                lastNonSpace--;

            int end = Math.Max(lastNonSpace, r == curRow ? curCol : -1);
            var sb = new StringBuilder();
            Color? runFg = null;
            bool runBold = false, runItalic = false, runCursor = false;
            bool hasRun = false;

            void FlushRun()
            {
                if (sb.Length == 0) return;
                var run = new Run(sb.ToString())
                {
                    FontFamily = _screen.FontFamily,
                    FontWeight = runBold ? FontWeight.Bold : FontWeight.Normal,
                    FontStyle = runItalic ? FontStyle.Italic : FontStyle.Normal,
                    Foreground = runCursor ? CTheme.Bg : (runFg.HasValue ? new SolidColorBrush(runFg.Value) : CTheme.Text),
                };
                if (runCursor) run.Background = CTheme.Accent;
                _screen.Inlines?.Add(run);
                sb.Clear();
            }

            for (int c = 0; c <= end && c < line.Count; c++)
            {
                var cell = line[c];
                bool isCur = r == curRow && c == curCol;
                if (!hasRun || cell.Fg != runFg || cell.Bold != runBold || cell.Italic != runItalic || isCur != runCursor)
                {
                    FlushRun();
                    runFg = cell.Fg;
                    runBold = cell.Bold;
                    runItalic = cell.Italic;
                    runCursor = isCur;
                    hasRun = true;
                }
                sb.Append(cell.Ch == '\0' ? ' ' : cell.Ch);
            }
            FlushRun();
            if (r < lastLine) _screen.Inlines?.Add(new Run("\n"));
        }
        Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    void SwitchTab(LinuxTerminalSession s)
    {
        _active = s;
        _status.Text = s.IsRunning ? s.WorkingDir : $"{s.WorkingDir} · exited";
        _status.Foreground = s.IsRunning ? CTheme.Muted : CTheme.Red;
        _dirtyRender = true;
        RebuildTabs();
        FocusInput();
    }

    void RebuildTabs()
    {
        _tabBar.Children.Clear();
        foreach (var kv in _sessions.Values)
        {
            var tab = kv;
            bool cur = tab == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            sp.Children.Add(new TextBlock { Text = tab.Title, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            var x = new Button { Content = "✕", FontSize = 9.5, Padding = new Thickness(3, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            x.Click += (_, e) =>
            {
                e.Handled = true;
                _sessions.TryRemove(tab.Id, out var _);
                LinuxPty.Terminate(tab.Proc);
                if (_active == tab)
                {
                    _active = _sessions.Values.LastOrDefault();
                    if (_active != null) SwitchTab(_active);
                    else { _dirtyRender = true; _status.Text = ""; RebuildTabs(); }
                }
                else RebuildTabs();
            };
            sp.Children.Add(x);

            var b = new Button { Content = sp, Padding = new Thickness(8, 2), Background = cur ? CTheme.Selected : Brushes.Transparent };
            b.Click += (_, _) => SwitchTab(tab);
            _tabBar.Children.Add(b);
        }
    }

    public string AgentCreateSession(string shell, string workDir)
    {
        LinuxTerminalSession s = null;
        Dispatcher.UIThread.Invoke(() => s = CreateTab(workDir, shell));
        return $"Created {s.Shell} session '{s.Id}' in {s.WorkingDir}";
    }

    public async Task<string> AgentExecAsync(string sessionId, string command, int timeoutSec, CancellationToken ct)
    {
        LinuxTerminalSession s = null;
        Dispatcher.UIThread.Invoke(() => s = !string.IsNullOrEmpty(sessionId) && _sessions.TryGetValue(sessionId, out var f) ? f : EnsureTab());
        if (s is not { IsRunning: true }) return "Terminal not running.";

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
        s.CleanOutputAppended += Handler;
        try
        {
            s.WriteText($"{command}; echo {marker}\n");
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSec > 0 ? timeoutSec : _settings.Terminal.CommandTimeoutSeconds, 2, 600)));
            using (t.Token.Register(() => tcs.TrySetResult(false))) await tcs.Task;
        }
        finally { s.CleanOutputAppended -= Handler; }

        var raw = sb.ToString();
        int idx = raw.IndexOf(marker, StringComparison.Ordinal);
        return (idx >= 0 ? raw[..idx] : raw).Trim();
    }

    public string AgentReadOutput(string sessionId, int tailLines = 80)
    {
        LinuxTerminalSession s = !string.IsNullOrEmpty(sessionId) && _sessions.TryGetValue(sessionId, out var f) ? f : _active;
        if (s == null) return "(no active session)";
        lock (s.CleanOutput) return string.Join("\n", s.CleanOutput.ToString().Split('\n').TakeLast(Math.Clamp(tailLines, 1, 500)));
    }

    public string AgentListSessions() => _sessions.IsEmpty ? "(no sessions)" : string.Join("\n", _sessions.Values.Select(s => $"{s.Id} | {s.Shell} | running={s.IsRunning} | {s.WorkingDir}"));

    public string AgentStopSession(string sessionId)
    {
        if (_sessions.TryRemove(sessionId ?? "", out var s))
        {
            LinuxPty.Terminate(s.Proc);
            Dispatcher.UIThread.Post(RebuildTabs);
            return $"Stopped '{sessionId}'.";
        }
        return "Not found.";
    }

    public void DisposeAll()
    {
        foreach (var s in _sessions.Values) LinuxPty.Terminate(s.Proc);
    }
}
