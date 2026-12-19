using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AgentCode.Panels;

public sealed class LinuxEditorTab
{
    public string FilePath { get; set; } = "";
    public string Title => string.IsNullOrEmpty(FilePath) ? "untitled" : Path.GetFileName(FilePath);
    public string Text { get; set; } = "";
    public string DiskText { get; set; } = "";
    public string BeforeText { get; set; }
    public string ViewMode { get; set; } = "Edit"; // "Edit" | "Syntax" | "Diff"
    public bool Dirty => Text != DiskText;
}

public sealed class LinuxEditorPanel : Border
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly TextBox _findBox = new() { Width = 170, FontSize = 12, Padding = new Thickness(7, 3), Watermark = "Quick open file…" };
    readonly ListBox _fileList = new() { MaxHeight = 160, IsVisible = false };
    readonly TextBox _lineNumbers = new()
    {
        IsReadOnly = true, BorderThickness = new Thickness(0), IsHitTestVisible = false,
        TextAlignment = TextAlignment.Right, Padding = new Thickness(6, 8, 8, 8), Width = 46,
        VerticalAlignment = VerticalAlignment.Stretch
    };
    readonly TextBox _editor = new()
    {
        AcceptsReturn = true, BorderThickness = new Thickness(0), Padding = new Thickness(8),
        TextWrapping = TextWrapping.NoWrap
    };
    readonly TextBlock _statusBar = new() { FontSize = 11.5, Foreground = CTheme.Muted, Margin = new Thickness(8, 3) };
    readonly ScrollViewer _syntaxScroll = new() { IsVisible = false };
    readonly StackPanel _syntaxStack = new() { Spacing = 1, Margin = new Thickness(8) };
    readonly ScrollViewer _diffScroll = new() { IsVisible = false };
    readonly StackPanel _diffStack = new() { Spacing = 1, Margin = new Thickness(8) };
    readonly Grid _edGrid = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
    readonly Button _editBtn, _syntaxBtn, _diffBtn, _splitBtn;
    readonly List<LinuxEditorTab> _tabs = new();
    readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromMilliseconds(900) };
    LinuxEditorTab _active;
    bool _updating;
    bool _splitView;

    public event Action CloseRequested;

    public LinuxEditorPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;

        CTheme.Bind(this, Border.BackgroundProperty, "EditorBg");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };

        var bar = new DockPanel { Margin = new Thickness(6, 4) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _findBox.TextChanged += (_, _) => UpdateSearch();
        _findBox.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _findBox.Text = ""; _fileList.IsVisible = false; } };

        var saveBtn = SmallBtn("Save", () => _ = SaveActiveAsync());
        _editBtn = SmallBtn("Edit", () => SetViewMode("Edit"));
        _syntaxBtn = SmallBtn("Syntax", () => SetViewMode("Syntax"));
        _diffBtn = SmallBtn("Diff", () => SetViewMode("Diff"));
        _splitBtn = SmallBtn("Split", ToggleSplit);
        var closeBtn = SmallBtn("✕", () => CloseRequested?.Invoke());
        right.Children.Add(_findBox);
        right.Children.Add(_editBtn);
        right.Children.Add(_syntaxBtn);
        right.Children.Add(_diffBtn);
        right.Children.Add(_splitBtn);
        right.Children.Add(saveBtn);
        right.Children.Add(closeBtn);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = _tabStrip
        });

        var barWrap = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        CTheme.Bind(barWrap, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(barWrap, Border.BorderBrushProperty, "Border");
        Grid.SetRow(barWrap, 0); root.Children.Add(barWrap);

        CTheme.Bind(_fileList, ListBox.BackgroundProperty, "Card");
        _fileList.SelectionChanged += (_, _) =>
        {
            if (_fileList.SelectedItem is string rel)
            {
                OpenFile(Path.Combine(_getWorkspace() ?? "", rel));
                _findBox.Text = "";
                _fileList.IsVisible = false;
            }
        };
        Grid.SetRow(_fileList, 1); root.Children.Add(_fileList);

        _lineNumbers.FontFamily = CTheme.Mono;
        _lineNumbers.FontSize = Math.Clamp(_settings.Editor.FontSize, 10, 22);
        CTheme.Bind(_lineNumbers, TextBox.BackgroundProperty, "SideBg");
        CTheme.Bind(_lineNumbers, TextBox.ForegroundProperty, "Muted");

        _editor.FontFamily = CTheme.Mono;
        _editor.FontSize = Math.Clamp(_settings.Editor.FontSize, 10, 22);
        _editor.TextWrapping = _settings.Editor.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        CTheme.Bind(_editor, TextBox.BackgroundProperty, "EditorBg");
        CTheme.Bind(_editor, TextBox.ForegroundProperty, "Text");

        _editor.TextChanged += (_, _) =>
        {
            if (_updating || _active == null) return;
            _active.Text = _editor.Text ?? "";
            UpdateLineNumbers();
            UpdateStatus();
            RebuildTabs();
            if (_active.ViewMode == "Syntax" || _splitView) RenderSyntax();
            if (_active.ViewMode == "Diff" || _splitView) RenderDiff();
            if (_settings.Editor.AutoSave) { _autoSave.Stop(); _autoSave.Start(); }
        };
        _editor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { e.Handled = true; _ = SaveActiveAsync(); }
            else if (e.Key == Key.Tab && _settings.Editor.InsertSpaces)
            {
                e.Handled = true;
                var spaces = new string(' ', Math.Clamp(_settings.Editor.TabSize, 1, 8));
                int idx = Math.Clamp(_editor.CaretIndex, 0, _editor.Text?.Length ?? 0);
                var txt = _editor.Text ?? "";
                _editor.Text = txt.Insert(idx, spaces);
                _editor.CaretIndex = idx + spaces.Length;
            }
        };
        _editor.PropertyChanged += (_, e) => { if (e.Property == TextBox.CaretIndexProperty) UpdateStatus(); };
        _autoSave.Tick += (_, _) => { _autoSave.Stop(); if (_active?.Dirty == true) _ = SaveActiveAsync(); };

        Grid.SetColumn(_lineNumbers, 0);
        Grid.SetColumn(_editor, 1);
        _edGrid.Children.Add(_lineNumbers);
        _edGrid.Children.Add(_editor);

        _syntaxScroll.Content = _syntaxStack;
        _diffScroll.Content = _diffStack;
        CTheme.Bind(_syntaxScroll, ScrollViewer.BackgroundProperty, "EditorBg");
        CTheme.Bind(_diffScroll, ScrollViewer.BackgroundProperty, "EditorBg");

        var centerHost = new Grid { RowDefinitions = new RowDefinitions("*,*") };
        Grid.SetRow(_edGrid, 0); Grid.SetRowSpan(_edGrid, 2);
        Grid.SetRow(_syntaxScroll, 0); Grid.SetRowSpan(_syntaxScroll, 2);
        Grid.SetRow(_diffScroll, 0); Grid.SetRowSpan(_diffScroll, 2);
        centerHost.Children.Add(_edGrid);
        centerHost.Children.Add(_syntaxScroll);
        centerHost.Children.Add(_diffScroll);
        Grid.SetRow(centerHost, 2); root.Children.Add(centerHost);

        var stWrap = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _statusBar };
        CTheme.Bind(stWrap, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(stWrap, Border.BorderBrushProperty, "Border");
        Grid.SetRow(stWrap, 3); root.Children.Add(stWrap);

        _statusBar.Text = "Quick-open a workspace file or click Review on a changed file";
        Child = root;
        _splitView = string.Equals(_settings.Editor.DefaultLayout, "Split", StringComparison.OrdinalIgnoreCase);
        ApplySettings();
    }

    static Button SmallBtn(string t, Action click)
    {
        var b = new Button { Content = t, FontSize = 11.5, Padding = new Thickness(8, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    public void FocusSearch() => Dispatcher.UIThread.Post(() => _findBox.Focus());
    public void SaveActive() => _ = SaveActiveAsync();

    public void ApplySettings()
    {
        var fs = Math.Clamp(_settings.Editor.FontSize, 10, 22);
        _editor.FontSize = _lineNumbers.FontSize = fs;
        if (!string.IsNullOrWhiteSpace(_settings.Editor.FontFamily))
        {
            try
            {
                var ff = new FontFamily(_settings.Editor.FontFamily + ", JetBrains Mono, DejaVu Sans Mono, monospace");
                _editor.FontFamily = _lineNumbers.FontFamily = ff;
            }
            catch { }
        }
        _editor.TextWrapping = _settings.Editor.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _lineNumbers.IsVisible = _settings.Editor.ShowLineNumbers;
        UpdateStatus();
    }

    void SetViewMode(string mode)
    {
        if (_active != null) _active.ViewMode = mode;
        ApplyViewMode();
    }

    void ToggleSplit()
    {
        _splitView = !_splitView;
        ApplyViewMode();
    }

    void ApplyViewMode()
    {
        var mode = _active?.ViewMode ?? "Edit";
        _editBtn.Background = mode == "Edit" ? CTheme.Selected : Brushes.Transparent;
        _syntaxBtn.Background = mode == "Syntax" ? CTheme.Selected : Brushes.Transparent;
        _diffBtn.Background = mode == "Diff" ? CTheme.Selected : Brushes.Transparent;
        _splitBtn.Background = _splitView ? CTheme.Selected : Brushes.Transparent;

        if (_splitView)
        {
            _edGrid.IsVisible = true;
            Grid.SetRow(_edGrid, 0); Grid.SetRowSpan(_edGrid, 1);
            _syntaxScroll.IsVisible = mode == "Syntax";
            _diffScroll.IsVisible = mode != "Syntax";
            Grid.SetRow(_syntaxScroll, 1); Grid.SetRowSpan(_syntaxScroll, 1);
            Grid.SetRow(_diffScroll, 1); Grid.SetRowSpan(_diffScroll, 1);
            if (_syntaxScroll.IsVisible) RenderSyntax();
            if (_diffScroll.IsVisible) RenderDiff();
        }
        else
        {
            Grid.SetRow(_edGrid, 0); Grid.SetRowSpan(_edGrid, 2);
            Grid.SetRow(_syntaxScroll, 0); Grid.SetRowSpan(_syntaxScroll, 2);
            Grid.SetRow(_diffScroll, 0); Grid.SetRowSpan(_diffScroll, 2);
            _edGrid.IsVisible = mode == "Edit";
            _syntaxScroll.IsVisible = mode == "Syntax";
            _diffScroll.IsVisible = mode == "Diff";
            if (mode == "Syntax") RenderSyntax();
            else if (mode == "Diff") RenderDiff();
        }
    }

    public void OpenReviewDiff(string path, string beforeText, string afterText)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var full = Path.GetFullPath(path);
        var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, full, StringComparison.Ordinal));
        if (existing != null)
        {
            existing.BeforeText = beforeText;
            existing.Text = afterText ?? existing.Text;
            existing.ViewMode = "Diff";
            SelectTab(existing);
            return;
        }
        var tab = new LinuxEditorTab
        {
            FilePath = full, Text = afterText ?? "", DiskText = File.Exists(full) ? File.ReadAllText(full, Encoding.UTF8) : (afterText ?? ""),
            BeforeText = beforeText, ViewMode = "Diff"
        };
        _tabs.Add(tab);
        SelectTab(tab);
    }

    void RenderSyntax()
    {
        _syntaxStack.Children.Clear();
        if (_active == null) return;
        var lines = (_active.Text ?? "").Split('\n');
        for (int i = 0; i < Math.Min(lines.Length, 2000); i++)
        {
            var ln = lines[i].TrimEnd('\r');
            var trimmed = ln.TrimStart();
            IBrush fg = CTheme.Text;
            if (trimmed.StartsWith("//") || trimmed.StartsWith("#") || trimmed.StartsWith("--")) fg = CTheme.Green;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new TextBlock { Text = $"{i + 1,4}", FontFamily = CTheme.Mono, FontSize = _editor.FontSize, Foreground = CTheme.Muted });
            row.Children.Add(new SelectableTextBlock { Text = ln, FontFamily = CTheme.Mono, FontSize = _editor.FontSize, Foreground = fg });
            _syntaxStack.Children.Add(row);
        }
    }

    void RenderDiff()
    {
        _diffStack.Children.Clear();
        if (_active == null) return;
        var before = (_active.BeforeText ?? _active.DiskText ?? "").Replace("\r\n", "\n").Split('\n');
        var after = (_active.Text ?? "").Replace("\r\n", "\n").Split('\n');
        var bSet = new HashSet<string>(before);
        var aSet = new HashSet<string>(after);
        foreach (var l in before.Where(x => !aSet.Contains(x)).Take(400))
            _diffStack.Children.Add(new Border { Background = CTheme.DiffDel, Padding = new Thickness(6, 1), Child = new SelectableTextBlock { Text = "- " + l, FontFamily = CTheme.Mono, FontSize = _editor.FontSize, Foreground = CTheme.Red } });
        foreach (var l in after.Take(600))
        {
            bool added = !bSet.Contains(l);
            _diffStack.Children.Add(new Border { Background = added ? CTheme.DiffAdd : Brushes.Transparent, Padding = new Thickness(6, 1), Child = new SelectableTextBlock { Text = (added ? "+ " : "  ") + l, FontFamily = CTheme.Mono, FontSize = _editor.FontSize, Foreground = added ? CTheme.Green : CTheme.Text } });
        }
    }

    void UpdateStatus()
    {
        if (_active == null)
        {
            _statusBar.Text = "Quick-open a workspace file or click Review on a changed file";
            return;
        }
        var txt = _editor.Text ?? "";
        int caret = Math.Clamp(_editor.CaretIndex, 0, txt.Length);
        int line = 1, col = 1;
        for (int i = 0; i < caret; i++)
        {
            if (txt[i] == '\n') { line++; col = 1; }
            else col++;
        }
        var indent = _settings.Editor.InsertSpaces ? $"Spaces: {_settings.Editor.TabSize}" : $"Tabs: {_settings.Editor.TabSize}";
        var enc = (_settings.Editor.FileEncoding ?? "utf-8").ToUpperInvariant();
        _statusBar.Text = $"{_active.FilePath}  ·  Ln {line}, Col {col}  ·  {indent}  ·  {enc}";
    }

    public void OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var full = Path.GetFullPath(path);
        var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, full, StringComparison.Ordinal));
        if (existing != null) { SelectTab(existing); return; }

        try
        {
            var info = new FileInfo(full);
            if (info.Length > 2 * 1024 * 1024) { _statusBar.Text = $"File too large to open cleanly ({info.Length / 1024} KB)"; return; }
            var text = File.ReadAllText(full, Encoding.UTF8);
            var tab = new LinuxEditorTab { FilePath = full, Text = text, DiskText = text };
            _tabs.Add(tab);
            SelectTab(tab);
        }
        catch (Exception ex) { _statusBar.Text = "Open failed: " + ex.Message; }
    }

    void SelectTab(LinuxEditorTab tab)
    {
        _active = tab;
        _updating = true;
        _editor.Text = tab.Text;
        _updating = false;
        UpdateLineNumbers();
        RebuildTabs();
        ApplyViewMode();
        UpdateStatus();
    }

    async Task SaveActiveAsync()
    {
        if (_active == null || string.IsNullOrEmpty(_active.FilePath)) return;
        try
        {
            if (_settings.Editor.ConfirmFileModifications && _active.Dirty)
            {
                var owner = TopLevel.GetTopLevel(this) as Window;
                if (!await PopUi.ConfirmAsync(owner, "Confirm Save", $"Save changes to {Path.GetFileName(_active.FilePath)}?"))
                    return;
            }
            var content = _active.Text ?? "";
            if (_settings.Editor.FormatOnSave || _settings.Editor.AutoFormat)
            {
                var lines = content.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd());
                content = string.Join("\n", lines);
                if (!content.EndsWith('\n')) content += "\n";
                if (content != _active.Text)
                {
                    _active.Text = content;
                    _updating = true;
                    _editor.Text = content;
                    _updating = false;
                }
            }
            Encoding enc = (_settings.Editor.FileEncoding ?? "utf-8").ToLowerInvariant() switch
            {
                "utf-8-bom" => new UTF8Encoding(true),
                "ascii" => Encoding.ASCII,
                _ => new UTF8Encoding(false)
            };
            File.WriteAllText(_active.FilePath, content, enc);
            _active.DiskText = _active.Text;
            RebuildTabs();
            _statusBar.Text = $"Saved {Path.GetFileName(_active.FilePath)} at {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex) { _statusBar.Text = "Save error: " + ex.Message; }
    }

    void UpdateLineNumbers()
    {
        int n = Math.Max(1, (_editor.Text ?? "").Split('\n').Length);
        var sb = new StringBuilder();
        for (int i = 1; i <= n; i++) sb.AppendLine(i.ToString());
        _lineNumbers.Text = sb.ToString().TrimEnd();
    }

    void RebuildTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var t in _tabs.ToList())
        {
            var tab = t;
            bool cur = tab == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            sp.Children.Add(new TextBlock { Text = tab.Title + (tab.Dirty ? " ●" : ""), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            var x = new Button { Content = "✕", FontSize = 9.5, Padding = new Thickness(3, 0), BorderThickness = new Thickness(0) };
            x.Click += (_, e) =>
            {
                e.Handled = true;
                _tabs.Remove(tab);
                if (_active == tab)
                {
                    _active = _tabs.LastOrDefault();
                    if (_active != null) SelectTab(_active);
                    else { _updating = true; _editor.Text = ""; _updating = false; _lineNumbers.Text = ""; RebuildTabs(); }
                }
                else RebuildTabs();
            };
            sp.Children.Add(x);

            var b = new Button
            {
                Content = sp, Padding = new Thickness(8, 3), BorderThickness = new Thickness(1),
                Background = cur ? CTheme.Card : Brushes.Transparent
            };
            b.Click += (_, _) => SelectTab(tab);
            _tabStrip.Children.Add(b);
        }
    }

    void UpdateSearch()
    {
        var q = (_findBox.Text ?? "").Trim();
        var root = _getWorkspace();
        if (q.Length == 0 || string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            _fileList.IsVisible = false;
            return;
        }
        try
        {
            var excluded = _settings.Editor.ExcludedDirectories ?? new List<string> { ".git", "bin", "obj", "node_modules" };
            long maxBytes = Math.Max(64, _settings.Editor.MaxIndexFileSizeKb) * 1024L;
            var hits = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var rel = Path.GetRelativePath(root, f);
                    var segs = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (segs.Any(s => excluded.Contains(s, StringComparer.OrdinalIgnoreCase))) return false;
                    try { return new FileInfo(f).Length <= maxBytes; } catch { return false; }
                })
                .Select(f => Path.GetRelativePath(root, f))
                .Where(r => r.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(25)
                .ToList();
            _fileList.ItemsSource = hits;
            _fileList.IsVisible = hits.Count > 0;
        }
        catch { _fileList.IsVisible = false; }
    }
}
