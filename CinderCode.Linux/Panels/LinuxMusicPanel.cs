using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AgentCode.Panels;

public sealed class LinuxMusicPanel : Border, IMusicHost
{
    static readonly string[] AudioExts = { ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".opus", ".aac", ".wma" };

    [DllImport("libc")]
    static extern int kill(int pid, int sig);

    readonly List<string> _tracks = new();
    readonly TextBox _searchBox = new() { FontSize = 12, Watermark = "Filter tracks…" };
    readonly ListBox _trackList = new();
    readonly TextBlock _nowTitle = new() { FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _nowState = new() { FontSize = 11.5, Foreground = CTheme.Muted };
    readonly TextBlock _timeLabel = new() { Text = "0:00 / 0:00", FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, Value = 0, Height = 4, Margin = new Thickness(0, 4, 0, 2) };
    readonly Button _playPauseBtn;
    readonly Slider _volSlider = new() { Minimum = 0, Maximum = 100, Value = 80, Width = 110 };
    readonly TextBlock _volLabel = new() { Text = "80%", FontFamily = CTheme.Mono, FontSize = 11.5, Width = 36, VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _posTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly Stopwatch _elapsedSw = new();

    Process _proc;
    int _currentIdx = -1;
    string _currentPath = "";
    double _totalSeconds;
    bool _paused;
    bool _manualStop;
    int _volume = 80;
    int _sinkInputId = -1;

    public event Action CloseRequested;

    public LinuxMusicPanel()
    {
        CTheme.Bind(this, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), Margin = new Thickness(10) };

        // Header
        var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var rightHdr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var addBtn = SmallBtn("+ File", () => _ = AddFilesAsync());
        var scanBtn = SmallBtn("↻", () => { ScanLibrary(); RebuildList(); });
        var clsBtn = SmallBtn("✕", () => CloseRequested?.Invoke());
        rightHdr.Children.Add(addBtn); rightHdr.Children.Add(scanBtn); rightHdr.Children.Add(clsBtn);
        DockPanel.SetDock(rightHdr, Dock.Right);
        hdr.Children.Add(rightHdr);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(Icons.Accent(Icons.Music, 15));
        titleRow.Children.Add(new TextBlock { Text = "Music Player", FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        hdr.Children.Add(titleRow);
        Grid.SetRow(hdr, 0); root.Children.Add(hdr);

        // Now Playing Card
        _nowTitle.Text = "Nothing playing";
        _nowState.Text = "Pick a track or ask the AI to play music";
        var prevBtn = SmallBtn("⏮", () => Prev());
        _playPauseBtn = new Button { Content = "▶", Classes = { "primary" }, FontSize = 12, Padding = new Thickness(12, 4) };
        _playPauseBtn.Click += (_, _) => TogglePlayPause();
        var stopBtn = SmallBtn("⏹", () => Stop());
        var nextBtn = SmallBtn("⏭", () => Next());
        var randBtn = SmallBtn("🔀", () => PlayRandom());
        ToolTip.SetTip(randBtn, "Play random track");

        _volSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                _volume = (int)Math.Round(_volSlider.Value);
                _volLabel.Text = $"{_volume}%";
                ApplyLiveVolume();
            }
        };

        _posTimer.Tick += (_, _) => UpdateTimeDisplay();

        var statusRow = new DockPanel();
        DockPanel.SetDock(_timeLabel, Dock.Right);
        statusRow.Children.Add(_timeLabel);
        statusRow.Children.Add(_nowState);

        var controls = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var volRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        volRow.Children.Add(_volSlider);
        volRow.Children.Add(_volLabel);
        DockPanel.SetDock(volRow, Dock.Right);
        controls.Children.Add(volRow);
        controls.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { prevBtn, _playPauseBtn, stopBtn, nextBtn, randBtn } });

