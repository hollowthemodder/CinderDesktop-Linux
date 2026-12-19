using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using AgentCode.Addons;
using AgentCode.Llm;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AgentCode;

public sealed class SettingsWindow : Window
{
    AppSettings _work;
    readonly List<(string Group, (string Key, string Title)[] Items)> _navGroups = new()
    {
        ("GENERAL", new[] { ("general", "General & Profile"), ("providers", "Providers & API Keys"), ("models", "Models & Tuning") }),
        ("AGENT", new[] { ("agent", "Agent Behavior"), ("context", "Context & Memory"), ("permissions", "Permissions & Security") }),
        ("DEVELOPMENT", new[] { ("terminal", "Terminal"), ("browser", "Browser"), ("editor", "Editor"), ("git", "Git") }),
        ("CUSTOMIZATION", new[] { ("appearance", "Appearance & Themes"), ("shortcuts", "Keyboard Shortcuts") }),
        ("ADVANCED", new[] { ("addons", "Addons & Skills"), ("mcp", "MCP & Hooks"), ("usage", "Usage & Statistics"), ("inspector", "Request Inspector"), ("advanced", "Advanced") }),
    };

    readonly Dictionary<string, Border> _navRows = new();
    readonly Dictionary<string, Func<Control>> _builders = new();
    readonly List<(string SectionKey, string SectionTitle, string Name, string Desc, Control Target)> _searchIndex = new();
    readonly StackPanel _navHost = new() { Spacing = 2 };
    readonly ContentControl _pageHost = new();
    readonly ScrollViewer _pageScroll;
    readonly TextBox _searchBox = new() { Watermark = "Search settings…", FontSize = 12.5 };
    readonly TextBlock _toastText = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    readonly Border _toastBanner = new() { IsVisible = false, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 10) };
    readonly Border _unsavedPill = new() { IsVisible = false, Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    readonly DispatcherTimer _autoSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };

    string _activeSection = "general";
    string _preselectProvider;
    bool _dirty;
    bool _capturingShortcut;
    public bool Saved { get; private set; }
    public AppSettings Result => _work;
    public Action<AppSettings> OnLiveApply { get; set; }

    public SettingsWindow(AppSettings current, string preselectProvider = null, string initialTab = null, Action<AppSettings> onLiveApply = null)
    {
        _work = current.Clone();
        _preselectProvider = preselectProvider;
        OnLiveApply = onLiveApply;

        Title = "Cinder Code Settings";
        Width = 1080;
        Height = 740;
        MinWidth = 840;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CTheme.Bind(this, BackgroundProperty, "Bg");
        CTheme.Bind(this, ForegroundProperty, "Text");

        _toastBanner.Child = _toastText;
        CTheme.Bind(_toastBanner, Border.BackgroundProperty, "Card");
        CTheme.Bind(_toastBanner, Border.BorderBrushProperty, "Border");
        _toastBanner.BorderThickness = new Thickness(1);
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _toastBanner.IsVisible = false; };

        _unsavedPill.Child = new TextBlock { Text = "Unsaved", FontSize = 11.5, Foreground = CTheme.Accent };
        CTheme.Bind(_unsavedPill, Border.BackgroundProperty, "Card");
        CTheme.Bind(_unsavedPill, Border.BorderBrushProperty, "Accent");
        _unsavedPill.BorderThickness = new Thickness(1);

        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            if (!_dirty || !_work.AutoSaveSettings) return;
            Storage.SaveSettings(_work);
            OnLiveApply?.Invoke(_work);
            _dirty = false;
            _unsavedPill.IsVisible = false;
            Saved = true;
        };

        RegisterBuilders();
        BuildNav();
        _searchBox.TextChanged += (_, _) => OnSearch();

        var leftSide = new Border
        {
            Padding = new Thickness(10), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = new DockPanel
            {
                Children =
                {
                    SetDock(_searchBox, Dock.Top, new Thickness(0, 0, 0, 10)),
                    new ScrollViewer { Content = _navHost }
                }
            }
        };
        CTheme.Bind(leftSide, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(leftSide, Border.BorderBrushProperty, "Border");

        var rightPane = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_toastBanner, 0);
        _pageScroll = new ScrollViewer { Content = _pageHost, Padding = new Thickness(0, 0, 8, 0) };
        Grid.SetRow(_pageScroll, 1);
        rightPane.Children.Add(_toastBanner);
        rightPane.Children.Add(_pageScroll);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("240,16,*") };
        Grid.SetColumn(leftSide, 0);
        Grid.SetColumn(rightPane, 2);
        body.Children.Add(leftSide);
        body.Children.Add(rightPane);

        // Footer
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var imp = new Button { Content = "Import…" };
        var exp = new Button { Content = "Export…" };
        var rstAll = new Button { Content = "Reset all" };
        imp.Click += async (_, _) => await ImportAsync();
        exp.Click += async (_, _) => await ExportAsync();
        rstAll.Click += async (_, _) =>
        {
            if (!await PopUi.ConfirmAsync(this, "Reset All Settings", "Reset all settings to defaults? Your provider API keys will be preserved."))
                return;
            var provs = _work.Providers;
            var activeP = _work.ActiveProvider;
            _work = new AppSettings { Providers = provs, ActiveProvider = activeP };
            _work.Normalize();
            ThemeManager.Apply(_work);
            OnLiveApply?.Invoke(_work);
            MarkDirty();
            SelectSection(_activeSection);
            Toast("Reset all settings to defaults (providers preserved).");
        };
        leftBtns.Children.Add(imp); leftBtns.Children.Add(exp); leftBtns.Children.Add(rstAll);
        DockPanel.SetDock(leftBtns, Dock.Left);
        footer.Children.Add(leftBtns);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var cancel = new Button { Content = "Cancel", MinWidth = 84 };
        var save = new Button { Content = "Save & apply", Classes = { "primary" }, MinWidth = 114 };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) =>
        {
            _autoSaveTimer.Stop();
            _work.Normalize();
            Storage.SaveSettings(_work);
            ThemeManager.Apply(_work);
            OnLiveApply?.Invoke(_work);
            _dirty = false;
            _unsavedPill.IsVisible = false;
            Saved = true;
            Close();
        };
        rightBtns.Children.Add(_unsavedPill);
        rightBtns.Children.Add(cancel);
        rightBtns.Children.Add(save);
        footer.Children.Add(rightBtns);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(18) };
        Grid.SetRow(body, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(body);
        root.Children.Add(footer);
        Content = root;

        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_capturingShortcut) Close(); };
        SelectSection(initialTab ?? (preselectProvider != null ? "providers" : "general"));
    }

    void MarkDirty()
    {
        _dirty = true;
        _unsavedPill.IsVisible = true;
        if (_work.AutoSaveSettings) { _autoSaveTimer.Stop(); _autoSaveTimer.Start(); }
    }

    static Control SetDock(Control c, Dock d, Thickness margin)
    {
        c.Margin = margin;
        DockPanel.SetDock(c, d);
        return c;
    }

    void Toast(string msg, bool err = false)
    {
        _toastText.Text = msg;
        _toastText.Foreground = err ? CTheme.Red : CTheme.Green;
        _toastBanner.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void BuildNav()
    {
        _navHost.Children.Clear();
        _navRows.Clear();
        foreach (var (grp, items) in _navGroups)
        {
            _navHost.Children.Add(new TextBlock
            {
                Text = grp, FontSize = 10.5, FontWeight = FontWeight.SemiBold,
                Foreground = CTheme.Muted, Margin = new Thickness(10, _navHost.Children.Count == 0 ? 2 : 10, 0, 4)
            });
            foreach (var (key, title) in items)
            {
                var k = key;
                var row = new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }
                };
                row.PointerEntered += (_, _) => { if (_activeSection != k) row.Background = CTheme.Hover; };
                row.PointerExited += (_, _) => { if (_activeSection != k) row.Background = Brushes.Transparent; };
                row.PointerPressed += (_, _) => { _searchBox.Text = ""; SelectSection(k); };
                _navRows[key] = row;
                _navHost.Children.Add(row);
            }
        }
    }

    void SelectSection(string key, Control scrollTo = null)
    {
        _activeSection = key;
        foreach (var kv in _navRows)
            kv.Value.Background = kv.Key == key ? CTheme.Selected : Brushes.Transparent;

        _pageHost.Content = _builders.TryGetValue(key, out var fn) ? fn() : new TextBlock { Text = key };
        if (scrollTo != null)
            Dispatcher.UIThread.Post(() => scrollTo.BringIntoView(), DispatcherPriority.Loaded);
    }

    void OnSearch()
    {
        var q = (_searchBox.Text ?? "").Trim();
        if (q.Length == 0) { SelectSection(_activeSection); return; }
        var sp = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 20) };
        sp.Children.Add(new TextBlock { Text = $"Search results for \"{q}\"", FontSize = 18, FontWeight = FontWeight.SemiBold });
        var hits = _searchIndex.Where(x =>
            x.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            x.Desc.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            x.SectionTitle.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (hits.Count == 0)
            sp.Children.Add(new TextBlock { Text = "No matching settings found.", FontSize = 13, Foreground = CTheme.Muted });
        foreach (var item in hits)
        {
            var it = item;
            sp.Children.Add(PopUi.HoverRow(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = $"{it.SectionTitle} › {it.Name}", FontSize = 13.5, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = it.Desc, FontSize = 12, Foreground = CTheme.Muted }
                }
            }, () => { _searchBox.Text = ""; SelectSection(it.SectionKey, it.Target); }));
        }
        _pageHost.Content = sp;
    }

    void RegisterBuilders()
    {
        _builders["general"] = BuildGeneralPage;
        _builders["providers"] = BuildProvidersPage;
        _builders["models"] = BuildModelsPage;
        _builders["agent"] = BuildAgentPage;
        _builders["context"] = BuildContextPage;
        _builders["permissions"] = BuildPermissionsPage;
        _builders["terminal"] = BuildTerminalPage;
        _builders["browser"] = BuildBrowserPage;
        _builders["editor"] = BuildEditorPage;
        _builders["git"] = BuildGitPage;
        _builders["appearance"] = BuildAppearancePage;
        _builders["shortcuts"] = BuildShortcutsPage;
        _builders["addons"] = BuildAddonsPage;
        _builders["mcp"] = BuildMcpPage;
        _builders["usage"] = BuildUsagePage;
        _builders["inspector"] = BuildInspectorPage;
        _builders["advanced"] = BuildAdvancedPage;

        _searchIndex.Clear();
        foreach (var (grp, items) in _navGroups)
            foreach (var (k, title) in items)
                _searchIndex.Add((k, title, title, $"{grp} settings for {title}", null));

        // Pre-index all individual setting rows so search works before visiting every tab
        foreach (var kv in _builders)
        {
            try { kv.Value(); } catch { }
        }
    }

    // ---- UI Card & Control Primitives ----
    static StackPanel PageHeader(string title, string subtitle, Action onReset = null)
    {
        var sp = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 0, 24) };
        var hdr = new DockPanel();
        if (onReset != null)
        {
            var rst = new Button { Content = "Reset section", FontSize = 12, Padding = new Thickness(10, 4) };
            rst.Click += (_, _) => onReset();
            DockPanel.SetDock(rst, Dock.Right);
            hdr.Children.Add(rst);
        }
        var ts = new StackPanel { Spacing = 3 };
        ts.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold });
        if (!string.IsNullOrWhiteSpace(subtitle))
            ts.Children.Add(new TextBlock { Text = subtitle, FontSize = 12.5, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap });
        hdr.Children.Add(ts);
        sp.Children.Add(hdr);
        return sp;
    }

    static Border CardGroup(string title, params Control[] rows)
    {
        var inner = new StackPanel { Spacing = 10 };
        if (!string.IsNullOrWhiteSpace(title))
            inner.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold });
        foreach (var r in rows) inner.Children.Add(r);
        var b = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14), Child = inner
        };
        CTheme.Bind(b, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(b, Border.BorderBrushProperty, "Border");
        return b;
    }

    static Border CollapsibleGroup(string title, bool expanded, params Control[] rows)
    {
        bool open = expanded;
        var body = new StackPanel { Spacing = 10, Margin = new Thickness(0, 8, 0, 0), IsVisible = open };
        foreach (var r in rows) body.Children.Add(r);
        var arrow = new TextBlock { Text = open ? "▾" : "▸", FontSize = 12, Foreground = CTheme.Muted, Margin = new Thickness(0, 0, 6, 0) };
        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Cursor = new Cursor(StandardCursorType.Hand) };
        hdr.Children.Add(arrow);
        hdr.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold });
        hdr.PointerPressed += (_, _) => { open = !open; body.IsVisible = open; arrow.Text = open ? "▾" : "▸"; };
        var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Child = new StackPanel { Children = { hdr, body } } };
        CTheme.Bind(b, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(b, Border.BorderBrushProperty, "Border");
        return b;
    }

    Grid Row(string title, string desc, Control right, string sectionKey = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,Auto") };
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        left.Children.Add(new TextBlock { Text = title, FontSize = 13.5 });
        if (!string.IsNullOrWhiteSpace(desc))
            left.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(left, 0);
        right.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 2);
        g.Children.Add(left);
        g.Children.Add(right);
        if (sectionKey != null && !_searchIndex.Any(x => x.SectionKey == sectionKey && x.Name == title))
        {
            var secTitle = _navGroups.SelectMany(x => x.Items).FirstOrDefault(x => x.Key == sectionKey).Title ?? sectionKey;
            _searchIndex.Add((sectionKey, secTitle, title, desc ?? "", g));
        }
        return g;
    }

    CheckBox Toggle(bool v, Action<bool> set)
    {
        var cb = new CheckBox { IsChecked = v };
        cb.IsCheckedChanged += (_, _) => { set(cb.IsChecked == true); MarkDirty(); };
        return cb;
    }

    TextBox Text(string v, Action<string> set, double w = 260, bool pass = false)
    {
        var tb = new TextBox { Text = v ?? "", Width = w };
        if (pass) tb.PasswordChar = '•';
        tb.TextChanged += (_, _) => { set(tb.Text ?? ""); MarkDirty(); };
        return tb;
    }

    ComboBox Drop(IEnumerable<string> items, string current, Action<string> set, double w = 210)
    {
        var list = items.ToList();
        var cb = new ComboBox { ItemsSource = list, SelectedItem = list.FirstOrDefault(x => x == current) ?? list.FirstOrDefault(), Width = w };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is string s) { set(s); MarkDirty(); } };
        return cb;
    }

    TextBox IntBox(int v, int min, int max, Action<int> set, double w = 110)
    {
        var tb = new TextBox { Text = v.ToString(), Width = w };
        tb.TextChanged += (_, _) => { if (int.TryParse(tb.Text, out int n)) { set(Math.Clamp(n, min, max)); MarkDirty(); } };
        return tb;
    }

    Control SliderRow(double v, double min, double max, double step, string fmt, Action<double> set)
    {
        var valTxt = new TextBlock { Text = v.ToString(fmt), FontFamily = CTheme.Mono, FontSize = 12, Width = 54, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var sl = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(v, min, max), Width = 150, TickFrequency = step, IsSnapToTickEnabled = step > 0 };
        sl.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                valTxt.Text = sl.Value.ToString(fmt);
                set(sl.Value);
                MarkDirty();
            }
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sl, valTxt } };
    }

    Control PathRow(string v, bool isFolder, Action<string> set, double w = 230)
    {
        var tb = Text(v, set, w);
        var btn = new Button { Content = "Browse…", FontSize = 12, Padding = new Thickness(9, 5) };
        btn.Click += async (_, _) =>
        {
            if (isFolder)
            {
                var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose folder", AllowMultiple = false });
                if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { Length: > 0 } p) { tb.Text = p; set(p); MarkDirty(); }
            }
            else
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose file", AllowMultiple = false });
                if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } p) { tb.Text = p; set(p); MarkDirty(); }
            }
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { tb, btn } };
    }

    Control ListEditorRow(string title, string desc, List<string> items, string watermark, string sectionKey = null)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        void RebuildChips()
        {
            wrap.Children.Clear();
            foreach (var it in items.ToList())
            {
                var val = it;
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                sp.Children.Add(new TextBlock { Text = val, FontSize = 11.5, FontFamily = CTheme.Mono, VerticalAlignment = VerticalAlignment.Center });
                var x = new Button { Content = "✕", FontSize = 9.5, Padding = new Thickness(3, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
                x.Click += (_, _) => { items.Remove(val); MarkDirty(); RebuildChips(); };
                sp.Children.Add(x);
                wrap.Children.Add(new Border { Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2), Margin = new Thickness(0, 0, 5, 5), Child = sp });
            }
        }
        RebuildChips();
        var addBox = new TextBox { Watermark = watermark, Width = 200, FontSize = 12 };
        var addBtn = new Button { Content = "Add", FontSize = 12, Padding = new Thickness(9, 4) };
        void DoAdd()
        {
            var s = (addBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(s) || items.Contains(s, StringComparer.OrdinalIgnoreCase)) return;
            items.Add(s); addBox.Text = ""; MarkDirty(); RebuildChips();
        }
        addBtn.Click += (_, _) => DoAdd();
        addBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { DoAdd(); e.Handled = true; } };
        var spAll = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = title, FontSize = 13.5 },
                new TextBlock { Text = desc, FontSize = 12, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap },
                wrap,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { addBox, addBtn } }
            }
        };
        if (sectionKey != null && !_searchIndex.Any(x => x.SectionKey == sectionKey && x.Name == title))
        {
            var secTitle = _navGroups.SelectMany(x => x.Items).FirstOrDefault(x => x.Key == sectionKey).Title ?? sectionKey;
            _searchIndex.Add((sectionKey, secTitle, title, desc ?? "", spAll));
        }
        return spAll;
    }

    // ---- 1. General ----
    Control BuildGeneralPage()
    {
        var p = PageHeader("General & Profile", "Profile identity, startup behavior, workspace folders, updates, and language.", () =>
        {
            _work.ProfileName = ""; _work.ProfileColor = "#B14F80"; _work.ProfileAvatarPath = "";
            _work.DefaultFolder = ""; _work.DefaultProjectDir = ""; _work.StartupBehavior = StartupBehavior.RestoreLastWorkspace;
            _work.RestoreWorkspaceOnStartup = true; _work.LaunchAtStartup = false; _work.Language = "English";
            _work.ConfirmExitWithActiveTasks = true; _work.AutoSaveSettings = true;
            _work.AutoCheckUpdates = false; _work.UpdateChannel = "Stable";
            MarkDirty(); SelectSection("general");
        });

        var avHost = new ContentControl { Content = CTheme.BuildAvatar(_work, 44, 18) };
        var pickPic = new Button { Content = "Choose avatar…" };
        pickPic.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose profile picture", AllowMultiple = false, FileTypeFilter = new[] { FilePickerFileTypes.ImageAll } });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } path)
            {
                try { _work.ProfileAvatarPath = Storage.SaveAvatarImage(path); }
                catch { _work.ProfileAvatarPath = path; }
                avHost.Content = CTheme.BuildAvatar(_work, 44, 18);
                MarkDirty();
            }
        };
        var clrPic = new Button { Content = "Clear" };
        clrPic.Click += (_, _) => { _work.ProfileAvatarPath = ""; avHost.Content = CTheme.BuildAvatar(_work, 44, 18); MarkDirty(); };
        var avRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { avHost, pickPic, clrPic } };

        p.Children.Add(CardGroup("Profile",
            Row("Display name", "Shown on your sidebar badge and welcome screen.", Text(_work.ProfileName, v => { _work.ProfileName = v; avHost.Content = CTheme.BuildAvatar(_work, 44, 18); }), "general"),
            Row("Avatar", "Optional profile photo or colored initial.", avRow, "general"),
            Row("Badge color", "Hex accent color used for your avatar circle.", Text(_work.ProfileColor, v => { _work.ProfileColor = v; avHost.Content = CTheme.BuildAvatar(_work, 44, 18); }, 130), "general")));

        var startupOpts = new[] { "Restore last workspace", "Open default workspace", "Start empty" };
        var curStart = _work.StartupBehavior switch
        {
            StartupBehavior.OpenDefaultWorkspace => "Open default workspace",
            StartupBehavior.Empty => "Start empty",
            _ => "Restore last workspace"
        };
        p.Children.Add(CardGroup("Startup & Workspaces",
            Row("Startup behavior", "What to open when Cinder Code launches.", Drop(startupOpts, curStart, s =>
            {
                _work.StartupBehavior = s == "Open default workspace" ? StartupBehavior.OpenDefaultWorkspace : s == "Start empty" ? StartupBehavior.Empty : StartupBehavior.RestoreLastWorkspace;
            }), "general"),
            Row("Restore workspace on startup", "Reopen the last active folder and session.", Toggle(_work.RestoreWorkspaceOnStartup, v => _work.RestoreWorkspaceOnStartup = v), "general"),
            Row("Launch at login", "Start Cinder Code automatically on desktop login.", Toggle(_work.LaunchAtStartup, v => _work.LaunchAtStartup = v), "general"),
            Row("Default workspace folder", "Used when opening a new Code session.", PathRow(_work.DefaultFolder, true, v => _work.DefaultFolder = v), "general"),
            Row("Default scratch projects dir", "Where new scratch workspaces are created.", PathRow(_work.DefaultProjectDir, true, v => _work.DefaultProjectDir = v), "general")));

        var ver = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var chkBtn = new Button { Content = $"Check for updates (v{ver})", Padding = new Thickness(10, 5) };
        chkBtn.Click += (_, _) => Toast($"You are on Cinder Code v{ver} ({_work.UpdateChannel}).");

        p.Children.Add(CardGroup("Application & Updates",
            Row("Language", "Interface language.", Drop(new[] { "English", "Spanish", "French", "German", "Japanese" }, _work.Language, v => _work.Language = v), "general"),
            Row("Confirm exit with active tasks", "Prompt before closing while a response is streaming.", Toggle(_work.ConfirmExitWithActiveTasks, v => _work.ConfirmExitWithActiveTasks = v), "general"),
            Row("Auto-save settings", "Automatically persist changes as you edit.", Toggle(_work.AutoSaveSettings, v => _work.AutoSaveSettings = v), "general"),
            Row("Auto-check for updates", "Periodically check for new releases.", Toggle(_work.AutoCheckUpdates, v => _work.AutoCheckUpdates = v), "general"),
            Row("Update channel", "Release track.", Drop(new[] { "Stable", "Beta", "Nightly" }, _work.UpdateChannel, v => _work.UpdateChannel = v), "general"),
            Row("Version", $"Cinder Code v{ver} (Linux / Avalonia)", chkBtn, "general")));
        return p;
    }

    // ---- 2. Providers ----
    Control BuildProvidersPage()
    {
        var p = PageHeader("Providers & API Keys", "Manage cloud API keys, Google OAuth, custom OpenAI/Anthropic endpoints, and local servers.");
        var selName = _preselectProvider ?? _work.ActiveProvider;
        var listPanel = new StackPanel { Spacing = 4 };
        var detailPanel = new StackPanel { Spacing = 10 };

        void RebuildList()
        {
            listPanel.Children.Clear();
            foreach (var pr in _work.Providers.ToList())
            {
                var prof = pr;
                bool active = prof.Name == selName;
                var dp = new DockPanel();
                var rm = new Button { Content = "✕", FontSize = 10, Padding = new Thickness(4, 1), BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = CTheme.Muted };
                rm.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (_work.Providers.Count <= 1) { Toast("Keep at least one provider.", true); return; }
                    _work.Providers.Remove(prof);
                    if (_work.ActiveProvider == prof.Name) _work.ActiveProvider = _work.Providers[0].Name;
                    selName = _work.ActiveProvider;
                    MarkDirty(); RebuildList(); RebuildDetail();
                };
                DockPanel.SetDock(rm, Dock.Right);
                dp.Children.Add(rm);

                var statusDot = new TextBlock { Text = prof.Configured ? "●" : "○", Foreground = prof.Configured ? CTheme.Green : CTheme.Muted, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                var title = new TextBlock { Text = prof.Name, FontSize = 13, FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
                var left = new StackPanel { Orientation = Orientation.Horizontal, Children = { statusDot, title } };
                dp.Children.Add(left);

                var b = new Button
                {
                    Content = dp, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(10, 6), Background = active ? CTheme.Selected : Brushes.Transparent, BorderThickness = new Thickness(0)
                };
                b.Click += (_, _) => { selName = prof.Name; RebuildList(); RebuildDetail(); };
                listPanel.Children.Add(b);
            }
        }

        void RebuildDetail()
        {
            detailPanel.Children.Clear();
            var prof = _work.Providers.FirstOrDefault(x => x.Name == selName) ?? _work.Providers[0];

            var nameBox = Text(prof.Name, v =>
            {
                if (string.IsNullOrWhiteSpace(v)) return;
                if (_work.ActiveProvider == prof.Name) _work.ActiveProvider = v;
                prof.Name = v; selName = v;
            }, 260);
            var urlBox = Text(prof.BaseUrl, v => prof.BaseUrl = v, 230);
            var keyBox = Text(prof.ApiKey, v => prof.ApiKey = v, 180, pass: true);
            var clrKey = new Button { Content = "Clear key", FontSize = 11.5, Padding = new Thickness(8, 4) };
            clrKey.Click += (_, _) => { keyBox.Text = ""; prof.ApiKey = ""; MarkDirty(); RebuildList(); RebuildDetail(); };
            var keyStatus = new TextBlock { Text = prof.Configured ? "Configured ✓" : "Key required", FontSize = 11.5, Foreground = prof.Configured ? CTheme.Green : CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
            var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { keyBox, clrKey, keyStatus } };

            var modBox = Text(prof.Model, v => prof.Model = v, 290);
            var kindOpenAi = new RadioButton { Content = "OpenAI-compatible", IsChecked = prof.Kind == ProviderKind.OpenAiCompatible };
            var kindAnth = new RadioButton { Content = "Anthropic Messages", IsChecked = prof.Kind == ProviderKind.Anthropic };
            kindOpenAi.IsCheckedChanged += (_, _) => { if (kindOpenAi.IsChecked == true) { prof.Kind = ProviderKind.OpenAiCompatible; MarkDirty(); } };
            kindAnth.IsCheckedChanged += (_, _) => { if (kindAnth.IsChecked == true) { prof.Kind = ProviderKind.Anthropic; MarkDirty(); } };
            var kindRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { kindOpenAi, kindAnth } };

            var useBtn = new Button { Content = _work.ActiveProvider == prof.Name ? "✓ Active provider" : "Set as active", Classes = { "primary" } };
            useBtn.Click += (_, _) => { _work.ActiveProvider = prof.Name; MarkDirty(); RebuildDetail(); Toast($"Active provider set to {prof.Name}."); };

            var dupBtn = new Button { Content = "Duplicate profile" };
            dupBtn.Click += (_, _) =>
            {
                var copy = new ProviderProfile
                {
                    Name = prof.Name + " (Copy)", Kind = prof.Kind, BaseUrl = prof.BaseUrl,
                    ApiKey = prof.ApiKey, Model = prof.Model, Models = new List<string>(prof.Models)
                };
                _work.Providers.Add(copy);
                selName = copy.Name;
                MarkDirty(); RebuildList(); RebuildDetail();
            };

            var testBtn = new Button { Content = "Test & Sync Models" };
            testBtn.Click += async (_, _) =>
            {
                testBtn.IsEnabled = false;
                Toast($"Testing {prof.Name}…");
                try
                {
                    var found = prof.IsLocal
                        ? (await ModelLimits.ProbeLocalAsync(prof, CancellationToken.None)).models
                        : await ModelLimits.FetchModelsAsync(prof, CancellationToken.None);
                    if (found.Count > 0)
                    {
                        foreach (var m in found) if (!prof.Models.Contains(m, StringComparer.OrdinalIgnoreCase)) prof.Models.Add(m);
                        if (string.IsNullOrWhiteSpace(prof.Model)) prof.Model = found[0];
                        prof.NormalizeModels();
                        await ModelLimits.SyncModelsAsync(prof, CancellationToken.None);
                    }
                    MarkDirty();
                    Toast(found.Count > 0 ? $"Connected! Synced {found.Count} models from {prof.Name}." : $"Connected to {prof.Name} (no model list returned).");
                }
                catch (Exception ex) { Toast($"Connection failed: {ex.Message}", true); }
                testBtn.IsEnabled = true;
            };

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { useBtn, testBtn, dupBtn } };

            detailPanel.Children.Add(CardGroup(prof.Name,
                Row("Profile name", "Display name for this provider configuration.", nameBox, "providers"),
                Row("API format", "Protocol used for chat completions.", kindRow, "providers"),
                Row("Base URL", "Endpoint URL (e.g. https://api.openai.com/v1).", urlBox, "providers"),
                Row("API Key", "Stored locally in ~/.config/CinderCode/settings.json.", keyRow, "providers"),
                Row("Default model", "Primary model ID for this provider.", modBox, "providers"),
                btnRow));

            // Google OAuth 2.0 Card
            if (prof.Name.Contains("Google", StringComparison.OrdinalIgnoreCase) || prof.Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                var gClient = Text(prof.GoogleClientId, v => prof.GoogleClientId = v, 240);
                var gSecret = Text(prof.GoogleClientSecret, v => prof.GoogleClientSecret = v, 240, pass: true);
                var gProj = Text(prof.GoogleProjectId, v => prof.GoogleProjectId = v, 240);
                var signBtn = new Button { Content = "Sign in with Google", Classes = { "primary" } };
                signBtn.Click += async (_, _) =>
                {
                    signBtn.IsEnabled = false;
                    try
                    {
                        await GoogleAuth.SignInAsync(prof, prof.GoogleClientId, prof.GoogleClientSecret, CancellationToken.None);
                        Toast("Signed in with Google."); MarkDirty(); RebuildList(); RebuildDetail();
                    }
                    catch (Exception ex) { Toast("OAuth failed: " + ex.Message, true); }
                    signBtn.IsEnabled = true;
                };
                var adcBtn = new Button { Content = "Import gcloud ADC" };
                adcBtn.Click += (_, _) =>
                {
                    bool ok = GoogleAuth.TryImportGcloudAdc(prof, out var msg);
                    Toast(msg, !ok);
                    if (ok) { MarkDirty(); RebuildList(); RebuildDetail(); }
                };
                var discBtn = new Button { Content = "Disconnect" };
                discBtn.Click += (_, _) => { GoogleAuth.Disconnect(prof); MarkDirty(); RebuildList(); RebuildDetail(); Toast("Disconnected Google account."); };
                var gRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { signBtn, adcBtn, discBtn } };

                detailPanel.Children.Add(CardGroup("Google Account (OAuth 2.0)",
                    Row("OAuth Client ID", "Google Cloud OAuth Desktop client ID.", gClient, "providers"),
                    Row("OAuth Client Secret", "Optional client secret.", gSecret, "providers"),
                    Row("Cloud Project ID", "GCP project for Gemini / Code Assist.", gProj, "providers"),
                    gRow));
            }

            // Advanced Connection & Fallbacks
            detailPanel.Children.Add(CollapsibleGroup("Advanced Connection & Fallbacks", false,
                Row("Enable streaming", "Stream tokens live as they arrive.", Toggle(prof.EnableStreaming, v => prof.EnableStreaming = v), "providers"),
                Row("Retry attempts", "Automatic retries on transient HTTP errors.", IntBox(prof.RetryAttempts, 0, 6, v => prof.RetryAttempts = v), "providers"),
                Row("Max concurrent requests", "Parallel request cap for this provider.", IntBox(prof.MaxConcurrentRequests, 1, 16, v => prof.MaxConcurrentRequests = v), "providers"),
                Row("Fallback provider", "Provider to use if this one fails.", Text(prof.FallbackProvider, v => prof.FallbackProvider = v, 210), "providers"),
                Row("Fallback model", "Model to use on fallback.", Text(prof.FallbackModel, v => prof.FallbackModel = v, 210), "providers"),
                Row("Custom headers", "Extra HTTP headers (Key: Value per line).", Text(string.Join("\n", prof.CustomHeaders.Select(kv => $"{kv.Key}: {kv.Value}")), v =>
                {
                    prof.CustomHeaders.Clear();
                    foreach (var ln in (v ?? "").Split('\n'))
                    {
                        int c = ln.IndexOf(':');
                        if (c > 0) prof.CustomHeaders[ln[..c].Trim()] = ln[(c + 1)..].TrimEnd('\r').Trim();
                    }
                }, 260), "providers")));
        }

        var addCustom = new Button { Content = "+ Add Custom Provider", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
        addCustom.Click += (_, _) =>
        {
            var np = new ProviderProfile { Name = $"Custom {_work.Providers.Count + 1}", BaseUrl = "https://api.openai.com/v1", Kind = ProviderKind.OpenAiCompatible };
            _work.Providers.Add(np);
            selName = np.Name;
            MarkDirty(); RebuildList(); RebuildDetail();
        };

        RebuildList(); RebuildDetail();
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("220,14,*") };
        var leftWrap = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = new StackPanel { Children = { new ScrollViewer { MaxHeight = 460, Content = listPanel }, addCustom } } };
        CTheme.Bind(leftWrap, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(leftWrap, Border.BorderBrushProperty, "Border");
        Grid.SetColumn(leftWrap, 0);
        Grid.SetColumn(detailPanel, 2);
        split.Children.Add(leftWrap);
        split.Children.Add(detailPanel);
        p.Children.Add(split);
        return p;
    }

    // ---- 3. Models & Tuning ----
    Control BuildModelsPage()
    {
        var p = PageHeader("Models & Tuning", "Active model selection, local runtimes (Ollama / LM Studio), per-model parameters, and aliases.", () =>
        {
            _work.Effort = "medium"; _work.DefaultFallbackModel = ""; _work.ModelAliases.Clear();
            MarkDirty(); SelectSection("models");
        });

        var ap = _work.Active();
        var modelDrop = Drop(ap.Models.Count > 0 ? ap.Models : new[] { ap.Model }, ap.Model, m => { ap.Model = m; });
        var provDrop = Drop(_work.Providers.Select(x => x.Name), _work.ActiveProvider, pn =>
        {
            _work.ActiveProvider = pn;
            var np = _work.Active();
            modelDrop.ItemsSource = np.Models.Count > 0 ? np.Models : new[] { np.Model };
            modelDrop.SelectedItem = np.Model;
        });

        var manageBtn = new Button { Content = "Add / fetch models…" };
        manageBtn.Click += async (_, _) =>
        {
            var dlg = new AddModelsDialog(_work, _work.ActiveProvider);
            await dlg.ShowDialog(this);
            if (dlg.Changed) { MarkDirty(); SelectSection("models"); }
        };

        p.Children.Add(CardGroup("Active Model & Defaults",
            Row("Active provider", "Currently selected AI provider.", provDrop, "models"),
            Row("Active default model", "Model used for new turns.", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { modelDrop, manageBtn } }, "models"),
            Row("Default reasoning effort", "Low / Medium / High / Max for reasoning models.", Drop(new[] { "", "low", "medium", "high", "max" }, _work.Effort, v => _work.Effort = v), "models"),
            Row("Default fallback model", "Used if the primary model fails.", Text(_work.DefaultFallbackModel, v => _work.DefaultFallbackModel = v), "models")));

        // Local Runtimes
        var localList = new StackPanel { Spacing = 8 };
        void RebuildLocals()
        {
            localList.Children.Clear();
            foreach (var lp in _work.Providers.Where(x => x.IsLocal).ToList())
            {
                var prov = lp;
                var urlTb = Text(prov.BaseUrl, v => prov.BaseUrl = v, 210);
                var modTb = Text(prov.Model, v => prov.Model = v, 170);
                var probeBtn = new Button { Content = "Detect / Fetch", FontSize = 11.5, Padding = new Thickness(8, 4) };
                probeBtn.Click += async (_, _) =>
                {
                    probeBtn.IsEnabled = false;
                    try
                    {
                        var (ok, models, msg) = await ModelLimits.ProbeLocalAsync(prov, CancellationToken.None);
                        if (ok && models.Count > 0)
                        {
                            foreach (var m in models) if (!prov.Models.Contains(m, StringComparer.OrdinalIgnoreCase)) prov.Models.Add(m);
                            if (string.IsNullOrWhiteSpace(prov.Model)) prov.Model = models[0];
                            modTb.Text = prov.Model;
                            MarkDirty();
                        }
                        Toast(msg, !ok);
                    }
                    catch (Exception ex) { Toast(ex.Message, true); }
                    probeBtn.IsEnabled = true;
                };
                var useBtn = new Button { Content = "Use Model", FontSize = 11.5, Padding = new Thickness(8, 4) };
                useBtn.Click += (_, _) => { _work.ActiveProvider = prov.Name; MarkDirty(); Toast($"Switched to {prov.Name} ({prov.Model})."); };
                localList.Children.Add(new Border
                {
                    Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
                    Child = new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            new TextBlock { Text = prov.Name, FontSize = 13, FontWeight = FontWeight.SemiBold },
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { urlTb, modTb, probeBtn, useBtn } }
                        }
                    }
                });
            }
        }
        RebuildLocals();
        var scanLocals = new Button { Content = "Scan Local Servers" };
        scanLocals.Click += async (_, _) =>
        {
            scanLocals.IsEnabled = false;
            int foundCount = 0;
            foreach (var lp in _work.Providers.Where(x => x.IsLocal))
            {
                try
                {
                    var (ok, models, _) = await ModelLimits.ProbeLocalAsync(lp, CancellationToken.None);
                    if (ok) { foundCount += models.Count; foreach (var m in models) if (!lp.Models.Contains(m)) lp.Models.Add(m); }
                }
                catch { }
            }
            RebuildLocals();
            Toast($"Local scan complete: {foundCount} model(s) detected.");
            scanLocals.IsEnabled = true;
        };
        var addLocal = new Button { Content = "+ Add local OpenAI-compatible runtime" };
        addLocal.Click += (_, _) =>
        {
            _work.Providers.Add(new ProviderProfile { Name = $"Local {_work.Providers.Count(x => x.IsLocal) + 1}", BaseUrl = "http://localhost:8080/v1", Kind = ProviderKind.OpenAiCompatible });
            MarkDirty(); RebuildLocals();
        };
        p.Children.Add(CardGroup("Local Runtimes (Ollama, LM Studio & More)",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { scanLocals, addLocal } },
            localList));

        // Per-Model Parameters
        var allModels = _work.Providers.SelectMany(x => x.Models).Distinct().OrderBy(x => x).ToList();
        if (allModels.Count == 0 && !string.IsNullOrEmpty(ap.Model)) allModels.Add(ap.Model);
        string tunedModel = allModels.FirstOrDefault(x => x == ap.Model) ?? allModels.FirstOrDefault() ?? "default";
        var tuningHost = new StackPanel { Spacing = 8 };
        void RebuildTuning()
        {
            tuningHost.Children.Clear();
            if (!_work.ModelConfigs.TryGetValue(tunedModel, out var t))
            {
                t = new ModelTuning();
                _work.ModelConfigs[tunedModel] = t;
            }
            tuningHost.Children.Add(Row("Temperature", "Sampling randomness (-0.1 = provider default).", SliderRow(t.Temperature ?? -0.1, -0.1, 2.0, 0.1, "0.0", v => t.Temperature = v < 0 ? null : Math.Round(v, 2)), "models"));
            tuningHost.Children.Add(Row("Top-P", "Nucleus sampling threshold (0 = default).", SliderRow(t.TopP ?? 0, 0, 1.0, 0.05, "0.00", v => t.TopP = v <= 0 ? null : Math.Round(v, 2)), "models"));
            tuningHost.Children.Add(Row("Max output tokens", "0 = provider default.", IntBox(t.MaxOutputTokens ?? 0, 0, 200000, v => t.MaxOutputTokens = v == 0 ? null : v), "models"));
            tuningHost.Children.Add(Row("Context window override", "0 = auto-detected model limit.", IntBox(t.ContextWindowOverride ?? 0, 0, 2000000, v => t.ContextWindowOverride = v == 0 ? null : v), "models"));
            tuningHost.Children.Add(Row("Reasoning effort override", "Override global effort for this model.", Drop(new[] { "", "low", "medium", "high", "max" }, t.ReasoningEffort ?? "", v => t.ReasoningEffort = v), "models"));
            tuningHost.Children.Add(Row("Thinking budget tokens", "0 = default.", IntBox(t.ThinkingBudget ?? 0, 0, 128000, v => t.ThinkingBudget = v == 0 ? null : v), "models"));
            tuningHost.Children.Add(Row("Fallback model", "Model-specific fallback.", Text(t.FallbackModel ?? "", v => t.FallbackModel = v), "models"));
            tuningHost.Children.Add(ListEditorRow("Stop sequences", "Custom stop tokens for this model.", t.StopSequences, "Add stop sequence…", "models"));
        }
        RebuildTuning();
        var tunePick = Drop(allModels, tunedModel, m => { tunedModel = m; RebuildTuning(); }, 280);
        p.Children.Add(CardGroup("Per-Model Parameters",
            Row("Select model to tune", "Customize sampling and thinking parameters per model.", tunePick, "models"),
            tuningHost));

        var aliasBox = new TextBox { Text = string.Join("\n", _work.ModelAliases.Select(kv => $"{kv.Key}={kv.Value}")), AcceptsReturn = true, Height = 76, TextWrapping = TextWrapping.Wrap, FontFamily = CTheme.Mono, FontSize = 12, Watermark = "fast=gpt-4o-mini\nsmart=claude-sonnet-4-5" };
        aliasBox.TextChanged += (_, _) =>
        {
            _work.ModelAliases.Clear();
            foreach (var line in (aliasBox.Text ?? "").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) _work.ModelAliases[line[..eq].Trim()] = line[(eq + 1)..].TrimEnd('\r').Trim();
            }
            MarkDirty();
        };
        p.Children.Add(CardGroup("Model Aliases", new TextBlock { Text = "One alias=model per line.", FontSize = 12, Foreground = CTheme.Muted }, aliasBox));
        return p;
    }

    // ---- 4. Agent Behavior ----
    Control BuildAgentPage()
    {
        var p = PageHeader("Agent Behavior", "Execution loops, reasoning visibility, timeouts, and global instructions.", () =>
        {
            _work.Agent.MaxIterations = 40; _work.Agent.AgentTimeoutSeconds = 300; _work.Agent.AutoRetryTransient = true;
            _work.Agent.EnableThinking = true; _work.ExpandThinking = false; _work.Agent.LoadAgentsMd = true;
            _work.ShowModelBadge = true; _work.Agent.GlobalInstructions = "";
            MarkDirty(); SelectSection("agent");
        });
        var sysBox = new TextBox { Text = _work.Agent.GlobalInstructions ?? "", AcceptsReturn = true, Height = 96, TextWrapping = TextWrapping.Wrap, Watermark = "Optional system instructions appended to every session…" };
        sysBox.TextChanged += (_, _) => { _work.Agent.GlobalInstructions = sysBox.Text ?? ""; MarkDirty(); };
        p.Children.Add(CardGroup("Execution",
            Row("Max iterations per turn", "Safety cap on autonomous tool loops per prompt.", IntBox(_work.Agent.MaxIterations, 1, 200, v => _work.Agent.MaxIterations = v), "agent"),
            Row("Agent turn timeout (s)", "Maximum seconds for a single turn.", IntBox(_work.Agent.AgentTimeoutSeconds, 10, 3600, v => _work.Agent.AgentTimeoutSeconds = v), "agent"),
            Row("Auto-retry transient errors", "Retry network/429/5xx failures automatically.", Toggle(_work.Agent.AutoRetryTransient, v => _work.Agent.AutoRetryTransient = v), "agent"),
            Row("Enable thinking / reasoning", "Request extended thinking when supported.", Toggle(_work.Agent.EnableThinking, v => _work.Agent.EnableThinking = v), "agent"),
            Row("Expand thinking blocks", "Show <think> reasoning cards open by default.", Toggle(_work.ExpandThinking, v => _work.ExpandThinking = v), "agent"),
            Row("Load AGENTS.md / CLAUDE.md", "Inject project-level instruction files.", Toggle(_work.Agent.LoadAgentsMd, v => _work.Agent.LoadAgentsMd = v), "agent"),
            Row("Show model badge on replies", "Display model name in assistant headers.", Toggle(_work.ShowModelBadge, v => _work.ShowModelBadge = v), "agent")));
        p.Children.Add(CardGroup("Global Instructions", sysBox));
        return p;
    }

    // ---- 5. Context & Memory ----
    Control BuildContextPage()
    {
        var p = PageHeader("Context & Memory", "Token budgeting, auto-compaction, custom context files, and ignore rules.", () =>
        {
            _work.Agent.AutoCompressContext = true; _work.Agent.CompressThresholdPercent = 80; _work.Agent.AutoSummarizeContext = true;
            _work.Agent.CustomContextFiles.Clear();
            _work.Agent.IgnorePatterns = new List<string> { "node_modules", ".git", "bin", "obj", "dist", ".vs" };
            MarkDirty(); SelectSection("context");
        });
        var dbgBtn = new Button { Content = "Open Context Debugger…" };
        dbgBtn.Click += (_, _) => SelectSection("inspector");
        p.Children.Add(CardGroup("Context Management",
            Row("Auto-compact context", "Automatically summarize older messages near context limit.", Toggle(_work.Agent.AutoCompressContext, v => _work.Agent.AutoCompressContext = v), "context"),
            Row("Auto-summarize on compact", "Use the active model to generate a concise summary.", Toggle(_work.Agent.AutoSummarizeContext, v => _work.Agent.AutoSummarizeContext = v), "context"),
            Row("Compaction threshold (%)", "Trigger compaction when context exceeds this percentage.", IntBox(_work.Agent.CompressThresholdPercent, 40, 98, v => _work.Agent.CompressThresholdPercent = v), "context"),
            Row("Context & Prompt Debugger", "Inspect the exact system prompt sent to the model.", dbgBtn, "context")));
        p.Children.Add(CardGroup("Custom Context & Ignore Rules",
            ListEditorRow("Custom context files", "Files always included in Code mode context.", _work.Agent.CustomContextFiles, "e.g. docs/ARCHITECTURE.md", "context"),
            ListEditorRow("Ignore patterns", "Directories and patterns skipped during workspace indexing.", _work.Agent.IgnorePatterns, "e.g. .venv or build", "context")));
        return p;
    }

    // ---- 6. Permissions & Security ----
    Control BuildPermissionsPage()
    {
        var p = PageHeader("Permissions & Security", "Control file edits, terminal execution, trusted folders, and all 13 capability policies.", () =>
        {
            _work.AutoAcceptEdits = false; _work.AutoApproveCommands = false;
            _work.Permissions = new PermissionSettings();
            MarkDirty(); SelectSection("permissions");
        });

        p.Children.Add(CardGroup("Approval Modes",
            Row("Auto-accept file edits", "Skip confirmation prompts when writing or editing files inside workspace.", Toggle(_work.AutoAcceptEdits, v => _work.AutoAcceptEdits = v), "permissions"),
            Row("Auto-approve terminal commands", "Skip confirmation prompts when running shell commands.", Toggle(_work.AutoApproveCommands, v => _work.AutoApproveCommands = v), "permissions"),
            Row("Read-only safe mode", "Block all file writes, deletes, and shell commands.", Toggle(_work.Permissions.ReadOnlyMode, v => _work.Permissions.ReadOnlyMode = v), "permissions"),
            Row("Ask outside workspace", "Always prompt when accessing paths outside the active folder.", Toggle(_work.Permissions.AskOutsideWorkspace, v => _work.Permissions.AskOutsideWorkspace = v), "permissions"),
            ListEditorRow("Trusted directories", "Additional directories allowed without outside-workspace prompts.", _work.Permissions.TrustedDirectories, "/path/to/trusted/dir", "permissions")));

        Control PolicyRow(string label, PermissionAction cur, Action<PermissionAction> set)
        {
            var opts = new[] { "Allow", "Ask", "Deny" };
            return Row(label, "", Drop(opts, cur.ToString(), s =>
            {
                if (Enum.TryParse<PermissionAction>(s, true, out var pa)) set(pa);
            }, 130), "permissions");
        }

        var pm = _work.Permissions;
        p.Children.Add(CardGroup("Capability Policies",
            PolicyRow("File Read", pm.FileRead, v => pm.FileRead = v),
            PolicyRow("File Create", pm.FileCreate, v => pm.FileCreate = v),
            PolicyRow("File Modify", pm.FileModify, v => pm.FileModify = v),
            PolicyRow("File Delete", pm.FileDelete, v => pm.FileDelete = v),
            PolicyRow("Terminal Exec", pm.TerminalExec, v => pm.TerminalExec = v),
            PolicyRow("External Scripts", pm.ExternalScripts, v => pm.ExternalScripts = v),
            PolicyRow("Browser Access", pm.BrowserAccess, v => pm.BrowserAccess = v),
            PolicyRow("Browser Localhost", pm.BrowserLocalhost, v => pm.BrowserLocalhost = v),
            PolicyRow("Browser External Nav", pm.BrowserExternalNav, v => pm.BrowserExternalNav = v),
            PolicyRow("Network Access", pm.NetworkAccess, v => pm.NetworkAccess = v),
            PolicyRow("Git Operations", pm.GitOps, v => pm.GitOps = v),
            PolicyRow("MCP Tools", pm.McpTools, v => pm.McpTools = v),
            PolicyRow("Custom Tools", pm.CustomTools, v => pm.CustomTools = v)));
        return p;
    }

    // ---- 7. Terminal ----
    Control BuildTerminalPage()
    {
        var p = PageHeader("Terminal", "Shell preferences, timeouts, working directory, and terminal appearance.", () =>
        {
            _work.Terminal = new TerminalSettings();
            MarkDirty(); SelectSection("terminal");
        });
        var t = _work.Terminal;
        var detected = new List<string>();
        if (File.Exists("/bin/bash") || File.Exists("/usr/bin/bash")) detected.Add("bash");
        if (File.Exists("/bin/zsh") || File.Exists("/usr/bin/zsh")) detected.Add("zsh");
        if (File.Exists("/bin/sh")) detected.Add("sh");
        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var sh in detected)
            pills.Children.Add(new Border { Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3), Margin = new Thickness(0, 0, 6, 0), Child = new TextBlock { Text = sh, FontFamily = CTheme.Mono, FontSize = 11.5 } });

        var envBox = new TextBox { Text = string.Join("\n", t.EnvironmentVars.Select(kv => $"{kv.Key}={kv.Value}")), AcceptsReturn = true, Height = 64, FontFamily = CTheme.Mono, FontSize = 12, Watermark = "KEY=VALUE" };
        envBox.TextChanged += (_, _) =>
        {
            t.EnvironmentVars.Clear();
            foreach (var line in (envBox.Text ?? "").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) t.EnvironmentVars[line[..eq].Trim()] = line[(eq + 1)..].TrimEnd('\r');
            }
            MarkDirty();
        };

        p.Children.Add(CardGroup("Shell & Execution",
            Row("Detected shells", "Available POSIX shells on this system.", pills, "terminal"),
            Row("Default shell", "Preferred Linux shell.", Drop(new[] { "bash", "zsh", "sh" }, t.DefaultShell, v => t.DefaultShell = v), "terminal"),
            Row("Default working dir", "Optional override (blank = active workspace).", PathRow(t.DefaultWorkingDir, true, v => t.DefaultWorkingDir = v), "terminal"),
            Row("Command timeout (s)", "Max wait for agent commands.", IntBox(t.CommandTimeoutSeconds, 5, 600, v => t.CommandTimeoutSeconds = v), "terminal"),
            Row("Persist across sessions", "Keep terminal tabs open when switching chats.", Toggle(t.PersistAcrossSessions, v => t.PersistAcrossSessions = v), "terminal"),
            Row("Clear on new session", "Clear active terminal output on New Session.", Toggle(t.ClearOnNewSession, v => t.ClearOnNewSession = v), "terminal"),
            Row("Preserve command history", "Enable Up/Down command history in terminal.", Toggle(t.PreserveHistory, v => t.PreserveHistory = v), "terminal")));

        p.Children.Add(CardGroup("Appearance & Layout",
            Row("Panel dock side", "Bottom or Right dock position.", Drop(new[] { "Bottom", "Right" }, t.PanelPosition.ToString(), v => t.PanelPosition = v == "Right" ? PanelDockSide.Right : PanelDockSide.Bottom), "terminal"),
            Row("Panel height (px)", "Default height when docked at Bottom.", IntBox((int)t.PanelHeight, 140, 500, v => t.PanelHeight = v), "terminal"),
            Row("Font family", "Monospace font family.", Text(t.FontFamily, v => t.FontFamily = v, 210), "terminal"),
            Row("Font size", "Terminal font size (9–22).", IntBox((int)t.FontSize, 9, 22, v => t.FontSize = v), "terminal"),
            Row("Font weight", "Regular or SemiBold.", Drop(new[] { "Regular", "SemiBold" }, t.FontWeight, v => t.FontWeight = v), "terminal"),
            Row("Cursor style", "Block, Underline, or Bar.", Drop(new[] { "Block", "Underline", "Bar" }, t.CursorStyle, v => t.CursorStyle = v), "terminal"),
            Row("Cursor blinking", "Blink terminal cursor.", Toggle(t.CursorBlinking, v => t.CursorBlinking = v), "terminal"),
            Row("Background opacity", "Panel opacity (0.5–1.0).", SliderRow(t.BackgroundOpacity, 0.5, 1.0, 0.05, "0.00", v => t.BackgroundOpacity = v), "terminal"),
            Row("Scrollback lines", "Maximum retained output lines.", IntBox(t.ScrollbackLines, 200, 50000, v => t.ScrollbackLines = v), "terminal"),
            new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Environment variables (KEY=VALUE per line)", FontSize = 13 }, envBox } }));
        return p;
    }

    // ---- 8. Browser ----
    Control BuildBrowserPage()
    {
        var p = PageHeader("Browser", "Built-in HTTP/DOM inspector, viewport presets, and URL security.", () =>
        {
            _work.Browser = new BrowserSettings();
            MarkDirty(); SelectSection("browser");
        });
        var b = _work.Browser;
        var clrHist = new Button { Content = "Clear browsing history" };
        clrHist.Click += (_, _) => { b.History?.Clear(); MarkDirty(); Toast("Cleared browser history."); };
        p.Children.Add(CardGroup("General & Viewport",
            Row("Homepage URL", "Initial URL loaded when opening the browser.", Text(b.Homepage, v => b.Homepage = v, 280), "browser"),
            Row("Auto-detect localhost servers", "Scan listening local ports on startup.", Toggle(b.AutoDetectLocalhost, v => b.AutoDetectLocalhost = v), "browser"),
            Row("Default font size", "Browser zoom factor (0.5–2.0).", SliderRow(b.DefaultZoom, 0.5, 2.0, 0.1, "0.0", v => b.DefaultZoom = v), "browser"),
            Row("Default viewport", "Desktop, Tablet, Mobile, or Custom.", Drop(new[] { "Desktop", "Tablet", "Mobile", "Custom" }, b.DefaultViewport, v => b.DefaultViewport = v), "browser"),
            Row("Custom viewport width", "Width in pixels when Custom is selected.", IntBox(b.CustomViewportWidth, 320, 3840, v => b.CustomViewportWidth = v), "browser"),
            Row("Custom viewport height", "Height in pixels when Custom is selected.", IntBox(b.CustomViewportHeight, 240, 2160, v => b.CustomViewportHeight = v), "browser"),
            Row("Browsing history", $"{b.History?.Count ?? 0} URL(s) recorded.", clrHist, "browser")));
        p.Children.Add(CardGroup("Security & Isolation",
            Row("Allow localhost access", "Permit inspecting http://localhost URLs.", Toggle(b.AllowLocalhost, v => b.AllowLocalhost = v), "browser"),
            Row("Block local file:// URLs", "Prevent reading local files via file://.", Toggle(b.BlockLocalFiles, v => b.BlockLocalFiles = v), "browser"),
            Row("Confirm external navigation", "Prompt before navigating to external hosts.", Toggle(b.ConfirmExternalNavigation, v => b.ConfirmExternalNavigation = v), "browser"),
            Row("Isolate sessions", "Keep browser tabs isolated from external profile.", Toggle(b.IsolateSessions, v => b.IsolateSessions = v), "browser"),
            ListEditorRow("Restricted domains", "Domains blocked from navigation.", b.RestrictedDomains, "e.g. internal.corp", "browser")));
        return p;
    }

    // ---- 9. Editor ----
    Control BuildEditorPage()
    {
        var p = PageHeader("Editor", "Code editor font, formatting, encoding, layout, and workspace indexing.", () =>
        {
            _work.Editor = new EditorSettings();
            MarkDirty(); SelectSection("editor");
        });
        var ed = _work.Editor;
        p.Children.Add(CardGroup("Display & Typography",
            Row("Default language", "Fallback syntax mode.", Drop(new[] { "Auto", "C#", "TypeScript", "Python", "JSON", "Markdown" }, ed.DefaultLanguage, v => ed.DefaultLanguage = v), "editor"),
            Row("Font family", "Monospace font family.", Text(ed.FontFamily, v => ed.FontFamily = v, 210), "editor"),
            Row("Font size", "Editor font size (10–22).", IntBox((int)ed.FontSize, 10, 22, v => ed.FontSize = v), "editor"),
            Row("Font weight", "Regular or SemiBold.", Drop(new[] { "Regular", "SemiBold" }, ed.FontWeight, v => ed.FontWeight = v), "editor"),
            Row("Line height", "Vertical line spacing multiplier.", SliderRow(ed.LineHeight, 1.0, 2.2, 0.1, "0.0", v => ed.LineHeight = v), "editor"),
            Row("Show line numbers", "Display line number gutter.", Toggle(ed.ShowLineNumbers, v => ed.ShowLineNumbers = v), "editor"),
            Row("Word wrap", "Wrap long lines inside the editor.", Toggle(ed.WordWrap, v => ed.WordWrap = v), "editor"),
            Row("Show minimap", "Display overview minimap when available.", Toggle(ed.ShowMinimap, v => ed.ShowMinimap = v), "editor"),
            Row("Bracket pair colorization", "Highlight matching brackets.", Toggle(ed.BracketPairColorization, v => ed.BracketPairColorization = v), "editor"),
            Row("Syntax highlighting", "Colorize code tokens.", Toggle(ed.SyntaxHighlighting, v => ed.SyntaxHighlighting = v), "editor")));

        p.Children.Add(CardGroup("Editing, Saving & Layout",
            Row("Tab size", "Spaces per indentation level.", IntBox(ed.TabSize, 1, 8, v => ed.TabSize = v), "editor"),
            Row("Insert spaces", "Use spaces instead of tab characters.", Toggle(ed.InsertSpaces, v => ed.InsertSpaces = v), "editor"),
            Row("Auto-save files", "Automatically save modified tabs after typing.", Toggle(ed.AutoSave, v => ed.AutoSave = v), "editor"),
            Row("Format on save", "Trim trailing whitespace and ensure final newline.", Toggle(ed.FormatOnSave, v => ed.FormatOnSave = v), "editor"),
            Row("Auto-format", "Normalize formatting automatically.", Toggle(ed.AutoFormat, v => ed.AutoFormat = v), "editor"),
            Row("File encoding", "Character encoding used when saving.", Drop(new[] { "utf-8", "utf-8-bom", "ascii" }, ed.FileEncoding, v => ed.FileEncoding = v), "editor"),
            Row("Diff preview", "Open diffs when reviewing changed files.", Toggle(ed.DiffPreview, v => ed.DiffPreview = v), "editor"),
            Row("Confirm file modifications", "Ask before saving dirty files.", Toggle(ed.ConfirmFileModifications, v => ed.ConfirmFileModifications = v), "editor"),
            Row("Default layout", "Single or Split view.", Drop(new[] { "Single", "Split" }, ed.DefaultLayout, v => ed.DefaultLayout = v), "editor"),
            Row("Split orientation", "Horizontal or Vertical split.", Drop(new[] { "Horizontal", "Vertical" }, ed.SplitOrientation.ToString(), v => ed.SplitOrientation = v == "Horizontal" ? SplitOrientation.Horizontal : SplitOrientation.Vertical), "editor"),
            Row("Max indexed file size (KB)", "Skip files larger than this in quick-open.", IntBox(ed.MaxIndexFileSizeKb, 64, 10240, v => ed.MaxIndexFileSizeKb = v), "editor"),
            ListEditorRow("Excluded directories", "Folders skipped during quick-open search.", ed.ExcludedDirectories, "e.g. dist", "editor")));
        return p;
    }

    // ---- 10. Git ----
    Control BuildGitPage()
    {
        var p = PageHeader("Git", "Repository detection, auto-checkpoints, commit confirmations, and sensitive file guards.", () =>
        {
            _work.Git = new GitSettings();
            MarkDirty(); SelectSection("git");
        });
        var g = _work.Git;
        p.Children.Add(CardGroup("Git Integration",
            Row("Auto-detect repositories", "Show branch pill in the top bar for Git workspaces.", Toggle(g.AutoDetectRepos, v => g.AutoDetectRepos = v), "git"),
            Row("Show current branch", "Display branch name in toolbar and Git panel.", Toggle(g.ShowCurrentBranch, v => g.ShowCurrentBranch = v), "git"),
            Row("Confirm commits", "Prompt before staging and committing changes.", Toggle(g.ConfirmCommits, v => g.ConfirmCommits = v), "git"),
            Row("Auto change summaries", "Generate change summaries for modified files.", Toggle(g.AutoChangeSummaries, v => g.AutoChangeSummaries = v), "git"),
            Row("Auto-checkpoints before AI turns", "Run git stash push -u before each Code turn.", Toggle(g.AutoCheckpoints, v => g.AutoCheckpoints = v), "git"),
            ListEditorRow("Excluded sensitive files", "Warn if committing files matching these patterns.", g.ExcludedSensitiveFiles, "e.g. .env", "git")));
        return p;
    }

    // ---- 11. Appearance ----
    Control BuildAppearancePage()
    {
        var p = PageHeader("Appearance & Themes", "Theme preset, custom colors, typography, layout, and animations.", () =>
        {
            _work.Appearance = new AppearanceSettings();
            _work.ChatFontSize = 14.5;
            _work.SendOnEnter = true;
            ThemeManager.Apply(_work); OnLiveApply?.Invoke(_work);
            MarkDirty(); SelectSection("appearance");
        });
        var ap = _work.Appearance;
        void ApplyNow() { ThemeManager.Apply(_work); OnLiveApply?.Invoke(_work); MarkDirty(); }

        var expTheme = new Button { Content = "Export theme JSON…" };
        expTheme.Click += async (_, _) =>
        {
            var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Theme", SuggestedFileName = "cindercode-theme.json", DefaultExtension = "json" });
            if (f?.TryGetLocalPath() is { Length: > 0 } path)
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(ThemeManager.Current, new JsonSerializerOptions { WriteIndented = true }));
                Toast("Exported theme to " + Path.GetFileName(path));
            }
        };
        var impTheme = new Button { Content = "Import theme JSON…" };
        impTheme.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Theme JSON", AllowMultiple = false });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } path)
            {
                try
                {
                    var preset = JsonSerializer.Deserialize<ThemePreset>(await File.ReadAllTextAsync(path));
                    if (preset != null) { ap.CustomTheme = preset; ap.ThemeName = "Custom"; ApplyNow(); SelectSection("appearance"); Toast("Imported custom theme."); }
                }
                catch (Exception ex) { Toast("Invalid theme JSON: " + ex.Message, true); }
            }
        };

        p.Children.Add(CardGroup("Theme & Colors",
            Row("Theme preset", "Instant live preview across all windows.", Drop(ThemeManager.AllThemeNames(), ap.ThemeName, v => { ap.ThemeName = v; ApplyNow(); }), "appearance"),
            Row("Accent color override", "Hex color (blank = theme default).", Text(ap.AccentColor, v => { ap.AccentColor = v; ApplyNow(); }, 130), "appearance"),
            Row("Custom UI background", "Hex override for main background.", Text(ap.CustomUiBg, v => { ap.CustomUiBg = v; ApplyNow(); }, 130), "appearance"),
            Row("Custom editor background", "Hex override for editor/code background.", Text(ap.CustomEditorBg, v => { ap.CustomEditorBg = v; ApplyNow(); }, 130), "appearance"),
            Row("Import / Export theme", "Share or load custom JSON themes.", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { impTheme, expTheme } }, "appearance")));

        p.Children.Add(CardGroup("Layout & Typography",
            Row("Sidebar position", "Left or Right side of the window.", Drop(new[] { "Left", "Right" }, ap.SidebarPosition.ToString(), v => { ap.SidebarPosition = v == "Right" ? SidebarSide.Right : SidebarSide.Left; ApplyNow(); }), "appearance"),
            Row("UI font family", "System UI font.", Text(ap.UiFontFamily, v => { ap.UiFontFamily = v; ApplyNow(); }, 210), "appearance"),
            Row("UI font size", "Global UI text size (11–20).", IntBox((int)ap.UiFontSize, 11, 20, v => { ap.UiFontSize = v; ApplyNow(); }), "appearance"),
            Row("Chat font size", "Transcript message font size (11–22).", SliderRow(_work.ChatFontSize, 11, 22, 0.5, "0.0", v => { _work.ChatFontSize = v; MarkDirty(); }), "appearance"),
            Row("Line height", "UI/chat line spacing.", SliderRow(ap.LineHeight, 1.1, 2.0, 0.05, "0.00", v => { ap.LineHeight = v; ApplyNow(); }), "appearance"),
            Row("Compact mode", "Tighter transcript margins and spacing.", Toggle(ap.CompactMode, v => { ap.CompactMode = v; ApplyNow(); }), "appearance"),
            Row("Squared corners", "Reduce corner radii to crisp 2–3px.", Toggle(ap.SquaredCorners, v => { ap.SquaredCorners = v; ApplyNow(); }), "appearance"),
            Row("Window opacity", "Main window transparency (0.75–1.0).", SliderRow(ap.WindowOpacity, 0.75, 1.0, 0.05, "0.00", v => { ap.WindowOpacity = v; ApplyNow(); }), "appearance"),
            Row("Enable animations", "Smooth UI transitions.", Toggle(ap.EnableAnimations, v => { ap.EnableAnimations = v; MarkDirty(); }), "appearance"),
            Row("Send on Enter", "Enter sends; Shift+Enter inserts a newline (Ctrl+Enter sends when off).", Toggle(_work.SendOnEnter, v => _work.SendOnEnter = v), "appearance")));
        return p;
    }

    // ---- 12. Keyboard Shortcuts ----
    Control BuildShortcutsPage()
    {
        var p = PageHeader("Keyboard Shortcuts", "Click any shortcut pill to press a new key combination (Esc cancels).", () =>
        {
            _work.Shortcuts = DefaultShortcuts.Create();
            MarkDirty(); SelectSection("shortcuts");
        });
        var rows = new List<Control>();
        var counts = _work.Shortcuts.GroupBy(x => x.Gesture, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var sc in _work.Shortcuts)
        {
            var item = sc;
            bool conflict = !string.IsNullOrEmpty(item.Gesture) && counts.GetValueOrDefault(item.Gesture) > 1;
            var btn = new Button
            {
                Content = conflict ? $"⚠ {item.Gesture}" : item.Gesture,
                FontFamily = CTheme.Mono, FontSize = 12, Padding = new Thickness(10, 4),
                Foreground = conflict ? CTheme.Red : CTheme.Text
            };
            btn.Click += (_, _) =>
            {
                _capturingShortcut = true;
                btn.Content = "Press keys…";
                void OnKey(object sender, KeyEventArgs e)
                {
                    if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;
                    e.Handled = true;
                    _capturingShortcut = false;
                    KeyDown -= OnKey;
                    if (e.Key == Key.Escape) { SelectSection("shortcuts"); return; }
                    var mods = new List<string>();
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) mods.Add("Ctrl");
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) mods.Add("Shift");
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) mods.Add("Alt");
                    if (mods.Count == 0) { Toast("Shortcut must include Ctrl, Shift, or Alt.", true); SelectSection("shortcuts"); return; }
                    mods.Add(e.Key.ToString());
                    item.Gesture = string.Join("+", mods);
                    MarkDirty(); SelectSection("shortcuts");
                }
                KeyDown += OnKey;
            };
            rows.Add(Row(item.Label, item.ActionId, btn, "shortcuts"));
        }
        p.Children.Add(CardGroup("Global & Panel Shortcuts", rows.ToArray()));
        return p;
    }

    // ---- 13. Addons & Skills ----
    Control BuildAddonsPage()
    {
        var p = PageHeader("Addons & Skills", "Install Git repos, npm packages, or local folders; inspect discovered skills, prompts, and extension tools.", () =>
        {
            _work.ScanExternalSkillDirs = true;
            MarkDirty(); SelectSection("addons");
        });
        var srcBox = new TextBox { Watermark = "owner/repo, npm:pkg, URL, or local folder…", Width = 320 };
        var browseBtn = new Button { Content = "Folder…" };
        browseBtn.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose addon folder", AllowMultiple = false });
            if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { Length: > 0 } path) srcBox.Text = path;
        };
        var instBtn = new Button { Content = "Install", Classes = { "primary" } };
        instBtn.Click += async (_, _) =>
        {
            var src = (srcBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(src)) return;
            instBtn.IsEnabled = false;
            var (ok, msg, _) = await AddonManager.InstallAsync(_work, src);
            Toast(msg, !ok);
            instBtn.IsEnabled = true;
            if (ok) { srcBox.Text = ""; Storage.SaveSettings(_work); MarkDirty(); SelectSection("addons"); }
        };
        var reloadBtn = new Button { Content = "Reload All" };
        reloadBtn.Click += async (_, _) => { AddonManager.Invalidate(); await McpManager.SyncServersAsync(_work); SelectSection("addons"); Toast("Reloaded addons & skills."); };
        var openPkgBtn = new Button { Content = "Open packages folder" };
        openPkgBtn.Click += (_, _) => OpenPath(AddonManager.PackagesDir);

        p.Children.Add(CardGroup("Install & Discovery",
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { srcBox, browseBtn, instBtn, reloadBtn, openPkgBtn } },
            Row("Scan external skill dirs", "Also scan ~/.claude/skills, ~/.agents/skills, etc.", Toggle(_work.ScanExternalSkillDirs, v => _work.ScanExternalSkillDirs = v), "addons")));

        var pkgList = new StackPanel { Spacing = 8 };
        if (_work.Addons.Count == 0)
            pkgList.Children.Add(new TextBlock { Text = "No addons installed yet.", Foreground = CTheme.Muted, FontSize = 12.5 });
        foreach (var a in _work.Addons.ToList())
        {
            var ad = a;
            var toggle = Toggle(ad.Enabled, v => { ad.Enabled = v; AddonManager.Invalidate(); });
            var upd = new Button { Content = "Update", FontSize = 11.5, Padding = new Thickness(8, 3) };
            upd.Click += async (_, _) => { var (ok, m, _) = await AddonManager.InstallAsync(_work, ad.Source); if (ok) Storage.SaveSettings(_work); Toast(m, !ok); SelectSection("addons"); };
            var openDir = new Button { Content = "Open", FontSize = 11.5, Padding = new Thickness(8, 3) };
            openDir.Click += (_, _) => { if (!string.IsNullOrEmpty(ad.InstallPath)) OpenPath(ad.InstallPath); };
            var rm = new Button { Content = "Remove", FontSize = 11.5, Padding = new Thickness(8, 3) };
            rm.Click += (_, _) => { AddonManager.Remove(_work, ad); Storage.SaveSettings(_work); MarkDirty(); SelectSection("addons"); };
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { toggle, upd, openDir, rm } };
            pkgList.Children.Add(Row($"{ad.Name} v{ad.Version}", ad.Source, right, "addons"));
        }
        p.Children.Add(CardGroup($"Installed Packages ({_work.Addons.Count})", pkgList));

        var cat = AddonManager.LoadCatalog(_work, _work.LastFolder, true);
        var disc = new StackPanel { Spacing = 6 };
        disc.Children.Add(new TextBlock { Text = $"Skills ({cat.Skills.Count}): " + (cat.Skills.Count == 0 ? "none" : string.Join(", ", cat.Skills.Select(s => $"/skill:{s.Name}"))), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        disc.Children.Add(new TextBlock { Text = $"Prompts ({cat.Prompts.Count}): " + (cat.Prompts.Count == 0 ? "none" : string.Join(", ", cat.Prompts.Select(pt => $"/{pt.Name}"))), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        disc.Children.Add(new TextBlock { Text = $"Extension Tools ({cat.Tools.Count}): " + (cat.Tools.Count == 0 ? "none" : string.Join(", ", cat.Tools.Select(t => t.Name))), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        disc.Children.Add(new TextBlock { Text = $"Addon MCP Servers ({cat.McpServers.Count}): " + (cat.McpServers.Count == 0 ? "none" : string.Join(", ", cat.McpServers.Select(m => $"{m.Name} ({m.Status})"))), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        p.Children.Add(CardGroup("Discovered Skills, Prompts & Extensions", disc));
        return p;
    }

    // ---- 14. MCP & Hooks ----
    Control BuildMcpPage()
    {
        var p = PageHeader("MCP & Hooks", "Manage Model Context Protocol stdio servers and custom lifecycle hooks.", () =>
        {
            _work.McpServers.Clear(); _work.Hooks.Clear();
            MarkDirty(); SelectSection("mcp");
        });

        var mcpList = new StackPanel { Spacing = 8 };
        foreach (var srv in _work.McpServers.ToList())
        {
            var s = srv;
            var nameTb = Text(s.Name, v => s.Name = v, 130);
            var cmdTb = Text(s.Command, v => s.Command = v, 140);
            var argsTb = Text(s.Args, v => s.Args = v, 160);
            var permDrop = Drop(new[] { "Allow", "Ask", "Deny" }, s.Permission.ToString(), v => { if (Enum.TryParse<PermissionAction>(v, true, out var pa)) s.Permission = pa; }, 90);
            var en = Toggle(s.Enabled, v => s.Enabled = v);
            var rm = new Button { Content = "Remove", FontSize = 11.5, Padding = new Thickness(8, 3) };
            rm.Click += (_, _) => { _work.McpServers.Remove(s); MarkDirty(); SelectSection("mcp"); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { nameTb, cmdTb, argsTb, permDrop, en, rm } };
            mcpList.Children.Add(row);
        }
        var addMcp = new Button { Content = "+ Add MCP server" };
        addMcp.Click += (_, _) => { _work.McpServers.Add(new McpServerConfig { Name = $"server-{_work.McpServers.Count + 1}", Command = "npx", Enabled = true }); MarkDirty(); SelectSection("mcp"); };
        var syncMcp = new Button { Content = "Connect / Refresh" };
        syncMcp.Click += async (_, _) => { await McpManager.SyncServersAsync(_work); Toast($"Synced {_work.McpServers.Count} MCP server(s)."); };
        p.Children.Add(CardGroup("MCP Servers", mcpList, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { addMcp, syncMcp } }));

        // Custom Lifecycle Hooks
        var hookList = new StackPanel { Spacing = 8 };
        foreach (var hk in _work.Hooks.ToList())
        {
            var h = hk;
            var evDrop = Drop(new[] { "BeforeTask", "AfterTask", "BeforeTool", "AfterTool" }, h.Event, v => h.Event = v, 120);
            var patTb = Text(h.ToolPattern, v => h.ToolPattern = v, 110);
            var cmdTb = Text(h.Command, v => h.Command = v, 210);
            var en = Toggle(h.Enabled, v => h.Enabled = v);
            var rm = new Button { Content = "Remove", FontSize = 11.5, Padding = new Thickness(8, 3) };
            rm.Click += (_, _) => { _work.Hooks.Remove(h); MarkDirty(); SelectSection("mcp"); };
            hookList.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { evDrop, patTb, cmdTb, en, rm } });
        }
        var addHook = new Button { Content = "+ Add hook" };
        addHook.Click += (_, _) => { _work.Hooks.Add(new HookConfig { Event = "AfterTool", ToolPattern = "*", Command = "", Enabled = true }); MarkDirty(); SelectSection("mcp"); };
        p.Children.Add(CardGroup("Custom Lifecycle Hooks", hookList, addHook));
        return p;
    }

    // ---- 15. Usage & Statistics ----
    Control BuildUsagePage()
    {
        var p = PageHeader("Usage & Statistics", "Cumulative token counts, estimated vs. reported cost, and breakdowns.");
        var ledger = UsageLedger.Records;
        long totalIn = ledger.Sum(e => (long)e.InputTokens), totalOut = ledger.Sum(e => (long)e.OutputTokens);
        double repCost = ledger.Sum(e => e.ProviderReportedCostUsd ?? 0), estCost = ledger.Sum(e => e.EstimatedCostUsd);

        var clrBtn = new Button { Content = "Clear usage stats" };
        clrBtn.Click += (_, _) => { UsageLedger.ClearAll(); SelectSection("usage"); Toast("Cleared usage ledger."); };

        p.Children.Add(CardGroup("Summary",
            Row("Total requests", "Recorded API completions.", new TextBlock { Text = ledger.Count.ToString("N0"), FontFamily = CTheme.Mono }, "usage"),
            Row("Input tokens", "Prompt + cached tokens.", new TextBlock { Text = totalIn.ToString("N0"), FontFamily = CTheme.Mono }, "usage"),
            Row("Output tokens", "Completion tokens.", new TextBlock { Text = totalOut.ToString("N0"), FontFamily = CTheme.Mono }, "usage"),
            Row("Reported / Estimated cost", "Provider-reported vs. estimated USD.", new TextBlock { Text = $"${repCost:0.0000} / ${estCost:0.0000}", FontFamily = CTheme.Mono }, "usage"),
            clrBtn));

        Control Breakdown(string title, IEnumerable<(string Key, int Calls, long Tok, double Cost)> rows)
        {
            var sp = new StackPanel { Spacing = 4 };
            foreach (var r in rows.Take(10))
                sp.Children.Add(Row(r.Key, $"{r.Calls} calls · {ModelLimits.FormatTokens(r.Tok)} tokens", new TextBlock { Text = $"${r.Cost:0.0000}", FontFamily = CTheme.Mono }));
            if (sp.Children.Count == 0) sp.Children.Add(new TextBlock { Text = "No data yet.", Foreground = CTheme.Muted, FontSize = 12 });
            return CardGroup(title, sp);
        }

        p.Children.Add(Breakdown("By Provider", ledger.GroupBy(e => e.Provider ?? "?").Select(g => (g.Key, g.Count(), g.Sum(x => (long)x.InputTokens + x.OutputTokens), g.Sum(x => x.ProviderReportedCostUsd ?? x.EstimatedCostUsd)))));
        p.Children.Add(Breakdown("By Model", ledger.GroupBy(e => e.Model ?? "?").Select(g => (g.Key, g.Count(), g.Sum(x => (long)x.InputTokens + x.OutputTokens), g.Sum(x => x.ProviderReportedCostUsd ?? x.EstimatedCostUsd)))));
        p.Children.Add(Breakdown("By Project", ledger.GroupBy(e => string.IsNullOrEmpty(e.Project) ? "(Chat)" : Path.GetFileName(e.Project.TrimEnd('/'))).Select(g => (g.Key, g.Count(), g.Sum(x => (long)x.InputTokens + x.OutputTokens), g.Sum(x => x.ProviderReportedCostUsd ?? x.EstimatedCostUsd)))));
        return p;
    }

    // ---- 16. Request Inspector & Context Debugger ----
    Control BuildInspectorPage()
    {
        var p = PageHeader("Request Inspector & Context Debugger", "Inspect HTTP payloads, system prompts, and agent execution logs.");
        var traces = UsageLedger.InspectorEntries;
        var selDrop = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        selDrop.ItemsSource = traces.Select((t, i) => $"#{i + 1} · {t.Timestamp:HH:mm:ss} · {t.Provider} · {t.Model} ({t.StatusCode})").ToList();
        var hdrBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 90, FontFamily = CTheme.Mono, FontSize = 11.5 };
        var reqBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 120, FontFamily = CTheme.Mono, FontSize = 11.5 };
        var resBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 120, FontFamily = CTheme.Mono, FontSize = 11.5 };
        selDrop.SelectionChanged += (_, _) =>
        {
            int idx = selDrop.SelectedIndex;
            if (idx >= 0 && idx < traces.Count)
            {
                var tr = traces[idx];
                hdrBox.Text = $"URL: {tr.Url}\nStatus: {tr.StatusCode} · {tr.LatencyMs} ms\nError: {tr.Error}\n{tr.RequestHeaders}";
                reqBox.Text = tr.RequestJson ?? "";
                resBox.Text = tr.ResponseJson ?? "";
            }
        };
        if (traces.Count > 0) selDrop.SelectedIndex = 0;

        var expBundle = new Button { Content = "Export debug bundle (JSON)…" };
        expBundle.Click += async (_, _) =>
        {
            var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Debug Bundle", SuggestedFileName = "cindercode-debug.json", DefaultExtension = "json" });
            if (f?.TryGetLocalPath() is { Length: > 0 } path)
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { traces, UsageLedger.AgentLogs }, new JsonSerializerOptions { WriteIndented = true }));
                Toast("Exported debug bundle.");
            }
        };

        p.Children.Add(CardGroup("HTTP Traces", selDrop, hdrBox, reqBox, resBox, expBundle));

        var sysPrompt = Agent.BuildSystemPrompt(_work, new Session { Mode = _work.ActiveMode, Folder = _work.LastFolder });
        var ctxBox = new TextBox { Text = sysPrompt, IsReadOnly = true, AcceptsReturn = true, Height = 140, FontFamily = CTheme.Mono, FontSize = 11.5 };
        p.Children.Add(CardGroup("Context & Prompt Debugger", ctxBox));

        var logBox = new TextBox { Text = string.Join("\n", UsageLedger.AgentLogs), IsReadOnly = true, AcceptsReturn = true, Height = 140, FontFamily = CTheme.Mono, FontSize = 11.5 };
        p.Children.Add(CardGroup("Agent Execution Logs", logBox));
        return p;
    }

    // ---- 17. Advanced ----
    Control BuildAdvancedPage()
    {
        var p = PageHeader("Advanced", "Data folders, diagnostics, and runtime environment details.");
        var openData = new Button { Content = "Open CinderCode data folder" };
        openData.Click += (_, _) => OpenPath(Storage.Dir);
        var openSess = new Button { Content = "Open sessions folder" };
        openSess.Click += (_, _) => OpenPath(Storage.SessionsPath);

        p.Children.Add(CardGroup("Storage & Folders",
            Row("Data directory", Storage.Dir, openData, "advanced"),
            Row("Sessions directory", Storage.SessionsPath, openSess, "advanced")));

        p.Children.Add(CardGroup("Runtime & Platform",
            Row("Operating system", RuntimeInformation.OSDescription, new TextBlock { Text = RuntimeInformation.OSArchitecture.ToString(), FontFamily = CTheme.Mono }, "advanced"),
            Row(".NET Runtime", RuntimeInformation.FrameworkDescription, new TextBlock { Text = "Avalonia 11.2.8", FontFamily = CTheme.Mono }, "advanced")));
        return p;
    }

    // ---- Import / Export ----
    async Task ImportAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Settings", AllowMultiple = false });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { Length: > 0 } path) return;
        try
        {
            _work = Storage.ImportSettings(path, _work);
            _work.Normalize();
            ThemeManager.Apply(_work);
            OnLiveApply?.Invoke(_work);
            MarkDirty();
            SelectSection(_activeSection);
            Toast("Imported settings from " + Path.GetFileName(path));
        }
        catch (Exception ex) { Toast("Import failed: " + ex.Message, true); }
    }

    async Task ExportAsync()
    {
        var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Settings", SuggestedFileName = "cindercode-settings.json", DefaultExtension = "json" });
        if (f?.TryGetLocalPath() is not { Length: > 0 } path) return;
        try
        {
            Storage.ExportSettings(_work, path, includeSecrets: false);
            Toast("Exported settings (API keys excluded) to " + Path.GetFileName(path));
        }
        catch (Exception ex) { Toast("Export failed: " + ex.Message, true); }
    }

    static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false }); }
        catch { }
    }
}
