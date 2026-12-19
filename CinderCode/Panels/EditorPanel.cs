using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentCode.Panels;

public class EditorTab
{
    public string FilePath { get; set; } = "";
    public string Title => string.IsNullOrEmpty(FilePath) ? "untitled" : Path.GetFileName(FilePath);
    public string Text { get; set; } = "";
    public string DiskText { get; set; } = "";
    public bool Dirty => Text != DiskText;
}

public class EditorPanel : Border
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    readonly TextBox _findBox = new() { Width = 170, FontSize = 12, Padding = new Thickness(7, 3, 7, 3) };
    readonly ListBox _fileList = new() { MaxHeight = 180, Visibility = Visibility.Collapsed };
    readonly Grid _splitHost = new();
    readonly TextBox _lineNumbers = new() { IsReadOnly = true, BorderThickness = new Thickness(0), IsHitTestVisible = false, TextAlignment = TextAlignment.Right, Padding = new Thickness(6, 8, 8, 8), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    readonly TextBox _editor = new() { AcceptsReturn = true, AcceptsTab = true, BorderThickness = new Thickness(0), Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox _minimap = new() { IsReadOnly = true, Width = 86, BorderThickness = new Thickness(1, 0, 0, 0), FontSize = 3.2, Padding = new Thickness(4), TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, Cursor = Cursors.Hand };
    readonly RichTextBox _previewBox = new() { IsReadOnly = true, BorderThickness = new Thickness(0), Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    readonly TextBlock _statusBar = new() { FontSize = 11.5, Margin = new Thickness(8, 3, 8, 3) };
    readonly DispatcherTimer _autoSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    readonly List<EditorTab> _tabs = new();
    EditorTab _active;
    string _viewMode = "Edit"; // Edit | Syntax | Diff
    bool _splitOpen;
    bool _updatingText;

    public event Action CloseRequested;

    public EditorPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;

        SetResourceReference(BackgroundProperty, "EditorBg");
        SetResourceReference(BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // toolbar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // file search results
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // editor
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status bar

        // Toolbar
        var bar = new DockPanel { Margin = new Thickness(6, 4, 6, 4) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _findBox.ToolTip = "Quick open file in workspace";
        _findBox.TextChanged += (_, _) => UpdateFileSearch();
        _findBox.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _findBox.Clear(); _fileList.Visibility = Visibility.Collapsed; } };

        right.Children.Add(_findBox);
        right.Children.Add(SmallBtn("Edit", "Edit mode", () => SetMode("Edit")));
        right.Children.Add(SmallBtn("Syntax", "Syntax-highlighted preview", () => SetMode("Syntax")));
        right.Children.Add(SmallBtn("Diff", "Diff vs saved file", () => SetMode("Diff")));
        right.Children.Add(SmallBtn("Split", "Toggle split view", ToggleSplit));
        right.Children.Add(SmallBtn("Save", "Save file (Ctrl+S)", SaveActive));
        right.Children.Add(SmallBtn("✕", "Close editor panel", () => CloseRequested?.Invoke()));
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tabStrip });

        var barBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        barBorder.SetResourceReference(BackgroundProperty, "SideBg");
        barBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(barBorder, 0);
        root.Children.Add(barBorder);

        // Quick search dropdown
        _fileList.SetResourceReference(BackgroundProperty, "Card");
        _fileList.SelectionChanged += (_, _) =>
        {
            if (_fileList.SelectedItem is string rel)
            {
                OpenFile(Path.Combine(_getWorkspace() ?? "", rel));
                _findBox.Clear();
                _fileList.Visibility = Visibility.Collapsed;
            }
        };
        Grid.SetRow(_fileList, 1);
        root.Children.Add(_fileList);

        // Editor area
        var edGrid = new Grid();
        edGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        edGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        edGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _lineNumbers.SetResourceReference(Control.BackgroundProperty, "EditorBg");
        _lineNumbers.SetResourceReference(Control.ForegroundProperty, "Muted");
        _editor.SetResourceReference(Control.BackgroundProperty, "EditorBg");
        _editor.SetResourceReference(Control.ForegroundProperty, "Text");
        _minimap.SetResourceReference(Control.BackgroundProperty, "SideBg");
        _minimap.SetResourceReference(Control.ForegroundProperty, "Muted");
        _minimap.SetResourceReference(Control.BorderBrushProperty, "Border");
        _previewBox.SetResourceReference(Control.BackgroundProperty, "EditorBg");
        _previewBox.SetResourceReference(Control.ForegroundProperty, "Text");

        _editor.TextChanged += (_, _) =>
        {
            if (_updatingText || _active == null) return;
            _active.Text = _editor.Text;
            UpdateLineNumbersAndMinimap();
            UpdateStatus();
            RebuildTabs();
            if (_settings.Editor.AutoSave && !string.IsNullOrEmpty(_active.FilePath))
            {
                _autoSaveTimer.Stop();
                _autoSaveTimer.Start();
            }
        };
        _editor.PreviewKeyDown += Editor_PreviewKeyDown;
        _editor.SelectionChanged += (_, _) => UpdateStatus();
        _editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            _lineNumbers.ScrollToVerticalOffset(e.VerticalOffset);
        }));
        _minimap.MouseLeftButtonUp += (_, e) =>
        {
            if (_minimap.ActualHeight <= 0) return;
            double frac = Math.Clamp(e.GetPosition(_minimap).Y / _minimap.ActualHeight, 0, 1);
            int targetLine = (int)(frac * Math.Max(1, _editor.LineCount - 1));
            _editor.ScrollToLine(targetLine);
        };

        Grid.SetColumn(_lineNumbers, 0);
        Grid.SetColumn(_editor, 1);
        Grid.SetColumn(_previewBox, 1);
        Grid.SetColumn(_minimap, 2);
        edGrid.Children.Add(_lineNumbers);
        edGrid.Children.Add(_editor);
        edGrid.Children.Add(_previewBox);
        edGrid.Children.Add(_minimap);

        _splitHost.Children.Add(edGrid);
        Grid.SetRow(_splitHost, 2);
        root.Children.Add(_splitHost);

        // Status bar
        _statusBar.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var statusBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _statusBar };
        statusBorder.SetResourceReference(BackgroundProperty, "SideBg");
        statusBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(statusBorder, 3);
        root.Children.Add(statusBorder);

        Child = root;
        _autoSaveTimer.Tick += (_, _) => { _autoSaveTimer.Stop(); SaveActive(silent: true); };
        ApplySettings();
        ThemeManager.ThemeChanged += ApplySettings;
    }

    static Button SmallBtn(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(7, 3, 7, 3), FontSize = 11.5, Margin = new Thickness(3, 0, 0, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    public void ApplySettings()
    {
        var es = _settings.Editor;
        var ff = new FontFamily(string.IsNullOrWhiteSpace(es.FontFamily) ? "Cascadia Mono, Consolas" : es.FontFamily);
        double fz = Math.Clamp(es.FontSize, 10, 24);
        var fw = es.FontWeight switch { "Medium" => FontWeights.Medium, "SemiBold" => FontWeights.SemiBold, _ => FontWeights.Normal };

        _editor.FontFamily = ff;
        _editor.FontSize = fz;
        _editor.FontWeight = fw;
        _editor.TextWrapping = es.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _lineNumbers.FontFamily = ff;
        _lineNumbers.FontSize = fz;
        _lineNumbers.Visibility = es.ShowLineNumbers ? Visibility.Visible : Visibility.Collapsed;
        _minimap.Visibility = es.ShowMinimap ? Visibility.Visible : Visibility.Collapsed;
        _previewBox.FontFamily = ff;
        _previewBox.FontSize = fz;

        if (_settings.Editor.DefaultLayout == "Split" && !_splitOpen) ToggleSplit();
        UpdateStatus();
    }

    public void FocusSearch() => _findBox.Focus();

    public void OpenFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var existing = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { SelectTab(existing); return; }

        var text = File.ReadAllText(path);
        var tab = new EditorTab { FilePath = path, Text = text, DiskText = text };
        _tabs.Add(tab);
        SelectTab(tab);
    }

    public void OpenReviewDiff(string path, string beforeText, string afterText)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var tab = _tabs.FirstOrDefault(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (tab == null)
        {
            tab = new EditorTab { FilePath = path };
            _tabs.Add(tab);
        }
        tab.DiskText = beforeText ?? "";
        tab.Text = afterText ?? (File.Exists(path) ? File.ReadAllText(path) : "");
        SelectTab(tab);
        SetMode("Diff");
    }

    void SelectTab(EditorTab tab)
    {
        _active = tab;
        _updatingText = true;
        _editor.Text = tab.Text;
        _updatingText = false;
        UpdateLineNumbersAndMinimap();
        RefreshPreviewIfNeeded();
        UpdateStatus();
        RebuildTabs();
    }

    void RebuildTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var t in _tabs)
        {
            var tab = t;
            bool act = tab == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = tab.Title + (tab.Dirty ? " •" : ""), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var close = new TextBlock { Text = "✕", FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            close.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; _tabs.Remove(tab); if (_active == tab) { _active = _tabs.FirstOrDefault(); if (_active != null) SelectTab(_active); else { _editor.Clear(); RebuildTabs(); } } else RebuildTabs(); };
            sp.Children.Add(close);

            var b = new Border { Child = sp, Padding = new Thickness(9, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand };
            b.SetResourceReference(BackgroundProperty, act ? "Selected" : "Card");
            b.MouseLeftButtonUp += (_, _) => SelectTab(tab);
            _tabStrip.Children.Add(b);
        }
    }

    void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && _settings.Editor.InsertSpaces)
        {
            e.Handled = true;
            var spaces = new string(' ', Math.Clamp(_settings.Editor.TabSize, 1, 8));
            int idx = _editor.CaretIndex;
            _editor.Text = _editor.Text.Insert(idx, spaces);
            _editor.CaretIndex = idx + spaces.Length;
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            SaveActive();
        }
    }

    public void SaveActive() => SaveActive(silent: false);

    void SaveActive(bool silent)
    {
        if (_active == null || string.IsNullOrEmpty(_active.FilePath)) return;
        if (!silent && _settings.Editor.ConfirmFileModifications && _active.Dirty)
        {
            var ans = MessageBox.Show($"Save changes to {Path.GetFileName(_active.FilePath)}?", "Confirm Save", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;
        }
        var content = _active.Text;
        if (_settings.Editor.FormatOnSave || _settings.Editor.AutoFormat)
            content = FormatCode(content);

        Encoding enc = _settings.Editor.FileEncoding switch
        {
            "utf-8-bom" => new UTF8Encoding(true),
            "ascii" => Encoding.ASCII,
            _ => new UTF8Encoding(false)
        };
        File.WriteAllText(_active.FilePath, content, enc);
        _active.DiskText = content;
        if (content != _active.Text)
        {
            _active.Text = content;
            _updatingText = true;
            _editor.Text = content;
            _updatingText = false;
        }
        RebuildTabs();
        UpdateStatus();
    }

    string FormatCode(string raw)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd());
        if (_settings.Editor.InsertSpaces)
        {
            var sp = new string(' ', Math.Clamp(_settings.Editor.TabSize, 1, 8));
            lines = lines.Select(l => l.Replace("\t", sp));
        }
        return string.Join(Environment.NewLine, lines).TrimEnd() + Environment.NewLine;
    }

    void SetMode(string mode)
    {
        _viewMode = mode;
        bool edit = mode == "Edit";
        _editor.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        _lineNumbers.Visibility = edit && _settings.Editor.ShowLineNumbers ? Visibility.Visible : Visibility.Collapsed;
        _minimap.Visibility = edit && _settings.Editor.ShowMinimap ? Visibility.Visible : Visibility.Collapsed;
        _previewBox.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        if (!edit) RefreshPreviewIfNeeded();
    }

    void RefreshPreviewIfNeeded()
    {
        if (_active == null || _viewMode == "Edit") return;
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontFamily = _editor.FontFamily, FontSize = _editor.FontSize };
        if (_viewMode == "Diff")
        {
            var oldLines = _active.DiskText.Replace("\r\n", "\n").Split('\n');
            var newLines = _active.Text.Replace("\r\n", "\n").Split('\n');
            var max = Math.Max(oldLines.Length, newLines.Length);
            for (int i = 0; i < max; i++)
            {
                string o = i < oldLines.Length ? oldLines[i] : null;
                string n = i < newLines.Length ? newLines[i] : null;
                if (o == n) doc.Blocks.Add(new Paragraph(new Run("  " + o)) { Margin = new Thickness(0), Foreground = Theme.Muted });
                else
                {
                    if (o != null) doc.Blocks.Add(new Paragraph(new Run("- " + o)) { Margin = new Thickness(0), Background = Theme.DiffDel, Foreground = Theme.Text });
                    if (n != null) doc.Blocks.Add(new Paragraph(new Run("+ " + n)) { Margin = new Thickness(0), Background = Theme.DiffAdd, Foreground = Theme.Text });
                }
            }
        }
        else // Syntax preview
        {
            var kwRegex = new Regex(@"\b(public|private|protected|internal|static|readonly|class|struct|record|interface|enum|void|async|await|return|if|else|for|foreach|while|switch|case|break|new|var|using|namespace|import|from|def|function|const|let|true|false|null)\b", RegexOptions.Compiled);
            var strRegex = new Regex(@"""[^""\n]*""|'[^'\n]*'", RegexOptions.Compiled);
            foreach (var line in _active.Text.Replace("\r\n", "\n").Split('\n'))
            {
                var p = new Paragraph { Margin = new Thickness(0), LineHeight = _editor.FontSize * Math.Clamp(_settings.Editor.LineHeight, 1.1, 2.2) };
                if (_settings.Editor.SyntaxHighlighting)
                {
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("//") || trimmed.StartsWith("# "))
                    {
                        p.Inlines.Add(new Run(line) { Foreground = Theme.Green });
                    }
                    else
                    {
                        int pos = 0;
                        foreach (Match m in kwRegex.Matches(line))
                        {
                            if (m.Index > pos) p.Inlines.Add(new Run(line[pos..m.Index]) { Foreground = Theme.Text });
                            p.Inlines.Add(new Run(m.Value) { Foreground = Theme.Accent, FontWeight = FontWeights.SemiBold });
                            pos = m.Index + m.Length;
                        }
                        if (pos < line.Length) p.Inlines.Add(new Run(line[pos..]) { Foreground = Theme.Text });
                    }
                }
                else
                {
                    p.Inlines.Add(new Run(line) { Foreground = Theme.Text });
                }
                doc.Blocks.Add(p);
            }
        }
        _previewBox.Document = doc;
    }

    void ToggleSplit()
    {
        _splitOpen = !_splitOpen;
        if (_splitHost.Children.Count > 1)
            _splitHost.Children.RemoveAt(1);
        _splitHost.ColumnDefinitions.Clear();
        _splitHost.RowDefinitions.Clear();
        if (!_splitOpen) return;

        var secondary = new TextBox
        {
            IsReadOnly = true, Text = _active?.DiskText ?? "", FontFamily = _editor.FontFamily, FontSize = _editor.FontSize,
            BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        secondary.SetResourceReference(Control.BackgroundProperty, "SideBg");
        secondary.SetResourceReference(Control.ForegroundProperty, "Muted");
        secondary.SetResourceReference(Control.BorderBrushProperty, "Border");

        if (_settings.Editor.SplitOrientation == SplitOrientation.Horizontal)
        {
            _splitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _splitHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(secondary, 1);
            secondary.BorderThickness = new Thickness(0, 1, 0, 0);
        }
        else
        {
            _splitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _splitHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(secondary, 1);
        }
        _splitHost.Children.Add(secondary);
    }

    void UpdateLineNumbersAndMinimap()
    {
        int count = Math.Max(1, _editor.LineCount);
        var sb = new StringBuilder();
        for (int i = 1; i <= count; i++) sb.AppendLine(i.ToString());
        _lineNumbers.Text = sb.ToString();
        _minimap.Text = _editor.Text;
    }

    void UpdateStatus()
    {
        if (_active == null) { _statusBar.Text = "No file open"; return; }
        int caret = _editor.CaretIndex;
        int line = _editor.GetLineIndexFromCharacterIndex(Math.Min(caret, _editor.Text.Length)) + 1;
        string bracketHint = "";
        if (_settings.Editor.BracketPairColorization && caret > 0 && caret <= _editor.Text.Length)
        {
            char ch = _editor.Text[caret - 1];
            if (ch is '(' or ')' or '{' or '}' or '[' or ']') bracketHint = $" · Bracket '{ch}'";
        }
        _statusBar.Text = $"{_active.FilePath} · Ln {line} · {_settings.Editor.FileEncoding} · Tab {_settings.Editor.TabSize} {(_settings.Editor.InsertSpaces ? "Spaces" : "Tabs")}{bracketHint}";
    }

    void UpdateFileSearch()
    {
        var q = _findBox.Text.Trim();
        var root = _getWorkspace();
        if (q.Length == 0 || string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            _fileList.Visibility = Visibility.Collapsed;
            return;
        }
        var excluded = _settings.Editor.ExcludedDirectories ?? new();
        long maxBytes = Math.Max(10, _settings.Editor.MaxIndexFileSizeKb) * 1024L;
        var matches = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !excluded.Any(ex => f.Contains(Path.DirectorySeparatorChar + ex + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .Where(f => new FileInfo(f).Length <= maxBytes)
            .Select(f => Path.GetRelativePath(root, f))
            .Where(r => r.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(25)
            .ToList();
        _fileList.ItemsSource = matches;
        _fileList.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