        CTheme.Bind(_progressBar, ProgressBar.ForegroundProperty, "Accent");
        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new StackPanel { Spacing = 3, Children = { _nowTitle, statusRow, _progressBar, controls } }
        };
        CTheme.Bind(card, Border.BackgroundProperty, "Card");
        CTheme.Bind(card, Border.BorderBrushProperty, "Border");
        Grid.SetRow(card, 1); root.Children.Add(card);

        // Search
        _searchBox.Margin = new Thickness(0, 0, 0, 6);
        _searchBox.TextChanged += (_, _) => RebuildList();
        Grid.SetRow(_searchBox, 2); root.Children.Add(_searchBox);

        // Track list
        CTheme.Bind(_trackList, ListBox.BackgroundProperty, "EditorBg");
        _trackList.SelectionChanged += (_, _) =>
        {
            if (_trackList.SelectedItem is TrackItem item) PlayPath(item.FullPath);
        };
        var listWrap = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = _trackList };
        CTheme.Bind(listWrap, Border.BorderBrushProperty, "Border");
        Grid.SetRow(listWrap, 3); root.Children.Add(listWrap);

        Child = root;
        ScanLibrary();
        RebuildList();
    }

    sealed class TrackItem(string fullPath)
    {
        public string FullPath { get; } = fullPath;
        public override string ToString() => Path.GetFileNameWithoutExtension(FullPath);
    }

    static Button SmallBtn(string t, Action click)
    {
        var b = new Button { Content = t, FontSize = 11.5, Padding = new Thickness(8, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    void ScanDir(string dir, int maxTotal = 5000)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || _tracks.Count >= maxTotal) return;
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
            {
                if (f.Contains("/.Trash", StringComparison.OrdinalIgnoreCase) ||
                    f.Contains("/$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase) ||
                    f.Contains("/System Volume Information", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (AudioExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                {
                    if (!_tracks.Contains(f, StringComparer.OrdinalIgnoreCase))
                        _tracks.Add(f);
                    if (_tracks.Count >= maxTotal) return;
                }
            }
        }
        catch { }
    }

    void ScanLibrary()
    {
        _tracks.Clear();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            Path.Combine(home, "Music"),
            Path.Combine(home, "Downloads"),
            "/mnt/storage"
        };
        if (Directory.Exists("/mnt"))
        {
            try { roots.AddRange(Directory.GetDirectories("/mnt")); } catch { }
        }
        var mediaDir = Path.Combine("/run/media", Environment.UserName);
        if (Directory.Exists(mediaDir))
        {
            try { roots.AddRange(Directory.GetDirectories(mediaDir)); } catch { }
        }
        foreach (var dir in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            ScanDir(dir);
        _tracks.Sort(StringComparer.OrdinalIgnoreCase);
    }

    void RebuildList()
    {
        var q = (_searchBox.Text ?? "").Trim();
        var items = _tracks
            .Where(t => q.Length == 0 || Path.GetFileName(t).Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(t => new TrackItem(t))
            .ToList();
        _trackList.ItemsSource = items;
    }

    async Task AddFilesAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add audio files", AllowMultiple = true });
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is { Length: > 0 } p && !_tracks.Contains(p, StringComparer.OrdinalIgnoreCase))
                _tracks.Add(p);
        }
        RebuildList();
        if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } first) PlayPath(first);
    }

    public void PlayPath(string pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return;
        Stop();

        _currentPath = pathOrUrl;
        _currentIdx = _tracks.FindIndex(t => string.Equals(t, pathOrUrl, StringComparison.OrdinalIgnoreCase));
        if (_currentIdx < 0 && File.Exists(pathOrUrl))
        {
            _tracks.Insert(0, pathOrUrl);
            _currentIdx = 0;
            RebuildList();
        }

        _paused = false;
        _manualStop = false;
        _sinkInputId = -1;
        _totalSeconds = 0;
        _elapsedSw.Restart();
        _posTimer.Start();
        _progressBar.Value = 0;
        _timeLabel.Text = "0:00 / --:--";
        _nowTitle.Text = Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var u) && !u.IsFile ? pathOrUrl : Path.GetFileNameWithoutExtension(pathOrUrl);
        _nowState.Text = "Playing";
        _playPauseBtn.Content = "⏸";

        _ = Task.Run(() => ProbeDuration(pathOrUrl));

        try
        {
            var psi = new ProcessStartInfo("ffplay")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-nodisp");
            psi.ArgumentList.Add("-autoexit");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("quiet");
            psi.ArgumentList.Add("-volume");
            psi.ArgumentList.Add(_volume.ToString());
            psi.ArgumentList.Add(pathOrUrl);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Exited += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_proc == proc && !_manualStop) Next();
            });
            proc.Start();
            _proc = proc;
            _ = Task.Run(async () => { await Task.Delay(350); ApplyLiveVolume(); });
        }
        catch (Exception ex)
        {
            _nowState.Text = "Error: " + ex.Message;
            _playPauseBtn.Content = "▶";
            _elapsedSw.Stop();
            _posTimer.Stop();
        }
    }

    static string FmtTime(double sec)
    {
        if (sec < 0 || double.IsNaN(sec) || double.IsInfinity(sec)) return "--:--";
        int s = (int)Math.Floor(sec);
        return $"{s / 60}:{s % 60:00}";
    }

    void UpdateTimeDisplay()
    {
        double cur = _elapsedSw.Elapsed.TotalSeconds;
        if (_totalSeconds > 0)
        {
            cur = Math.Min(cur, _totalSeconds);
            _timeLabel.Text = $"{FmtTime(cur)} / {FmtTime(_totalSeconds)}";
            _progressBar.Value = Math.Clamp(cur / _totalSeconds * 100.0, 0, 100);
        }
        else
        {
            _timeLabel.Text = $"{FmtTime(cur)} / --:--";
            _progressBar.Value = 0;
        }
    }

    void ProbeDuration(string pathOrUrl)
    {
        try
        {
            var psi = new ProcessStartInfo("ffprobe")
            {
                RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true
            };
            psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-show_entries"); psi.ArgumentList.Add("format=duration");
            psi.ArgumentList.Add("-of"); psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            psi.ArgumentList.Add(pathOrUrl);
            using var p = Process.Start(psi);
            if (p != null)
            {
                var txt = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(3000);
                if (double.TryParse(txt, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dur) && dur > 0)
                    Dispatcher.UIThread.Post(() => { if (_currentPath == pathOrUrl) { _totalSeconds = dur; UpdateTimeDisplay(); } });
            }
        }
        catch { }
    }

    void ApplyLiveVolume()
    {
        var proc = _proc;
        if (proc == null) return;
        int pid = 0;
        try { if (proc.HasExited) return; pid = proc.Id; } catch { return; }
        int vol = _volume;
        _ = Task.Run(() =>
        {
            try
            {
                var ids = new List<int>();
                var lpsi = new ProcessStartInfo("pactl", "list sink-inputs")
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
                };
                using var lp = Process.Start(lpsi);
                var outp = lp?.StandardOutput.ReadToEnd() ?? "";
                lp?.WaitForExit(1000);
                int curId = -1;
                foreach (var line in outp.Split('\n'))
                {
                    var t = line.Trim();
                    if (t.StartsWith("Sink Input #"))
                    {
                        int.TryParse(t["Sink Input #".Length..], out curId);
                    }
                    else if (curId >= 0 && (
                        t.Contains("application.name = \"ffplay\"", StringComparison.OrdinalIgnoreCase) ||
                        t.Contains("media.name = \"ffplay\"", StringComparison.OrdinalIgnoreCase) ||
                        (pid > 0 && t.Contains($"application.process.id = \"{pid}\""))))
                    {
                        if (!ids.Contains(curId)) ids.Add(curId);
                    }
                }
                foreach (var id in ids)
                {
                    _sinkInputId = id;
                    using var vp = Process.Start(new ProcessStartInfo("pactl", $"set-sink-input-volume {id} {vol}%") { UseShellExecute = false, CreateNoWindow = true });
                    vp?.WaitForExit(500);
                    using var mp = Process.Start(new ProcessStartInfo("pactl", $"set-sink-input-mute {id} {(vol == 0 ? 1 : 0)}") { UseShellExecute = false, CreateNoWindow = true });
                    mp?.WaitForExit(500);
                }
            }
            catch { }
        });
    }

    void TogglePlayPause()
    {
        if (_proc == null || _proc.HasExited)
        {
            if (!string.IsNullOrEmpty(_currentPath)) PlayPath(_currentPath);
            else if (_tracks.Count > 0) PlayPath(_tracks[0]);
            return;
        }
        _paused = !_paused;
        try { kill(_proc.Id, _paused ? 19 /* SIGSTOP */ : 18 /* SIGCONT */); } catch { }
        if (_paused) _elapsedSw.Stop();
        else _elapsedSw.Start();
        _nowState.Text = _paused ? "Paused" : "Playing";
        _playPauseBtn.Content = _paused ? "▶" : "⏸";
    }

    public void Stop()
    {
        _manualStop = true;
        _paused = false;
        _sinkInputId = -1;
        _elapsedSw.Reset();
        _posTimer.Stop();
        _progressBar.Value = 0;
        _timeLabel.Text = "0:00 / 0:00";
        if (_proc != null)
        {
            try { if (!_proc.HasExited) _proc.Kill(true); } catch { }
            try { _proc.Dispose(); } catch { }
            _proc = null;
        }
        _nowState.Text = "Stopped";
        _playPauseBtn.Content = "▶";
    }

    void Next()
    {
        if (_tracks.Count == 0) { Stop(); return; }
        int nxt = (_currentIdx + 1) % _tracks.Count;
        PlayPath(_tracks[nxt]);
    }

    void Prev()
    {
        if (_tracks.Count == 0) { Stop(); return; }
        int prv = (_currentIdx - 1 + _tracks.Count) % _tracks.Count;
        PlayPath(_tracks[prv]);
    }

    public void PlayRandom()
    {
        if (_tracks.Count == 0) ScanLibrary();
        if (_tracks.Count == 0) { _nowState.Text = "No audio files found"; return; }
        int idx = _tracks.Count == 1 ? 0 : Random.Shared.Next(_tracks.Count);
        PlayPath(_tracks[idx]);
    }

    public Task<string> AgentPlayMusicAsync(string queryOrPath)
    {
        return Dispatcher.UIThread.InvokeAsync(() =>
        {
            var q = (queryOrPath ?? "").Trim();
            if (Directory.Exists(q))
            {
                var before = _tracks.Count;
                ScanDir(q);
                RebuildList();
                var inDir = _tracks.Where(t => t.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ToList();
                if (inDir.Count == 0) return $"No audio files found in '{q}'.";
                var pick = inDir[Random.Shared.Next(inDir.Count)];
                PlayPath(pick);
                return $"Playing random track from {q}: {Path.GetFileName(pick)}";
            }
            if (string.IsNullOrEmpty(q) || q.Equals("random", StringComparison.OrdinalIgnoreCase) || q.Equals("shuffle", StringComparison.OrdinalIgnoreCase) || q.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                if (_tracks.Count == 0) ScanLibrary();
                if (_tracks.Count == 0) return "No local audio files found in ~/Music, ~/Downloads, or /mnt/storage.";
                var pick = _tracks[Random.Shared.Next(_tracks.Count)];
                PlayPath(pick);
                return $"Playing random track: {Path.GetFileName(pick)} ({pick})";
            }
            if (File.Exists(q) || (Uri.TryCreate(q, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")))
            {
                PlayPath(q);
                return $"Playing: {q}";
            }
            if (_tracks.Count == 0) ScanLibrary();
            var matches = _tracks.Where(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count > 0)
            {
                var pick = matches[Random.Shared.Next(matches.Count)];
                PlayPath(pick);
                return $"Playing: {Path.GetFileName(pick)} ({pick})";
            }
            return $"No track matching '{q}' found in ~/Music, ~/Downloads, or /mnt/storage ({_tracks.Count} tracks indexed).";
        }).GetTask();
    }

    public string AgentMusicControl(string action, int? volume = null)
    {
        return Dispatcher.UIThread.Invoke(() =>
        {
            switch ((action ?? "status").ToLowerInvariant())
            {
                case "pause":
                    if (_proc is { HasExited: false } && !_paused) TogglePlayPause();
                    return $"State: {_nowState.Text} ({_nowTitle.Text})";
                case "resume":
                case "play":
                    if (_proc is { HasExited: false } && _paused) TogglePlayPause();
                    else if (_proc == null || _proc.HasExited) TogglePlayPause();
                    return $"State: {_nowState.Text} ({_nowTitle.Text})";
                case "stop":
                    Stop();
                    return "Music stopped.";
                case "next":
                    Next();
                    return $"Now playing: {_nowTitle.Text}";
                case "prev":
                    Prev();
                    return $"Now playing: {_nowTitle.Text}";
                case "volume":
                    if (volume.HasValue)
                    {
                        _volume = Math.Clamp(volume.Value, 0, 100);
                        _volSlider.Value = _volume;
                        _volLabel.Text = $"{_volume}%";
                        ApplyLiveVolume();
                    }
                    return $"Volume: {_volume}%";
                case "list":
                    if (_tracks.Count == 0) ScanLibrary();
                    return _tracks.Count == 0
                        ? "No tracks found in ~/Music or ~/Downloads."
                        : string.Join("\n", _tracks.Take(30).Select(Path.GetFileName));
                default:
                    return $"{_nowState.Text}: {_nowTitle.Text} (Volume {_volume}%)";
            }
        });
    }

    public void DisposeAll() => Stop();
}
