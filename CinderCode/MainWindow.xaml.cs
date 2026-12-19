using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;
using System.Windows.Threading;
using AgentCode.Llm;
using AgentCode.Panels;
using Microsoft.Win32;

namespace AgentCode;

public partial class MainWindow : Window
{
    AppSettings _settings;
    readonly List<Session> _sessions = new();
    Session _cur;
    readonly Agent _agent = new();
    CancellationTokenSource _cts;
    bool _busy;
    readonly Dictionary<string, ToolCard> _cards = new();
    readonly HashSet<string> _collapsed = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(110) };
    DateTime _busySince;
    string _statusBase = "";
    string _filter = "";
    bool _restoring, _recentsMode;
    readonly List<Session> _hist = new();
    int _hi = -1;
    int _spin;
    static readonly string[] Spinner = { "·", "✢", "✳", "✶", "✻", "✽", "✻", "✶", "✳", "✢" };

    // Integrated workspace panels
    TerminalPanel _terminalPanel;
    BrowserPanel _browserPanel;
    EditorPanel _editorPanel;
    GitPanel _gitPanel;
    string _activeRightMode = ""; // "" | "browser" | "editor" | "git" | "terminal"
    bool _terminalOpen;

    // Live SSE streaming bubble (incremental smooth character reveal + zero-flicker Markdown)
    Border _streamCard;
    MdStreamHost _streamHost;
    UsagePopup _openUsagePopup;
    readonly StringBuilder _streamSb = new();
    readonly DispatcherTimer _streamRenderTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(18) };
    int _streamShownLen;
    double _lastStreamScrollHeight;
    bool _hasAnimatedEmpty;
    Session _lastChatSession;
    Session _lastCodeSession;
    readonly List<AttachmentItem> _pendingAttachments = new();
    bool _changesExpanded;
    bool IsChatMode => string.Equals(_cur?.Mode, "chat", StringComparison.OrdinalIgnoreCase);

    static readonly string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    public MainWindow()
    {
        InitializeComponent();
        _settings = Storage.LoadSettings();
        ThemeManager.Apply(_settings);

        foreach (var s in Storage.LoadSessions())
        {
            if (s.Messages.Count == 0) { Storage.DeleteSession(s); continue; }
            _sessions.Add(s);
        }

        _agent.RequestApproval = (call, outside) =>
            _cards.TryGetValue(call.Id, out var c) ? c.AskAsync(outside) : Task.FromResult(ApprovalResult.Allow);
        void OnUi(Action a) => Dispatcher.BeginInvoke(() => { try { a(); } catch (Exception ex) { App.LogCrash("UiCallback", ex); } });
        _agent.OnStreamStart = model => OnUi(() => StartStreamBubble(model));
        _agent.OnStreamDelta = delta => OnUi(() => AppendStreamDelta(delta));
        _agent.OnStreamEnd = () => OnUi(RemoveStreamBubble);
        _agent.OnAssistant = m => OnUi(() => { bool hadStream = _streamCard != null; RemoveStreamBubble(); RenderAssistant(m, hadStream); ScrollDown(); });
        _agent.OnToolStart = call => OnUi(() => { if (_cards.TryGetValue(call.Id, out var c)) c.SetRunning(); });
        _agent.OnToolDone = (call, res, denied) => OnUi(() => { if (_cards.TryGetValue(call.Id, out var c)) c.SetDone(res.Output, res.IsError, denied); });
        _agent.OnStatus = s => OnUi(() => { _statusBase = s; UpdateStatusText(); });
        _agent.OnUsage = _ => OnUi(() => { UpdateRing(); _openUsagePopup?.Refresh(); });
        _agent.OnFolderRenamed = _ => OnUi(() => { Storage.SaveSettings(_settings); Storage.SaveSession(_cur); RefreshAll(); });
        _agent.OnCompacted = msg => OnUi(() => { AddInfoCard("Auto-Compacted Context", msg); UpdateRing(); _openUsagePopup?.Refresh(); });
        _agent.OnFilesChanged = () => OnUi(() => { RebuildChangesBar(); Storage.SaveSession(_cur); });
        _timer.Tick += (_, _) => UpdateStatusText();
        _streamRenderTimer.Tick += (_, _) => AdvanceSmoothStream();

        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            RootBorder.Margin = max ? new Thickness(7) : new Thickness(0);
            MaxBtn.Content = max ? "" : "";
        };
        SourceInitialized += (_, _) => Theme.DarkTitleBar(this, !ThemeManager.Current.IsLight);
        Closing += MainWindow_Closing;

        InitStartupSession();
        ApplyAppearanceLayout();
        RefreshAll();

        Loaded += (_, _) =>
        {
            Anim.In(RootBorder.Child, 0, 350);
            Input.Focus();
            _ = McpManager.SyncServersAsync(_settings);
            if (NeedsSetup())
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => OpenSettings(null, "providers"));
            else
                _ = SyncMissingModelsAsync();
        };
    }

    void InitStartupSession()
    {
        string defMode = _settings.ActiveMode == "chat" ? "chat" : "code";
        if (_settings.RestoreWorkspaceOnStartup && _settings.StartupBehavior == StartupBehavior.RestoreLastWorkspace)
        {
            var prev = _sessions.FirstOrDefault(s => s.Id == _settings.ActiveSessionId);
            if (prev != null)
            {
                _cur = prev;
                if (prev.Mode == "chat") _lastChatSession = prev; else _lastCodeSession = prev;
                Push(prev);
                RebuildTranscript();
                return;
            }
            var dir = Directory.Exists(_settings.LastFolder) ? _settings.LastFolder
                : Directory.Exists(_settings.DefaultFolder) ? _settings.DefaultFolder : "";
            _cur = new Session { Mode = defMode, Folder = defMode == "chat" ? "" : dir };
            return;
        }
        if (_settings.StartupBehavior == StartupBehavior.OpenDefaultWorkspace && Directory.Exists(_settings.DefaultFolder))
        {
            _cur = new Session { Mode = defMode, Folder = defMode == "chat" ? "" : _settings.DefaultFolder, FolderAutoCreated = false };
            return;
        }
        _cur = new Session { Mode = defMode };
    }

    void ChatModeTab_Click(object s, RoutedEventArgs e) => SwitchMode("chat");
    void CodeModeTab_Click(object s, RoutedEventArgs e) => SwitchMode("code");

    void SwitchMode(string targetMode)
    {
        if (_busy) return;
        targetMode = targetMode == "chat" ? "chat" : "code";
        if (string.Equals(_cur.Mode, targetMode, StringComparison.OrdinalIgnoreCase)) return;

        if (IsChatMode) _lastChatSession = _cur;
        else _lastCodeSession = _cur;

        _settings.ActiveMode = targetMode;

        if (IsEmpty)
        {
            _cur.Mode = targetMode;
            if (targetMode == "chat") { _cur.Folder = ""; _cur.FolderAutoCreated = false; }
            else if (string.IsNullOrEmpty(_cur.Folder) && Directory.Exists(_settings.DefaultFolder))
                _cur.Folder = _settings.DefaultFolder;
        }
        else
        {
            var saved = targetMode == "chat" ? _lastChatSession : _lastCodeSession;
            if (saved != null && (_sessions.Contains(saved) || saved.Messages.Count == 0))
                _cur = saved;
            else
            {
                var existing = _sessions.FirstOrDefault(x => string.Equals(x.Mode, targetMode, StringComparison.OrdinalIgnoreCase));
                _cur = existing ?? new Session
                {
                    Mode = targetMode,
                    Folder = targetMode == "code" && Directory.Exists(_settings.DefaultFolder) ? _settings.DefaultFolder : ""
                };
            }
            if (_cur.Messages.Count > 0) RebuildTranscript();
            else { Transcript.Children.Clear(); _cards.Clear(); }
        }

        _hasAnimatedEmpty = false;
        Storage.SaveSettings(_settings);
        RefreshAll();
        Input.Focus();
    }

    void MainWindow_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_busy && _settings.ConfirmExitWithActiveTasks)
        {
            var r = MessageBox.Show(this, "An agent task is currently running. Exit anyway?", "Active Task", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
            _cts?.Cancel();
        }
        _isClosed = true;
        _settings.ActiveSessionId = _cur?.Id ?? "";
        if (!string.IsNullOrEmpty(_cur?.Folder)) _settings.LastFolder = _cur.Folder;
        Storage.SaveSettings(_settings);
        _terminalPanel?.DisposeAll();
        _browserPanel?.DisposeAll();
        McpManager.DisposeAll();
    }

    async Task SyncMissingModelsAsync()
    {
        var targets = _settings.Providers.Where(p => p.Configured && (p.ModelsSyncedUtc == DateTime.MinValue || p.ModelsSyncVer < 2 || (p.IsLocal && p.Name == _settings.ActiveProvider))).ToList();
        if (targets.Count == 0) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var counts = await Task.WhenAll(targets.Select(async p =>
            {
                try { return await ModelLimits.SyncModelsAsync(p, cts.Token); }
                catch { return 0; }
            }));
            if (!_isClosed && (counts.Sum() > 0 || targets.Any(t => t.ModelsSyncedUtc != DateTime.MinValue || t.IsLocal)))
            {
                Storage.SaveSettings(_settings);
                RefreshAll();
            }
        }
        catch { }
    }

    bool NeedsSetup() => !_settings.Active().Configured;
    bool IsEmpty => _cur.Messages.Count == 0;

    // ======================= window chrome & panels =======================
    void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Close_Click(object s, RoutedEventArgs e) => Close();

    bool _sideOpen = true;

    void SidebarToggle_Click(object s, RoutedEventArgs e)
    {
        _sideOpen = !_sideOpen;
        if (_sideOpen)
        {
            ShowSideBtn.Visibility = Visibility.Collapsed;
            Anim.AnimateWidth(Sidebar, 290, 220);
        }
        else
            Anim.AnimateWidth(Sidebar, 0, 200, () => ShowSideBtn.Visibility = Visibility.Visible);
    }

    TerminalPanel EnsureTerminalPanel()
    {
        if (_terminalPanel != null) return _terminalPanel;
        _terminalPanel = new TerminalPanel(_settings, () => _cur.Folder);
        _terminalPanel.CloseRequested += () => SetTerminalOpen(false);
        _agent.TerminalPanel = _terminalPanel;
        return _terminalPanel;
    }

    BrowserPanel EnsureBrowserPanel()
    {
        if (_browserPanel != null) return _browserPanel;
        _browserPanel = new BrowserPanel(_settings);
        _browserPanel.CloseRequested += () => OpenRightPanel("");
        _browserPanel.FullscreenToggled += () =>
        {
            if (_browserPanel.IsFullscreen)
            {
                ChatPane.Visibility = Visibility.Collapsed;
                RightSplitter.Visibility = Visibility.Collapsed;
                ChatPaneCol.Width = new GridLength(0);
                RightPanelCol.Width = new GridLength(1, GridUnitType.Star);
            }
            else
            {
                ChatPane.Visibility = Visibility.Visible;
                RightSplitter.Visibility = Visibility.Visible;
                ChatPaneCol.Width = new GridLength(1, GridUnitType.Star);
                RightPanelCol.Width = new GridLength(520);
            }
        };
        _agent.BrowserPanel = _browserPanel;
        return _browserPanel;
    }

    EditorPanel EnsureEditorPanel()
    {
        if (_editorPanel != null) return _editorPanel;
        _editorPanel = new EditorPanel(_settings, () => _cur.Folder);
        _editorPanel.CloseRequested += () => OpenRightPanel("");
        return _editorPanel;
    }

    GitPanel EnsureGitPanel()
    {
        if (_gitPanel != null) return _gitPanel;
        _gitPanel = new GitPanel(_settings, () => _cur.Folder);
        _gitPanel.CloseRequested += () => OpenRightPanel("");
        _gitPanel.BranchChanged += () => _ = UpdateGitChipAsync();
        return _gitPanel;
    }

    void SetTerminalOpen(bool open)
    {
        _terminalOpen = open;
        if (_settings.Terminal.PanelPosition == PanelDockSide.Right)
        {
            BottomPanelHost.Visibility = Visibility.Collapsed;
            BottomSplitter.Visibility = Visibility.Collapsed;
            BottomPanelRow.Height = GridLength.Auto;
            OpenRightPanel(open ? "terminal" : "");
            return;
        }

        if (open)
        {
            var tp = EnsureTerminalPanel();
            tp.EnsureActiveTab();
            BottomPanelHost.Content = tp;
            BottomPanelHost.Visibility = Visibility.Visible;
            BottomSplitter.Visibility = Visibility.Visible;
            BottomPanelRow.Height = new GridLength(Math.Clamp(_settings.Terminal.PanelHeight, 130, 540));
            Anim.In(tp, 8, 150);
            tp.FocusInput();
        }
        else
        {
            BottomPanelHost.Visibility = Visibility.Collapsed;
            BottomSplitter.Visibility = Visibility.Collapsed;
            BottomPanelRow.Height = GridLength.Auto;
        }
    }

    void OpenRightPanel(string mode)
    {
        if (_activeRightMode == mode && mode != "") mode = "";
        _activeRightMode = mode;

        if (string.IsNullOrEmpty(mode))
        {
            ChatPane.Visibility = Visibility.Visible;
            ChatPaneCol.Width = new GridLength(1, GridUnitType.Star);
            RightPanelHost.Visibility = Visibility.Collapsed;
            RightSplitter.Visibility = Visibility.Collapsed;
            RightPanelCol.Width = GridLength.Auto;
            return;
        }

        FrameworkElement panel = mode switch
        {
            "browser" => EnsureBrowserPanel(),
            "editor" => EnsureEditorPanel(),
            "git" => EnsureGitPanel(),
            "terminal" => EnsureTerminalPanel(),
            _ => null
        };
        if (panel == null) return;

        if (mode == "terminal") ((TerminalPanel)panel).EnsureActiveTab();
        if (mode == "git") _ = ((GitPanel)panel).RefreshAsync();

        RightPanelHost.Content = panel;
        RightPanelHost.Visibility = Visibility.Visible;
        RightSplitter.Visibility = Visibility.Visible;
        RightPanelCol.Width = new GridLength(mode == "browser" ? 540 : 460);
        Anim.In(panel, 0, 140);
    }

    void ToggleEditor_Click(object s, RoutedEventArgs e) => OpenRightPanel("editor");
    void ToggleTerminal_Click(object s, RoutedEventArgs e) => SetTerminalOpen(!_terminalOpen);
    void ToggleBrowser_Click(object s, RoutedEventArgs e) => OpenRightPanel("browser");
    void ToggleGit_Click(object s, RoutedEventArgs e) => OpenRightPanel("git");

    void ApplyAppearanceLayout()
    {
        bool rightSide = _settings.Appearance.SidebarPosition == SidebarSide.Right;
        if (rightSide)
        {
            LeftCol.Width = new GridLength(1, GridUnitType.Star);
            RightSideCol.Width = GridLength.Auto;
            Grid.SetColumn(MainArea, 0);
            Grid.SetColumn(Sidebar, 2);
            Sidebar.BorderThickness = new Thickness(1, 0, 0, 0);
        }
        else
        {
            LeftCol.Width = GridLength.Auto;
            RightSideCol.Width = new GridLength(0);
            Grid.SetColumn(Sidebar, 0);
            Grid.SetColumn(MainArea, 1);
            Sidebar.BorderThickness = new Thickness(0, 0, 1, 0);
        }

        bool compact = _settings.Appearance.CompactMode;
        Transcript.Margin = compact ? new Thickness(16, 12, 16, 12) : new Thickness(24, 20, 24, 20);
        ComposerHost.Margin = compact ? new Thickness(16, 0, 16, 8) : new Thickness(24, 0, 24, 12);
    }

    void ApplySettingsLive(AppSettings updated)
    {
        _settings = updated;
        ThemeManager.Apply(_settings);
        ApplyAppearanceLayout();
        _terminalPanel?.ApplySettings();
        _editorPanel?.ApplySettings();
        _ = McpManager.SyncServersAsync(_settings);
        RefreshAll();
    }

    // ======================= refresh =======================
    void RefreshAll()
    {
        var p = _settings.Active();
        AvatarHost.Children.Clear();
        AvatarHost.Children.Add(Theme.BuildAvatar(_settings, 22, 11));
        ProfileText.Text = _settings.DisplayName();
        ProfileSub.Text = "· " + ShortName(p.Name);
        BackBtn.Opacity = _hi > 0 ? 1 : 0.35; FwdBtn.Opacity = _hi < _hist.Count - 1 ? 1 : 0.35;
        UpdateRing();
        UpdateSendMic();
        ModelChipText.Inlines.Clear();
        ModelChipText.Inlines.Add(new System.Windows.Documents.Run(p.Model));
        var eff = ModelLimits.EffectiveEffort(p, p.Model, _settings.Effort);
        if (!string.IsNullOrEmpty(eff))
            ModelChipText.Inlines.Add(new System.Windows.Documents.Run("  " + ModelLimits.EffortLabel(eff)) { Foreground = Theme.Muted, FontSize = 12 });
        ModelChipText.Inlines.Add(new System.Windows.Documents.Run("  " + ShortName(p.Name)) { Foreground = Theme.Muted, FontSize = 11.5 });
        bool chatMode = IsChatMode;
        ChatModeTabBtn.Background = chatMode ? (Brush)FindResource("Selected") : Brushes.Transparent;
        ChatModeTabBtn.Foreground = chatMode ? Theme.Text : Theme.Muted;
        ChatModeTabBtn.FontWeight = chatMode ? FontWeights.SemiBold : FontWeights.Normal;
        CodeModeTabBtn.Background = !chatMode ? (Brush)FindResource("Selected") : Brushes.Transparent;
        CodeModeTabBtn.Foreground = !chatMode ? Theme.Text : Theme.Muted;
        CodeModeTabBtn.FontWeight = !chatMode ? FontWeights.SemiBold : FontWeights.Normal;

        ComputerChip.Visibility = chatMode ? Visibility.Collapsed : Visibility.Visible;
        FolderChip.Visibility = chatMode ? Visibility.Collapsed : Visibility.Visible;
        PermChip.Visibility = chatMode ? Visibility.Collapsed : Visibility.Visible;
        InputHint.Text = chatMode ? "How can I help you today?" : "Describe a task or ask a question";

        PermChipText.Text = _settings.Permissions.ReadOnlyMode ? "Read-only" : _settings.AutoAcceptEdits ? "Auto" : "Ask";
        FolderChipText.Text = FolderLabel(_cur.Folder);
        TitleText.Text = IsEmpty ? (chatMode ? "New chat" : "New session") : _cur.Title;
        Title = IsEmpty ? (chatMode ? "Cinder Chat" : "Cinder Code") : "Cinder Code — " + _cur.Title;
        Scroll.Visibility = IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        EmptyHost.Visibility = IsEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (IsEmpty)
        {
            BuildEmpty(!_hasAnimatedEmpty);
            _hasAnimatedEmpty = true;
        }
        else
        {
            _hasAnimatedEmpty = false;
        }
        RebuildSidebar();
        RebuildChangesBar();
        if (chatMode) GitToggleBtn.Visibility = Visibility.Collapsed;
        else _ = UpdateGitChipAsync();
    }

    async Task UpdateGitChipAsync()
    {
        if (_isClosed || !_settings.Git.AutoDetectRepos || !_settings.Git.ShowCurrentBranch || !GitService.IsRepo(_cur.Folder))
        {
            GitToggleBtn.Visibility = Visibility.Collapsed;
            return;
        }
        var br = await GitService.GetBranchAsync(_cur.Folder);
        if (_isClosed) return;
        if (string.IsNullOrEmpty(br)) GitToggleBtn.Visibility = Visibility.Collapsed;
        else
        {
            GitChipText.Text = "⎇ " + br;
            GitToggleBtn.Visibility = Visibility.Visible;
        }
    }

    static string ShortName(string n) => n.Contains('(') ? n[..n.IndexOf('(')].Trim() : n.Replace("Google ", "");
    static string FolderLabel(string f) => string.IsNullOrEmpty(f) ? "Start from scratch"
        : (Path.GetFileName(f.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : f);

    List<string> RecentFolders() =>
        _sessions.Where(s => !string.IsNullOrEmpty(s.Folder) && Directory.Exists(s.Folder))
            .OrderByDescending(s => s.Updated).Select(s => s.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();

    // ======================= sidebar =======================
    void SearchBox_TextChanged(object s, TextChangedEventArgs e)
    {
        _filter = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildSidebar();
    }

    void RebuildSidebar()
    {
        SidePanel.Children.Clear();
        NewBtn.Background = IsEmpty ? (Brush)FindResource("Selected") : Brushes.Transparent;
        BuildSessionList();

        var rec = SideRow("", "Recents", 0, _recentsMode, null);
        rec.Margin = new Thickness(0, 4, 0, 0);
        rec.MouseLeftButtonUp += (_, _) => { _recentsMode = !_recentsMode; RebuildSidebar(); };
        SidePanel.Children.Add(rec);
    }

    void BuildSessionList()
    {
        var list = _sessions.Where(s => _filter.Length == 0
            || s.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || s.FolderName.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();

        if (list.Count == 0)
        {
            SidePanel.Children.Add(new TextBlock
            {
                Text = _sessions.Count == 0 ? "No sessions yet" : "No matches", Foreground = Theme.Muted, FontSize = 12.5,
                Margin = new Thickness(10, 8, 0, 8)
            });
            return;
        }

        if (_recentsMode)
        {
            SidePanel.Children.Add(new TextBlock { Text = "Recents", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 4, 0, 6) });
            foreach (var s in list.OrderByDescending(x => x.Updated).Take(30))
            {
                var sess = s;
                var row = SideRow(null, s.Title, 0, s == _cur, s.Folder, () => { if (!_busy) DeleteSession(sess); });
                row.MouseLeftButtonUp += (_, _) => { if (!_busy) SelectSession(sess); };
                var del = new MenuItem { Header = "Delete session" };
                del.Click += (_, _) => DeleteSession(sess);
                row.ContextMenu = new ContextMenu { Items = { del } };
                SidePanel.Children.Add(row);
            }
            return;
        }

        var chatSessions = list.Where(s => string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Updated).ToList();
        if (chatSessions.Count > 0)
        {
            SidePanel.Children.Add(new TextBlock { Text = "Chats", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 4, 0, 6) });
            foreach (var s in chatSessions)
            {
                var sess = s;
                var row = SideRow("", s.Title, 0, s == _cur, "Chat conversation", () => { if (!_busy) DeleteSession(sess); });
                row.MouseLeftButtonUp += (_, _) => { if (!_busy) SelectSession(sess); };
                var del = new MenuItem { Header = "Delete chat" };
                del.Click += (_, _) => DeleteSession(sess);
                row.ContextMenu = new ContextMenu { Items = { del } };
                SidePanel.Children.Add(row);
            }
        }

        var codeSessions = list.Where(s => !string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase)).ToList();
        if (codeSessions.Count > 0)
            SidePanel.Children.Add(new TextBlock { Text = "Folders", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, chatSessions.Count > 0 ? 10 : 4, 0, 6) });

        foreach (var g in codeSessions.GroupBy(s => s.Folder).OrderByDescending(g => g.Max(s => s.Updated)))
        {
            bool open = !_collapsed.Contains(g.Key);
            var folder = g.Key;
            var hdr = SideRow((open ? "" : ""), FolderLabel(folder), 0, false, folder);
            hdr.MouseLeftButtonUp += (_, _) => { if (!_collapsed.Add(folder)) _collapsed.Remove(folder); RebuildSidebar(); };
            SidePanel.Children.Add(hdr);
            if (!open) continue;
            foreach (var s in g.OrderByDescending(x => x.Updated))
            {
                var sess = s;
                var row = SideRow(null, s.Title, 28, s == _cur, null, () => { if (!_busy) DeleteSession(sess); });
                row.MouseLeftButtonUp += (_, _) => { if (!_busy) SelectSession(sess); };
                var del = new MenuItem { Header = "Delete session" };
                del.Click += (_, _) => DeleteSession(sess);
                row.ContextMenu = new ContextMenu { Items = { del } };
                SidePanel.Children.Add(row);
            }
        }
    }

    Border SideRow(string glyph, string text, double indent, bool selected, string tooltip, Action onDelete = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (glyph != null)
            g.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });

        var tb = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);

        TextBlock xBtn = null;
        if (onDelete != null)
        {
            xBtn = new TextBlock
            {
                Text = "", FontFamily = new FontFamily(IconFont), FontSize = 10.5, Foreground = Theme.Muted,
                Opacity = 0, IsHitTestVisible = false, Cursor = Cursors.Hand,
                Padding = new Thickness(6, 4, 4, 4), Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, ToolTip = "Delete session"
            };
            xBtn.MouseEnter += (_, _) => xBtn.Foreground = Theme.Red;
            xBtn.MouseLeave += (_, _) => xBtn.Foreground = Theme.Muted;
            xBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; onDelete(); };
            Grid.SetColumn(xBtn, 2);
            g.Children.Add(xBtn);
        }

        var b = new Border
        {
            Child = g, CornerRadius = new CornerRadius(8), Padding = new Thickness(10 + indent, 8, 8, 8), Cursor = Cursors.Hand, ToolTip = tooltip
        };
        if (selected) Anim.Hover(b, (Color)ColorConverter.ConvertFromString(ThemeManager.Current.Selected)!, Colors.Transparent, true);
        else Anim.Hover(b, Theme.HoverColor(), Colors.Transparent);

        if (xBtn != null)
        {
            b.MouseEnter += (_, _) => { xBtn.Opacity = 1; xBtn.IsHitTestVisible = true; };
            b.MouseLeave += (_, _) => { xBtn.Opacity = 0; xBtn.IsHitTestVisible = false; };
        }
        return b;
    }

    void NewSession_Click(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        bool chat = IsChatMode;
        var def = !chat && Directory.Exists(_settings.DefaultFolder) ? _settings.DefaultFolder : "";
        _cur = new Session
        {
            Mode = chat ? "chat" : "code",
            Title = chat ? "New chat" : "New session",
            Folder = chat ? "" : (IsEmpty ? _cur.Folder : def),
            FolderAutoCreated = !chat && IsEmpty && _cur.FolderAutoCreated
        };
        if (chat) _lastChatSession = _cur; else _lastCodeSession = _cur;
        _hasAnimatedEmpty = false;
        Transcript.Children.Clear(); _cards.Clear();
        _terminalPanel?.OnNewChatSession();
        RefreshAll();
        Input.Focus();
    }

    void SelectSession(Session s, bool push = true)
    {
        if (push) Push(s);
        _cur = s;
        if (string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase)) _lastChatSession = s;
        else _lastCodeSession = s;
        _settings.ActiveMode = IsChatMode ? "chat" : "code";
        RebuildTranscript();
        RefreshAll();
    }

    void Push(Session s)
    {
        if (_hi >= 0 && _hi < _hist.Count && _hist[_hi] == s) return;
        if (_hi < _hist.Count - 1) _hist.RemoveRange(_hi + 1, _hist.Count - _hi - 1);
        _hist.Add(s); _hi = _hist.Count - 1;
    }

    void Back_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _hi <= 0) return;
        _hi--; SelectSession(_hist[_hi], false);
    }

    void Forward_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _hi >= _hist.Count - 1) return;
        _hi++; SelectSession(_hist[_hi], false);
    }

    void DeleteSession(Session s)
    {
        if (_busy) return;
        _hist.RemoveAll(x => x == s); _hi = Math.Min(_hi, _hist.Count - 1);
        Storage.DeleteSession(s);
        _sessions.Remove(s);
        if (s == _cur)
        {
            bool chat = string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase);
            _cur = new Session { Mode = chat ? "chat" : "code", Title = chat ? "New chat" : "New session" };
            if (chat) _lastChatSession = _cur; else _lastCodeSession = _cur;
            _hasAnimatedEmpty = false;
            Transcript.Children.Clear(); _cards.Clear();
        }
        RefreshAll();
    }

    // ======================= empty state =======================
    void BuildEmpty(bool animate = true)
    {
        EmptyHost.Children.Clear();
        if (IsChatMode)
        {
            var chatCol = new StackPanel { Width = 440, HorizontalAlignment = HorizontalAlignment.Center };
            var star = new TextBlock { Text = "✻", FontSize = 30, Foreground = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            chatCol.Children.Add(star);
            if (animate) Anim.Bob(star, 2.5, 1100);

            int hr = DateTime.Now.Hour;
            string tod = hr < 12 ? "Good morning" : hr < 17 ? "Good afternoon" : "Good evening";
            var greet = new TextBlock
            {
                Text = $"{tod}, {_settings.DisplayName()}",
                FontSize = 23, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6)
            };
            chatCol.Children.Add(greet);

            var p = _settings.Active();
            var subText = NeedsSetup()
                ? "Connect a provider or local model to start chatting"
                : $"{p.Model} · {ShortName(p.Name)}";
            var subBtn = new TextBlock
            {
                Text = subText, FontSize = 12.5, Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 20), Cursor = Cursors.Hand
            };
            subBtn.MouseLeftButtonUp += (_, _) => { if (NeedsSetup()) OpenSettings(null, "providers"); else ModelChip_Click(null, null); };
            chatCol.Children.Add(subBtn);

            var starters = Card();
            void Starter(string glyph, string label, string prompt) =>
                starters.Children.Add(CardRow(glyph, label, null, false, () =>
                {
                    Input.Text = prompt;
                    Input.CaretIndex = Input.Text.Length;
                    Input.Focus();
                }));
            Starter("", "Brainstorm or outline an idea", "Help me brainstorm and structure ");
            Starter("", "Explain a concept clearly", "Explain how this works step by step: ");
            Starter("", "Write, rewrite, or summarize", "Help me draft and polish: ");
            Starter("", "Debug or review a snippet", "Review this snippet and point out any bugs or improvements:\n\n");
            chatCol.Children.Add(starters);

            var chatBrand = new TextBlock { Text = "Cinder Chat", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            chatCol.Children.Add(chatBrand);
            if (animate)
            {
                Anim.In(greet, 10, 260, 20);
                Anim.In(starters, 12, 280, 70);
                Anim.In(chatBrand, 6, 360, 140);
            }
            EmptyHost.Children.Add(chatCol);
            return;
        }

        var col = new StackPanel { Width = 330 };

        string[] art =
        {
            "..#.........#..",
            "..###########..",
            ".#############.",
            "###ee#####ee###",
            ".#############.",
            "..###########..",
            "..#.#.....#.#..",
            "..#.#.....#.#.."
        };
        var cv = new Canvas { Width = art[0].Length * 4.5, Height = art.Length * 4.5, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 4) };
        for (int y = 0; y < art.Length; y++)
            for (int x = 0; x < art[y].Length; x++)
            {
                if (art[y][x] == '.') continue;
                var r = new Rectangle { Width = 4.6, Height = 4.6, Fill = art[y][x] == 'e' ? Theme.Bg : Theme.Accent };
                Canvas.SetLeft(r, x * 4.5); Canvas.SetTop(r, y * 4.5);
                cv.Children.Add(r);
            }
        col.Children.Add(cv);
        if (animate) Anim.Bob(cv);

        var card1 = Card();
        var recents = RecentFolders();
        if (!string.IsNullOrEmpty(_cur.Folder) && !recents.Contains(_cur.Folder, StringComparer.OrdinalIgnoreCase)) recents.Insert(0, _cur.Folder);
        if (recents.Count == 0)
            card1.Children.Add(CardRow("", "Start from scratch", null, string.IsNullOrEmpty(_cur.Folder), null));
        else
        {
            card1.Children.Add(CardRow("", "Start from scratch", null, string.IsNullOrEmpty(_cur.Folder), () => { _cur.Folder = ""; _cur.FolderAutoCreated = false; RefreshAll(); }));
            foreach (var f in recents.Take(3))
            {
                var path = f;
                card1.Children.Add(CardRow("", FolderLabel(f), null, string.Equals(_cur.Folder, f, StringComparison.OrdinalIgnoreCase), () => { _cur.Folder = path; _cur.FolderAutoCreated = false; RefreshAll(); }));
            }
        }
        card1.Children.Add(new Border { Height = 1, Background = Theme.Border, Margin = new Thickness(6, 3, 6, 3) });
        var envText = new StackPanel { Orientation = Orientation.Horizontal };
        envText.Children.Add(new TextBlock { Text = "Choose environment", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        envText.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily(IconFont), FontSize = 9, Margin = new Thickness(8, 2, 0, 0), Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
        var env = new Border { Child = envText, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        Anim.Hover(env, Theme.HoverColor(), Colors.Transparent);
        env.MouseLeftButtonUp += (_, _) => ComputerChip_Click(env, null);
        card1.Children.Add(env);
        col.Children.Add(card1);

        var card2 = Card();
        card2.Margin = new Thickness(0, 10, 0, 0);
        var ap = _settings.Active();
        if (NeedsSetup())
            card2.Children.Add(CardRow("", "Connect a provider", "Add an API key or Google account", false, () => OpenSettings(null, "providers")));
        else
            card2.Children.Add(CardRow("", "Using " + ap.Name, ap.Model, false, () => OpenSettings(null, "providers")));
        card2.Children.Add(CardRow("", "Choose a folder to work in", null, false, ChooseFolder));
        col.Children.Add(card2);

        var brand = new TextBlock { Text = "Cinder Code", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 0) };
        col.Children.Add(brand);
        if (animate)
        {
            Anim.In(brand, 6, 350, 180);
            Anim.In(card1, 12, 260, 30);
            Anim.In(card2, 12, 260, 90);
        }
        EmptyHost.Children.Add(col);
    }

    sealed class CardBox : Border
    {
        readonly StackPanel _sp = new();
        public CardBox()
        {
            SetResourceReference(BackgroundProperty, "SideBg");
            SetResourceReference(BorderBrushProperty, "Border");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(12);
            Padding = new Thickness(4);
            Child = _sp;
        }
        public UIElementCollection Children => _sp.Children;
    }

    CardBox Card() => new();

    UIElement CardRow(string glyph, string text, string sub, bool selected, Action click)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 14, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        var t = new StackPanel { Orientation = Orientation.Horizontal };
        t.Children.Add(new TextBlock { Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        if (sub != null) t.Children.Add(new TextBlock { Text = sub, Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(t, 1); g.Children.Add(t);
        if (selected)
        {
            var ck = new TextBlock { Text = "", FontFamily = new FontFamily(IconFont), FontSize = 12, Foreground = Theme.Accent, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(ck, 2); g.Children.Add(ck);
        }
        var b = new Border { Child = g, Padding = new Thickness(12, 9, 12, 9), Cursor = click == null ? Cursors.Arrow : Cursors.Hand, CornerRadius = new CornerRadius(8) };
        Anim.Hover(b, Theme.HoverColor(), Colors.Transparent);
        if (click != null) b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    // ======================= menus / chips =======================
    void ShowMenu(FrameworkElement anchor, IEnumerable<object> items, PlacementMode placement = PlacementMode.Top)
    {
        var m = new ContextMenu { PlacementTarget = anchor, Placement = placement };
        foreach (var i in items) m.Items.Add(i);
        m.IsOpen = true;
    }

    static MenuItem Item(string text, bool check, Action act)
    {
        var mi = new MenuItem { Header = text, IsCheckable = false, IsChecked = check };
        mi.Click += (_, _) => act();
        return mi;
    }

    void ChooseFolder()
    {
        if (_busy) return;
        var dlg = new OpenFolderDialog { Title = "Choose project folder" };
        var init = Directory.Exists(_cur.Folder) ? _cur.Folder : _settings.DefaultProjectDir;
        if (Directory.Exists(init)) dlg.InitialDirectory = init;
        if (dlg.ShowDialog(this) == true)
        {
            _cur.Folder = dlg.FolderName;
            _cur.FolderAutoCreated = false;
            _settings.LastFolder = dlg.FolderName;
            Storage.SaveSettings(_settings);
            if (_sessions.Contains(_cur)) Storage.SaveSession(_cur);
            RefreshAll();
        }
    }

    void FolderChip_Click(object s, RoutedEventArgs e)
    {
        if (_busy) return;
        var items = new List<object>();
        if (IsEmpty) items.Add(Item("Start from scratch", string.IsNullOrEmpty(_cur.Folder), () => { _cur.Folder = ""; _cur.FolderAutoCreated = false; RefreshAll(); }));
        foreach (var f in RecentFolders())
        {
            var path = f;
            if (IsEmpty) items.Add(Item(FolderLabel(f), string.Equals(f, _cur.Folder, StringComparison.OrdinalIgnoreCase), () => { _cur.Folder = path; _cur.FolderAutoCreated = false; RefreshAll(); }));
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(Item("Choose a folder…", false, ChooseFolder));
        ShowMenu(FolderChip, items);
    }

    void ModelChip_Click(object s, RoutedEventArgs e)
    {
        _ = new ModelPicker(ModelChip, _settings,
            () => { Storage.SaveSettings(_settings); RefreshAll(); },
            name => OpenSettings(name, "providers"),
            prov => OpenAddModels(prov));
    }

    void OpenAddModels(string initialProvider = null)
    {
        var dlg = new AddModelWindow(_settings, initialProvider) { Owner = this };
        dlg.ShowDialog();
        if (dlg.Changed)
        {
            Storage.SaveSettings(_settings);
            RefreshAll();
        }
    }

    void UsageChip_Click(object s, RoutedEventArgs e)
    {
        _openUsagePopup = new UsagePopup(UsageChip, _settings.Active(), _cur, _settings, async () =>
        {
            try
            {
                var (didCompact, msg) = await _agent.CompactNowAsync(_settings, _settings.Active(), _cur, CancellationToken.None);
                if (didCompact)
                {
                    Storage.SaveSession(_cur);
                    AddInfoCard("Context Compacted", msg);
                    UpdateRing();
                }
            }
            catch (Exception ex) { ShowError("Compact failed: " + ex.Message); }
        });
    }

    void PermChip_Click(object s, RoutedEventArgs e)
    {
        void Set(bool auto)
        {
            _settings.AutoAcceptEdits = auto;
            _settings.Permissions.FileModify = auto ? PermissionAction.Allow : PermissionAction.Ask;
            _agent.AutoAcceptEdits = auto;
            Storage.SaveSettings(_settings);
            RefreshAll();
        }
        ShowMenu(PermChip, new object[]
        {
            Item("Ask before edits", !_settings.AutoAcceptEdits && !_settings.Permissions.ReadOnlyMode, () => { _settings.Permissions.ReadOnlyMode = false; Set(false); }),
            Item("Auto-accept edits", _settings.AutoAcceptEdits && !_settings.Permissions.ReadOnlyMode, () => { _settings.Permissions.ReadOnlyMode = false; Set(true); }),
            Item("Read-only mode", _settings.Permissions.ReadOnlyMode, () => { _settings.Permissions.ReadOnlyMode = !_settings.Permissions.ReadOnlyMode; Storage.SaveSettings(_settings); RefreshAll(); }),
            Item("Allow access outside workspace", !_settings.Permissions.RestrictToWorkspace, () =>
            {
                _settings.Permissions.RestrictToWorkspace = !_settings.Permissions.RestrictToWorkspace;
                if (!_settings.Permissions.RestrictToWorkspace) _settings.Permissions.AskOutsideWorkspace = false;
                Storage.SaveSettings(_settings);
                RefreshAll();
            }),
            new Separator(),
            Item("All permissions…", false, () => OpenSettings(null, "permissions"))
        });
    }

    void Menu_Click(object s, RoutedEventArgs e) => ShowMenu(MenuBtn, new object[]
    {
        Item("New session", false, () => NewSession_Click(null, null)),
        Item("Open a folder…", false, ChooseFolder),
        new Separator(),
        Item("Command Palette…", false, () => CommandPalette_Click(null, null)),
        Item("Addons & Skills…", false, () => OpenSettings(null, "addons")),
        Item("Settings…", false, () => OpenSettings(null, "general")),
        Item("Providers & models…", false, () => OpenSettings(null, "providers")),
        Item("Open sessions folder", false, OpenSessionsFolder),
        new Separator(),
        Item("Quit Cinder Code", false, Close),
    }, PlacementMode.Bottom);

    void Create_Click(object s, RoutedEventArgs e) => ShowMenu(CreateBtn, new object[]
    {
        Item("New session", false, () => NewSession_Click(null, null)),
        Item("New session in a folder…", false, () => { NewSession_Click(null, null); ChooseFolder(); }),
        Item("Add a provider…", false, () => OpenSettings(null, "providers")),
    }, PlacementMode.Right);

    void SearchToggle_Click(object s, RoutedEventArgs e)
    {
        bool show = SearchRow.Visibility != Visibility.Visible;
        SearchRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) { Anim.In(SearchRow, 6, 180); SearchBox.Focus(); }
        else { SearchBox.Clear(); }
    }

    void Projects_Click(object s, RoutedEventArgs e) => ChooseFolder();
    void Explore_Click(object s, RoutedEventArgs e) => ModelChip_Click(null, null);
    void Library_Click(object s, RoutedEventArgs e) => OpenSessionsFolder();

    static void OpenSessionsFolder()
    {
        try { System.Diagnostics.Process.Start("explorer.exe", Storage.SessionsPath); } catch { }
    }

    void Panel_Click(object s, RoutedEventArgs e) => ShowMenu(PanelBtn, new object[]
    {
        Item("Copy conversation", false, () =>
        {
            var sb = new StringBuilder();
            foreach (var m in _cur.Messages)
            {
                if (m.Role == "user") sb.AppendLine("You: " + m.Text).AppendLine();
                else if (m.Role == "assistant" && m.Text.Length > 0) sb.AppendLine("Agent: " + m.Text).AppendLine();
            }
            if (sb.Length > 0) Clipboard.SetText(sb.ToString());
        }),
        Item("Open project folder", false, () =>
        {
            if (Directory.Exists(_cur.Folder)) System.Diagnostics.Process.Start("explorer.exe", _cur.Folder);
        }),
        Item("Usage & Statistics…", false, () => OpenSettings(null, "usage")),
        Item("Request Inspector…", false, () => OpenSettings(null, "inspector")),
        new Separator(),
        Item("Delete session", false, () => { if (_sessions.Contains(_cur)) DeleteSession(_cur); }),
    }, PlacementMode.Bottom);

    void ComputerChip_Click(object s, RoutedEventArgs e) => ShowMenu((FrameworkElement)s, new object[]
    {
        Item("This computer", true, () => { }),
        new MenuItem { Header = "Remote machine (not available)", IsEnabled = false },
    }, s == ComputerChip ? PlacementMode.Top : PlacementMode.Bottom);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    void Mic_Click(object s, RoutedEventArgs e)
    {
        Input.Focus();
        keybd_event(0x5B, 0, 0, UIntPtr.Zero);
        keybd_event(0x48, 0, 0, UIntPtr.Zero);
        keybd_event(0x48, 0, 2, UIntPtr.Zero);
        keybd_event(0x5B, 0, 2, UIntPtr.Zero);
    }

    // ---------- context ring / send-mic ----------
    void UpdateSendMic()
    {
        bool hasInput = Input.Text.Length > 0 || _pendingAttachments.Count > 0;
        bool showSend = hasInput || _busy;
        SendBtn.Visibility = showSend ? Visibility.Visible : Visibility.Collapsed;
        MicBtn.Visibility = showSend ? Visibility.Collapsed : Visibility.Visible;
    }

    void UpdateRing()
    {
        const double unit = 21.99;
        long used = UsagePopup.EstimateContextTokens(_cur);
        var ap = _settings.Active();
        var model = ap.Model;
        int limit = _settings.GetModelTuning(model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(ap, model);
        double frac = Math.Clamp((double)used / limit, 0, 1);

        if (_busy)
        {
            RingArc.Stroke = Theme.Accent;
            RingArc.StrokeDashArray = new DoubleCollection { 5.5, unit - 5.5 + 0.1 };
            UsageChipText.Text = used > 0 ? (frac >= 0.01 ? $"{frac * 100:0}%" : "<1%") : "…";
            UsageChip.ToolTip = "Working…";
            return;
        }

        RingArc.Stroke = frac >= 0.90 ? Theme.Red : frac >= 0.75 ? Theme.B("#E5A93B") : Theme.Accent;
        if (used == 0)
        {
            RingArc.StrokeDashArray = new DoubleCollection { 0, unit * 2 };
            UsageChipText.Text = "0%";
            UsageChip.ToolTip = $"Context: 0 / {ModelLimits.FormatTokens(limit)} tokens\nClick for model usage";
        }
        else
        {
            double dash = Math.Max(frac, 0.05) * unit;
            RingArc.StrokeDashArray = new DoubleCollection { dash, unit * 2 };
            UsageChipText.Text = frac >= 0.01 ? $"{frac * 100:0}%" : "<1%";
            UsageChip.ToolTip = $"Context: {ModelLimits.FormatTokens(used)} / {ModelLimits.FormatTokens(limit)} ({frac * 100:0.#}%)\nClick for model usage";
        }
    }

    void Plus_Click(object s, RoutedEventArgs e)
    {
        var items = new List<object>
        {
            Item("Upload files or images…", false, () =>
            {
                var d = new OpenFileDialog
                {
                    Multiselect = true,
                    Title = "Upload files or images",
                    Filter = "All files (*.*)|*.*|Images (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif|Code & Text (*.cs;*.py;*.js;*.ts;*.json;*.md;*.txt)|*.cs;*.py;*.js;*.ts;*.json;*.md;*.txt"
                };
                if (!IsChatMode && Directory.Exists(_cur.Folder)) d.InitialDirectory = _cur.Folder;
                if (d.ShowDialog(this) == true) AttachFiles(d.FileNames);
            }),
            Item("Insert file path…", false, () =>
            {
                var d = new OpenFileDialog { Multiselect = true };
                if (Directory.Exists(_cur.Folder)) d.InitialDirectory = _cur.Folder;
                if (d.ShowDialog(this) == true)
                {
                    Input.Text += (Input.Text.Length > 0 && !Input.Text.EndsWith(' ') ? " " : "") + string.Join(" ", d.FileNames.Select(f => "\"" + f + "\""));
                    Input.CaretIndex = Input.Text.Length; Input.Focus();
                }
            }),
        };
        if (!IsChatMode) items.Add(Item("Choose a folder…", false, ChooseFolder));
        ShowMenu(PlusBtn, items);
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            AttachFiles(files.Where(File.Exists));
            e.Handled = true;
        }
    }

    void AttachFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                var item = AttachmentHelper.LoadFromFile(path);
                if (item != null && !_pendingAttachments.Any(a => string.Equals(a.Path, item.Path, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(a.Path)))
                    _pendingAttachments.Add(item);
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }
        RebuildAttachmentStrip();
        UpdateSendMic();
        Input.Focus();
    }

    void RebuildAttachmentStrip()
    {
        AttachmentStrip.Children.Clear();
        if (_pendingAttachments.Count == 0)
        {
            AttachmentStrip.Visibility = Visibility.Collapsed;
            return;
        }
        AttachmentStrip.Visibility = Visibility.Visible;
        foreach (var att in _pendingAttachments.ToList())
        {
            var item = att;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (item.IsImage)
            {
                try
                {
                    var bytes = Convert.FromBase64String(item.Base64Data);
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.StreamSource = new MemoryStream(bytes);
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 40;
                    bmp.EndInit();
                    bmp.Freeze();
                    sp.Children.Add(new System.Windows.Controls.Image
                    {
                        Source = bmp, Width = 18, Height = 18, Stretch = Stretch.UniformToFill,
                        Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
                    });
                }
                catch { }
            }
            else
            {
                sp.Children.Add(new TextBlock { Text = "\uE8A5", FontFamily = new FontFamily(IconFont), FontSize = 11.5, Foreground = Theme.Accent, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            }
            sp.Children.Add(new TextBlock { Text = item.Name, FontSize = 12, Foreground = Theme.Text, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = " · " + AttachmentHelper.FormatSize(item.SizeBytes), FontSize = 11, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
            var rm = new TextBlock { Text = "\uE711", FontFamily = new FontFamily(IconFont), FontSize = 9.5, Foreground = Theme.Muted, Margin = new Thickness(7, 1, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove attachment" };
            rm.MouseEnter += (_, _) => rm.Foreground = Theme.Red;
            rm.MouseLeave += (_, _) => rm.Foreground = Theme.Muted;
            rm.MouseLeftButtonUp += (_, e) => { e.Handled = true; _pendingAttachments.Remove(item); RebuildAttachmentStrip(); UpdateSendMic(); };
            sp.Children.Add(rm);

            var pill = new Border
            {
                Child = sp, Background = Theme.Bg, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 4)
            };
            AttachmentStrip.Children.Add(pill);
        }
    }

    void RebuildChangesBar()
    {
        ChangesBarHost.Children.Clear();
        var files = _cur?.ChangedFiles;
        if (IsChatMode || files == null || files.Count == 0)
        {
            ChangesBarHost.Visibility = Visibility.Collapsed;
            return;
        }
        ChangesBarHost.Visibility = Visibility.Visible;

        int totalAdd = files.Sum(f => f.Added);
        int totalRem = files.Sum(f => f.Removed);

        if (_changesExpanded)
        {
            var listStack = new StackPanel();
            foreach (var rec in files)
            {
                var r = rec;
                var dp = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var diffStats = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (r.Added > 0) diffStats.Children.Add(new TextBlock { Text = $"+{r.Added}", FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Green, Margin = new Thickness(6, 0, 4, 0) });
                if (r.Removed > 0) diffStats.Children.Add(new TextBlock { Text = $"-{r.Removed}", FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Red });
                DockPanel.SetDock(diffStats, Dock.Right);
                dp.Children.Add(diffStats);

                string badge = r.Kind == "created" ? "A" : r.Kind == "deleted" ? "D" : "M";
                Brush badgeColor = r.Kind == "created" ? Theme.Green : r.Kind == "deleted" ? Theme.Red : Theme.Accent;
                dp.Children.Add(new TextBlock { Text = badge, FontFamily = Theme.Mono, FontSize = 11.5, FontWeight = FontWeights.Bold, Foreground = badgeColor, Width = 18, VerticalAlignment = VerticalAlignment.Center });
                string rel = !string.IsNullOrEmpty(_cur.Folder) && r.FilePath.StartsWith(_cur.Folder, StringComparison.OrdinalIgnoreCase)
                    ? Path.GetRelativePath(_cur.Folder, r.FilePath).Replace('\\', '/')
                    : r.FilePath;
                dp.Children.Add(new TextBlock { Text = rel, FontFamily = Theme.Mono, FontSize = 12, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

                var row = new Border { Child = dp, Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, ToolTip = "Open diff in Editor" };
                Anim.Hover(row, Theme.HoverColor(), Colors.Transparent);
                row.MouseLeftButtonUp += (_, _) => OpenChangeInEditor(r);
                listStack.Children.Add(row);
            }
            var clearRow = new TextBlock { Text = "Dismiss", FontSize = 11, Foreground = Theme.Muted, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 6, 0), Cursor = Cursors.Hand };
            clearRow.MouseEnter += (_, _) => clearRow.Foreground = Theme.Text;
            clearRow.MouseLeave += (_, _) => clearRow.Foreground = Theme.Muted;
            clearRow.MouseLeftButtonUp += (_, _) => { _cur.ChangedFiles.Clear(); _changesExpanded = false; Storage.SaveSession(_cur); RebuildChangesBar(); };
            listStack.Children.Add(clearRow);

            var drawer = new Border
            {
                Child = listStack, Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 5), MaxHeight = 180
            };
            ChangesBarHost.Children.Add(new ScrollViewer { Content = drawer, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 186 });
        }

        // Main AG-style summary bar: "3 files changed  +37 -19  >          [ Review ]"
        var barDock = new DockPanel();
        var reviewContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        reviewContent.Children.Add(new TextBlock { Text = "\uE8A5", FontFamily = new FontFamily(IconFont), FontSize = 12.5, Foreground = Theme.Text, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        reviewContent.Children.Add(new TextBlock { Text = "Review", FontSize = 12.5, FontWeight = FontWeights.Medium, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
        var reviewBtn = new Border
        {
            Child = reviewContent, Background = Theme.Bg, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 4, 10, 4), Cursor = Cursors.Hand, ToolTip = "Review changed files in Editor diff view"
        };
        Anim.Hover(reviewBtn, Theme.HoverColor(), ((SolidColorBrush)Theme.Bg).Color);
        reviewBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_activeRightMode != "editor") OpenRightPanel("editor");
            var ep = EnsureEditorPanel();
            foreach (var rec in files) ep.OpenReviewDiff(rec.FilePath, rec.BeforeText, rec.AfterText);
        };
        DockPanel.SetDock(reviewBtn, Dock.Right);
        barDock.Children.Add(reviewBtn);

        var leftSummary = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        leftSummary.Children.Add(new TextBlock { Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")} changed", FontSize = 12.5, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
        if (totalAdd > 0) leftSummary.Children.Add(new TextBlock { Text = $"+{totalAdd}", FontSize = 12.5, Foreground = Theme.Green, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (totalRem > 0) leftSummary.Children.Add(new TextBlock { Text = $"-{totalRem}", FontSize = 12.5, Foreground = Theme.Red, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        leftSummary.Children.Add(new TextBlock { Text = _changesExpanded ? "\uE70E" : "\uE76C", FontFamily = new FontFamily(IconFont), FontSize = 9.5, Foreground = Theme.Muted, Margin = new Thickness(9, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        leftSummary.MouseLeftButtonUp += (_, _) => { _changesExpanded = !_changesExpanded; RebuildChangesBar(); };
        barDock.Children.Add(leftSummary);

        var barCard = new Border
        {
            Child = barDock, Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11), Padding = new Thickness(12, 6, 8, 6)
        };
        ChangesBarHost.Children.Add(barCard);
    }

    void OpenChangeInEditor(FileChangeRecord rec)
    {
        if (rec == null) return;
        if (_activeRightMode != "editor") OpenRightPanel("editor");
        EnsureEditorPanel().OpenReviewDiff(rec.FilePath, rec.BeforeText, rec.AfterText);
    }

    void Settings_Click(object s, RoutedEventArgs e) => OpenSettings(null, "general");

    void UserBtn_Click(object s, RoutedEventArgs e)
    {
        _ = new UserMenuPopup(
            UserBtn,
            _settings,
            _cur,
            openSettings: () => OpenSettings(null, "general"),
            openUsage: () => UsageChip_Click(null, null),
            toggleAutoAccept: () =>
            {
                _settings.AutoAcceptEdits = !_settings.AutoAcceptEdits;
                _settings.Permissions.FileModify = _settings.AutoAcceptEdits ? PermissionAction.Allow : PermissionAction.Ask;
                _agent.AutoAcceptEdits = _settings.AutoAcceptEdits;
                Storage.SaveSettings(_settings);
                RefreshAll();
            },
            setEffort: eff =>
            {
                _settings.Effort = eff;
                Storage.SaveSettings(_settings);
                RefreshAll();
            },
            openSessionsFolder: OpenSessionsFolder,
            newSession: () => NewSession_Click(null, null),
            quit: Close);
    }

    // ======================= Command Palette & Shortcuts =======================
    void CommandPalette_Click(object s, RoutedEventArgs e)
    {
        string KeyFor(string id) => _settings.Shortcuts.FirstOrDefault(x => x.ActionId == id)?.Gesture ?? "";
        var cmds = new List<PaletteCommand>
        {
            new("Open Settings", "General", KeyFor("open_settings"), () => OpenSettings(null, "general")),
            new("Providers & API Keys", "Settings", "", () => OpenSettings(null, "providers")),
            new("Addons, Packages & Skills", "Extensions", "", () => OpenSettings(null, "addons")),
            new("Reload Addons & Skills", "Extensions", "", () => { Addons.AddonManager.Invalidate(); _ = McpManager.SyncServersAsync(_settings); }),
            new("Appearance & Themes", "Settings", "", () => OpenSettings(null, "appearance")),
            new("Usage & Cost Dashboard", "Analytics", "", () => OpenSettings(null, "usage")),
            new("Request Inspector & Context Debugger", "Debug", "", () => OpenSettings(null, "inspector")),
            new("New Conversation", "Session", KeyFor("new_conversation"), () => NewSession_Click(null, null)),
            new("Toggle Sidebar", "View", KeyFor("toggle_sidebar"), () => SidebarToggle_Click(null, null)),
            new("Toggle Terminal", "Development", KeyFor("toggle_terminal"), () => SetTerminalOpen(!_terminalOpen)),
            new("New Terminal Tab", "Development", KeyFor("new_terminal"), () => { SetTerminalOpen(true); EnsureTerminalPanel().CreateTab(null, null); }),
            new("Toggle Built-in Browser", "Development", KeyFor("toggle_browser"), () => OpenRightPanel("browser")),
            new("New Browser Tab", "Development", KeyFor("new_browser_tab"), () => { if (_activeRightMode != "browser") OpenRightPanel("browser"); EnsureBrowserPanel().CreateTab(_settings.Browser.Homepage); }),
            new("Toggle Code Editor", "Development", KeyFor("toggle_editor"), () => OpenRightPanel("editor")),
            new("Search Workspace Files", "Editor", KeyFor("search_files"), () => { if (_activeRightMode != "editor") OpenRightPanel("editor"); EnsureEditorPanel().FocusSearch(); }),
            new("Save Active File", "Editor", KeyFor("save_file"), () => _editorPanel?.SaveActive()),
            new("Toggle Git Panel", "Development", KeyFor("toggle_git"), () => OpenRightPanel("git")),
            new("Switch Model", "AI", KeyFor("switch_model"), () => ModelChip_Click(null, null)),
            new("Switch Provider", "AI", KeyFor("switch_provider"), () => OpenSettings(null, "providers")),
        };
        new CommandPalette(this, cmds).ShowDialog();
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;

        var mods = new List<string>();
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods.Add("Ctrl");
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods.Add("Shift");
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods.Add("Alt");
        if (mods.Count == 0) return;
        if (mods.Count == 1 && mods[0] == "Ctrl" && (k == Key.D1 || k == Key.NumPad1))
        {
            e.Handled = true; SwitchMode("chat"); return;
        }
        if (mods.Count == 1 && mods[0] == "Ctrl" && (k == Key.D2 || k == Key.NumPad2))
        {
            e.Handled = true; SwitchMode("code"); return;
        }
        mods.Add(k.ToString());
        var gesture = string.Join("+", mods);

        var hit = _settings.Shortcuts.FirstOrDefault(s => string.Equals(s.Gesture, gesture, StringComparison.OrdinalIgnoreCase));
        if (hit == null) return;

        e.Handled = true;
        switch (hit.ActionId)
        {
            case "open_settings": OpenSettings(null, "general"); break;
            case "command_palette": CommandPalette_Click(null, null); break;
            case "new_conversation": if (!_busy) NewSession_Click(null, null); break;
            case "toggle_sidebar": SidebarToggle_Click(null, null); break;
            case "toggle_terminal": SetTerminalOpen(!_terminalOpen); break;
            case "new_terminal": SetTerminalOpen(true); EnsureTerminalPanel().CreateTab(null, null); break;
            case "toggle_browser": OpenRightPanel("browser"); break;
            case "new_browser_tab": if (_activeRightMode != "browser") OpenRightPanel("browser"); EnsureBrowserPanel().CreateTab(_settings.Browser.Homepage); break;
            case "toggle_editor": OpenRightPanel("editor"); break;
            case "save_file": _editorPanel?.SaveActive(); break;
            case "search_files": if (_activeRightMode != "editor") OpenRightPanel("editor"); EnsureEditorPanel().FocusSearch(); break;
            case "switch_model": ModelChip_Click(null, null); break;
            case "switch_provider": OpenSettings(null, "providers"); break;
            case "toggle_git": OpenRightPanel("git"); break;
            case "next_panel":
                if (_terminalOpen && _terminalPanel != null) _terminalPanel.FocusInput();
                else Input.Focus();
                break;
        }
    }

    bool _isClosed;
    bool _settingsOpen;
    void OpenSettings(string preselect, string tab = null)
    {
        if (_settingsOpen) return;
        _settingsOpen = true;
        try
        {
            var w = new SettingsWindow(_settings, preselect, tab, ApplySettingsLive, () => _cur) { Owner = this };
            if (w.ShowDialog() == true)
            {
                ApplySettingsLive(w.Result);
                if (!IsEmpty) RebuildTranscript();
                else if (string.IsNullOrEmpty(_cur.Folder) && Directory.Exists(_settings.DefaultFolder))
                    _cur.Folder = _settings.DefaultFolder;
                RefreshAll();
                _ = SyncMissingModelsAsync();
            }
        }
        finally { _settingsOpen = false; }
    }

    // ======================= streaming & transcript =======================
    void StartStreamBubble(string model)
    {
        RemoveStreamBubble();
        _streamSb.Clear();
        _streamShownLen = 0;
        _lastStreamScrollHeight = Scroll.ScrollableHeight;
        _streamHost = new MdStreamHost(_settings.ChatFontSize, _settings.ExpandThinking);
        _streamHost.Root.Margin = new Thickness(28, 0, 0, 0);

        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        hdr.Children.Add(new TextBlock { Text = "✻  Cinder", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Accent });
        hdr.Children.Add(new TextBlock { Text = "  " + model + " · streaming…", FontSize = 11.5, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });

        var stack = new StackPanel();
        stack.Children.Add(hdr);
        stack.Children.Add(_streamHost.Root);
        _streamCard = new Border { Margin = new Thickness(2, 6, 2, 12), Child = stack };
        Transcript.Children.Add(_streamCard);
        _streamRenderTimer.Start();
        ScrollDown();
    }

    void AdvanceSmoothStream()
    {
        if (_streamHost == null) return;
        int total = _streamSb.Length;
        if (_streamShownLen >= total) return;

        int backlog = total - _streamShownLen;
        int step = backlog <= 3 ? backlog : Math.Clamp((int)Math.Ceiling(backlog * 0.22), 2, 48);
        int nextLen = Math.Min(total, _streamShownLen + step);

        // Avoid splitting mid-surrogate or inside an incomplete <think...>/<thought...>/<reasoning...> tag boundary
        if (nextLen < total && char.IsHighSurrogate(_streamSb[nextLen - 1])) nextLen++;
        int scanStart = Math.Max(0, nextLen - 16);
        int lastLt = -1;
        for (int i = nextLen - 1; i >= scanStart; i--)
        {
            if (_streamSb[i] == '>') break;
            if (_streamSb[i] == '<') { lastLt = i; break; }
        }
        if (lastLt >= 0)
        {
            int gt = -1;
            int lim = Math.Min(total, lastLt + 18);
            for (int i = lastLt + 1; i < lim; i++)
                if (_streamSb[i] == '>') { gt = i; break; }
            if (gt >= 0) nextLen = gt + 1; // reveal full tag cleanly in one step
            else nextLen = lastLt;         // wait until closing '>' arrives
        }
        if (nextLen <= _streamShownLen && backlog <= 18) return;

        _streamShownLen = Math.Max(_streamShownLen, nextLen);
        _streamHost.Update(_streamSb.ToString(0, _streamShownLen));
        bool atBottom = Scroll.VerticalOffset >= Scroll.ScrollableHeight - 75;
        if (atBottom && Scroll.ScrollableHeight != _lastStreamScrollHeight)
        {
            _lastStreamScrollHeight = Scroll.ScrollableHeight;
            ScrollDown();
        }
    }

    void AppendStreamDelta(string delta)
    {
        if (_streamHost == null) return;
        _streamSb.Append(delta);
    }

    void RemoveStreamBubble()
    {
        _streamRenderTimer.Stop();
        _streamShownLen = 0;
        _streamHost?.Clear();
        if (_streamCard != null)
        {
            Transcript.Children.Remove(_streamCard);
            _streamCard = null;
            _streamHost = null;
            _streamSb.Clear();
        }
    }

    void RebuildTranscript()
    {
        Transcript.Children.Clear();
        _cards.Clear();
        _restoring = true;
        foreach (var m in _cur.Messages)
        {
            if (m.Role == "user") AddUser(m);
            else if (m.Role == "assistant") RenderAssistant(m);
            else if (_cards.TryGetValue(m.ToolCallId, out var c))
                c.SetDone(m.Text, m.IsError, m.Text.StartsWith("The user denied"));
        }
        _restoring = false;
        Anim.In(Transcript, 6, 220);
        ScrollDown();
    }

    void AddUser(ChatMsg msg)
    {
        var contentHost = new StackPanel();
        if (msg.Attachments is { Count: > 0 })
        {
            var attWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, string.IsNullOrEmpty(msg.Text) ? 0 : 6) };
            foreach (var a in msg.Attachments)
            {
                var chipSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (a.IsImage && !string.IsNullOrEmpty(a.Base64Data))
                {
                    try
                    {
                        var bytes = Convert.FromBase64String(a.Base64Data);
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.StreamSource = new MemoryStream(bytes);
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = 80;
                        bmp.EndInit();
                        bmp.Freeze();
                        chipSp.Children.Add(new System.Windows.Controls.Image { Source = bmp, Width = 28, Height = 28, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 6, 0) });
                    }
                    catch { }
                }
                else
                {
                    chipSp.Children.Add(new TextBlock { Text = "\uE8A5", FontFamily = new FontFamily(IconFont), FontSize = 11.5, Foreground = Theme.Accent, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
                }
                chipSp.Children.Add(new TextBlock { Text = a.Name, FontSize = 12, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
                attWrap.Children.Add(new Border
                {
                    Child = chipSp, Background = Theme.Bg, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 6, 4)
                });
            }
            contentHost.Children.Add(attWrap);
        }

        var tb = new TextBox
        {
            Text = msg.Text, IsReadOnly = true, IsUndoEnabled = false, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            TextWrapping = TextWrapping.Wrap, FontSize = _settings.ChatFontSize, Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = string.IsNullOrEmpty(msg.Text) ? Visibility.Collapsed : Visibility.Visible
        };
        Md.ForwardMouseWheel(tb);
        var copyMenu = new MenuItem { Header = "Copy prompt" };
        copyMenu.Click += (_, _) => { try { Clipboard.SetText(msg.Text); } catch { } };
        var editMenu = new MenuItem { Header = "Edit & resend" };
        var redoMenu = new MenuItem { Header = "Redo from here" };
        tb.ContextMenu = new ContextMenu { Items = { copyMenu, editMenu, redoMenu } };
        contentHost.Children.Add(tb);

        var card = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 9, 14, 9), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Right, Child = contentHost
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");

        var icons = new FontFamily(IconFont);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 4, 0), Opacity = 0 };
        TextBlock ActionIcon(string glyph, string tip) => new()
        {
            Text = glyph, FontFamily = icons, FontSize = 12, Foreground = Theme.Muted, Cursor = Cursors.Hand,
            Padding = new Thickness(5, 2, 5, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = tip
        };

        var editBtn = ActionIcon("\uE70F", "Edit & resend prompt");
        var redoBtn = ActionIcon("\uE72C", "Redo prompt");
        var copyBtn = ActionIcon("\uE8C8", "Copy prompt");

        void StartInlineEdit()
        {
            if (_busy) return;
            var editBox = new TextBox
            {
                Text = msg.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 300, MaxWidth = 580, MaxHeight = 200,
                FontSize = _settings.ChatFontSize, Background = Theme.Bg, Foreground = Theme.Text, BorderBrush = Theme.Accent, BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(10, 3, 10, 3), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
            var sendEditBtn = new Button { Content = "Save & Resend", Padding = new Thickness(12, 3, 12, 3), FontSize = 12, Style = (Style)Application.Current.FindResource("PrimaryButton") };

            void RestoreView()
            {
                card.Child = contentHost;
                actions.Visibility = Visibility.Visible;
            }
            async void CommitEdit()
            {
                var updated = editBox.Text.Trim();
                if (updated.Length == 0 && (msg.Attachments == null || msg.Attachments.Count == 0)) return;
                msg.Text = updated;
                RestoreView();
                await RewindAndRerunFromUserAsync(msg);
            }

            cancelBtn.Click += (_, _) => RestoreView();
            sendEditBtn.Click += (_, _) => CommitEdit();
            editBox.PreviewKeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Escape) { RestoreView(); ke.Handled = true; }
                else if (ke.Key == Key.Enter && ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || (_settings.SendOnEnter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)))
                {
                    ke.Handled = true;
                    CommitEdit();
                }
            };

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(sendEditBtn);
            var editStack = new StackPanel();
            editStack.Children.Add(editBox);
            editStack.Children.Add(btnRow);
            card.Child = editStack;
            actions.Visibility = Visibility.Collapsed;
            editBox.Focus();
            editBox.CaretIndex = editBox.Text.Length;
        }

        editBtn.MouseEnter += (_, _) => editBtn.Foreground = Theme.Text;
        editBtn.MouseLeave += (_, _) => editBtn.Foreground = Theme.Muted;
        editBtn.MouseLeftButtonUp += (_, e) => { e.Handled = true; StartInlineEdit(); };
        editMenu.Click += (_, _) => StartInlineEdit();

        redoBtn.MouseEnter += (_, _) => redoBtn.Foreground = Theme.Text;
        redoBtn.MouseLeave += (_, _) => redoBtn.Foreground = Theme.Muted;
        redoBtn.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await RewindAndRerunFromUserAsync(msg); };
        redoMenu.Click += async (_, _) => await RewindAndRerunFromUserAsync(msg);

        copyBtn.MouseEnter += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Text; };
        copyBtn.MouseLeave += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Muted; };
        copyBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { Clipboard.SetText(msg.Text); } catch { }
            copyBtn.Text = "\uE73E";
            copyBtn.Foreground = Theme.Green;
            copyBtn.ToolTip = "Copied";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); copyBtn.Text = "\uE8C8"; copyBtn.Foreground = Theme.Muted; copyBtn.ToolTip = "Copy prompt"; };
            t.Start();
        };

        actions.Children.Add(editBtn);
        actions.Children.Add(redoBtn);
        actions.Children.Add(copyBtn);

        var wrapStack = new StackPanel();
        wrapStack.Children.Add(card);
        wrapStack.Children.Add(actions);
        var wrap = new Border { Margin = new Thickness(60, 14, 0, 6), HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Child = wrapStack };
        wrap.MouseEnter += (_, _) => actions.Opacity = 1;
        wrap.MouseLeave += (_, _) => actions.Opacity = 0;

        Transcript.Children.Add(wrap);
        if (!_restoring) Anim.In(wrap);
    }

    void RenderAssistant(ChatMsg m, bool suppressAnim = false)
    {
        if (!string.IsNullOrWhiteSpace(m.Text))
        {
            var badge = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "✻", Foreground = Theme.Accent, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            badge.SetResourceReference(Border.BackgroundProperty, "Card");
            badge.SetResourceReference(Border.BorderBrushProperty, "Border");

            Border host = null;
            var icons = new FontFamily(IconFont);
            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };

            var redoBtn = new TextBlock
            {
                Text = "\uE72C", FontFamily = icons, FontSize = 12, Foreground = Theme.Muted, Cursor = Cursors.Hand,
                Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Redo response"
            };
            redoBtn.MouseEnter += (_, _) => redoBtn.Foreground = Theme.Text;
            redoBtn.MouseLeave += (_, _) => redoBtn.Foreground = Theme.Muted;
            redoBtn.MouseLeftButtonUp += async (_, e) => { e.Handled = true; await RedoFromAssistantAsync(m); };

            var copyBtn = new TextBlock
            {
                Text = "\uE8C8", FontFamily = icons, FontSize = 12, Foreground = Theme.Muted, Cursor = Cursors.Hand,
                Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Copy response"
            };
            copyBtn.MouseEnter += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Text; };
            copyBtn.MouseLeave += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Muted; };
            copyBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                try { Clipboard.SetText(m.Text); } catch { }
                copyBtn.Text = "\uE73E";
                copyBtn.Foreground = Theme.Green;
                copyBtn.ToolTip = "Copied";
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    copyBtn.Text = "\uE8C8";
                    copyBtn.Foreground = Theme.Muted;
                    copyBtn.ToolTip = "Copy response";
                    if (host != null && !host.IsMouseOver) actionRow.Opacity = 0;
                };
                t.Start();
            };

            actionRow.Children.Add(redoBtn);
            actionRow.Children.Add(copyBtn);

            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(badge, Dock.Left);
            DockPanel.SetDock(actionRow, Dock.Right);
            hdr.Children.Add(badge);
            hdr.Children.Add(actionRow);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = "Cinder", FontSize = 13, FontWeight = FontWeights.SemiBold });
            var modelName = !string.IsNullOrEmpty(m.Model) ? m.Model : _settings.Active().Model;
            if (_settings.ShowModelBadge && !string.IsNullOrEmpty(modelName))
                titleStack.Children.Add(new TextBlock { Text = modelName, FontSize = 11.5, Foreground = Theme.Muted, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            hdr.Children.Add(titleStack);

            var body = Md.Render(m.Text, _settings.ChatFontSize, _settings.ExpandThinking);
            if (body is FrameworkElement fe) fe.Margin = new Thickness(28, 0, 0, 0);

            var stack = new StackPanel();
            stack.Children.Add(hdr);
            stack.Children.Add(body);

            host = new Border { Margin = new Thickness(2, 6, 2, 12), Child = stack, Background = Brushes.Transparent };
            host.MouseEnter += (_, _) => actionRow.Opacity = 1;
            host.MouseLeave += (_, _) => { if (copyBtn.Text == "\uE8C8") actionRow.Opacity = 0; };

            var copy = new MenuItem { Header = "Copy message" };
            copy.Click += (_, _) => { try { Clipboard.SetText(m.Text); } catch { } };
            var redo = new MenuItem { Header = "Redo response" };
            redo.Click += async (_, _) => await RedoFromAssistantAsync(m);
            host.ContextMenu = new ContextMenu { Items = { copy, redo } };
            Transcript.Children.Add(host);
            if (!_restoring && !suppressAnim) Anim.In(host, 6, 200);
        }
        foreach (var call in m.Calls)
        {
            var card = new ToolCard(call);
            _cards[call.Id] = card;
            Transcript.Children.Add(card.Root);
            if (!_restoring && !suppressAnim) Anim.In(card.Root, 6, 200);
        }
    }

    void ScrollDown() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Scroll.ScrollToEnd());

    void AddInfoCard(string title, string body, bool ok = true)
    {
        if (IsEmpty)
        {
            Scroll.Visibility = Visibility.Visible;
            EmptyHost.Visibility = Visibility.Collapsed;
        }
        var sp = new StackPanel();
        if (!string.IsNullOrWhiteSpace(title))
            sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = ok ? Theme.Accent : Theme.Red, Margin = new Thickness(0, 0, 0, 4) });
        var tb = new TextBox
        {
            Text = body, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = (Brush)FindResource("Text"), Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Md.ForwardMouseWheel(tb);
        sp.Children.Add(tb);
        var card = new Border
        {
            BorderBrush = ok ? Theme.Border : Theme.Red, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 10), Child = sp
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        Transcript.Children.Add(card);
        Anim.In(card);
        ScrollDown();
    }

    async Task<(bool handled, string rewritten)> TryHandleSlashCommandAsync(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || !input.StartsWith('/')) return (false, input);
        var trimmed = input.Trim();
        var spIdx = trimmed.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        var cmd = (spIdx < 0 ? trimmed[1..] : trimmed[1..spIdx]).Trim();
        var rest = spIdx < 0 ? "" : trimmed[(spIdx + 1)..].Trim();
        var cmdLower = cmd.ToLowerInvariant();

        switch (cmdLower)
        {
            case "help":
                AddInfoCard("Slash Commands",
                    "/compact             Compact & summarize older conversation context now\n" +
                    "/install <source>    Install git repo (owner/repo), npm:pkg, URL, or folder\n" +
                    "/remove <name>       Remove an installed addon\n" +
                    "/reload              Rescan skills, prompts, extensions & MCP servers\n" +
                    "/addons | /skills    List installed packages, skills, prompts & tools\n" +
                    "/skill:<name> [msg]  Load a skill's SKILL.md and run your prompt\n" +
                    "/<prompt> [args]     Expand a prompt template");
                return (true, "");

            case "compact":
                AddInfoCard("Compacting Context…", "Summarizing older messages and trimming tool outputs…");
                var (didCompact, compMsg) = await _agent.CompactNowAsync(_settings, _settings.Active(), _cur, CancellationToken.None);
                if (didCompact) { Storage.SaveSession(_cur); UpdateRing(); }
                AddInfoCard(didCompact ? "Context Compacted" : "Compact Skipped", compMsg, didCompact);
                return (true, "");

            case "addons":
            case "skills":
                var cat = Addons.AddonManager.LoadCatalog(_settings, _cur.Folder, true);
                var sb = new StringBuilder();
                sb.AppendLine($"Packages ({_settings.Addons.Count}): " + (_settings.Addons.Count == 0 ? "none" : string.Join(", ", _settings.Addons.Select(a => $"{a.Name}{(a.Enabled ? "" : " [off]")}"))));
                sb.AppendLine($"Skills ({cat.Skills.Count}): " + (cat.Skills.Count == 0 ? "none" : string.Join(", ", cat.Skills.Select(s => $"/skill:{s.Name}"))));
                sb.AppendLine($"Prompts ({cat.Prompts.Count}): " + (cat.Prompts.Count == 0 ? "none" : string.Join(", ", cat.Prompts.Select(p => $"/{p.Name}"))));
                sb.AppendLine($"Extension Tools ({cat.Tools.Count}): " + (cat.Tools.Count == 0 ? "none" : string.Join(", ", cat.Tools.Select(t => t.Name))));
                sb.AppendLine($"Addon MCP Servers ({cat.McpServers.Count}): " + (cat.McpServers.Count == 0 ? "none" : string.Join(", ", cat.McpServers.Select(m => $"{m.Name} ({m.Status})"))));
                AddInfoCard("Addons & Skills", sb.ToString().TrimEnd());
                return (true, "");

            case "reload":
                Addons.AddonManager.Invalidate();
                await McpManager.SyncServersAsync(_settings);
                var rc = Addons.AddonManager.LoadCatalog(_settings, _cur.Folder, true);
                AddInfoCard("Reloaded Addons", $"Loaded {rc.Skills.Count} skills, {rc.Prompts.Count} prompt templates, {rc.Tools.Count} extension tools, and {rc.McpServers.Count} addon MCP servers.");
                return (true, "");

            case "install":
                if (string.IsNullOrWhiteSpace(rest))
                {
                    OpenSettings(null, "addons");
                    return (true, "");
                }
                AddInfoCard("Installing Addon…", $"Installing `{rest}`…");
                var (ok, msg, _) = await Addons.AddonManager.InstallAsync(_settings, rest);
                AddInfoCard(ok ? "Addon Installed" : "Install Failed", msg, ok);
                return (true, "");

            case "remove":
            case "uninstall":
                var rmTarget = _settings.Addons.FirstOrDefault(a => string.Equals(a.Name, rest, StringComparison.OrdinalIgnoreCase));
                if (rmTarget == null)
                {
                    AddInfoCard("Remove Addon", $"Addon '{rest}' not found.", false);
                    return (true, "");
                }
                Addons.AddonManager.Remove(_settings, rmTarget);
                await McpManager.SyncServersAsync(_settings);
                AddInfoCard("Addon Removed", $"Removed '{rmTarget.Name}'.");
                return (true, "");
        }

        if (cmdLower.StartsWith("skill:", StringComparison.Ordinal))
        {
            var sk = Addons.AddonManager.FindSkill(_settings, _cur.Folder, cmd[6..]);
            if (sk == null)
            {
                AddInfoCard("Skill Not Found", $"No skill matching '{cmd[6..]}'. Type /skills to see loaded skills.", false);
                return (true, "");
            }
            var body = $"[Using skill '{sk.Name}' from {sk.FilePath}]\n\n{sk.RawContent}";
            if (!string.IsNullOrWhiteSpace(rest)) body += $"\n\nTask:\n{rest}";
            return (false, body);
        }

        var pt = Addons.AddonManager.FindPrompt(_settings, _cur.Folder, cmd);
        if (pt != null)
            return (false, Addons.AddonManager.ExpandPrompt(pt, rest));

        return (false, input);
    }

    void ShowError(string msg)
    {
        var tb = new TextBox
        {
            Text = msg, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Theme.Red, Padding = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Md.ForwardMouseWheel(tb);
        var err = new Border
        {
            Background = Theme.DiffDel, BorderBrush = Theme.Red, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 10),
            Child = tb
        };
        Transcript.Children.Add(err);
        Anim.In(err);
        ScrollDown();
    }

    // ======================= status / busy =======================
    void UpdateStatusText()
    {
        if (!_busy) return;
        var secs = (int)(DateTime.Now - _busySince).TotalSeconds;
        StatusText.Text = $"{Spinner[_spin++ % Spinner.Length]} {_statusBase} ({secs}s · esc to stop)";
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        SendBtn.Content = busy ? "" : "";
        SendBtn.ToolTip = busy ? "Stop" : "Send";
        StatusText.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            _busySince = DateTime.Now; _timer.Start();
            UpdateRing();
            RingRot.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(-90, 270, TimeSpan.FromSeconds(1)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        }
        else
        {
            _timer.Stop();
            RingRot.BeginAnimation(RotateTransform.AngleProperty, null);
            RingRot.Angle = -90;
            UpdateRing();
        }
        UpdateSendMic();
    }

    // ======================= sending =======================
    void Input_TextChanged(object s, TextChangedEventArgs e)
    {
        InputHint.Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSendMic();
    }

    void Input_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (TryPasteClipboardAttachment()) { e.Handled = true; return; }
        }
        if (e.Key == Key.Enter)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool send = _settings.SendOnEnter ? !shift : ctrl;
            if (send)
            {
                e.Handled = true;
                if (!_busy) Send_Click(null, null);
            }
        }
        else if (e.Key == Key.Escape && _busy) { _cts?.Cancel(); e.Handled = true; }
    }

    bool TryPasteClipboardAttachment()
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                var list = Clipboard.GetFileDropList().Cast<string>().Where(File.Exists).ToList();
                if (list.Count > 0) { AttachFiles(list); return true; }
            }
            if (Clipboard.ContainsImage())
            {
                var src = Clipboard.GetImage();
                if (src != null)
                {
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    _pendingAttachments.Add(AttachmentHelper.FromImageBytes(ms.ToArray(), $"clipboard-{DateTime.Now:HHmmss}.png"));
                    RebuildAttachmentStrip();
                    UpdateSendMic();
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    async Task RewindAndRerunFromUserAsync(ChatMsg userMsg)
    {
        if (_busy || userMsg == null) return;
        int idx = _cur.Messages.IndexOf(userMsg);
        if (idx < 0) return;
        if (idx + 1 < _cur.Messages.Count)
            _cur.Messages.RemoveRange(idx + 1, _cur.Messages.Count - (idx + 1));
        _cur.Updated = DateTime.Now;
        RebuildTranscript();
        RefreshAll();
        await RunAgentTurnAsync(_cur);
    }

    async Task RedoFromAssistantAsync(ChatMsg asstMsg)
    {
        if (_busy || asstMsg == null) return;
        int idx = _cur.Messages.IndexOf(asstMsg);
        if (idx < 0) return;
        int userIdx = -1;
        for (int i = idx - 1; i >= 0; i--)
        {
            if (_cur.Messages[i].Role == "user") { userIdx = i; break; }
        }
        if (userIdx < 0) return;
        await RewindAndRerunFromUserAsync(_cur.Messages[userIdx]);
    }

    async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { _cts?.Cancel(); return; }
        var text = Input.Text.Trim();
        if (text.Length == 0 && _pendingAttachments.Count == 0) return;

        if (text.Length > 0)
        {
            var (cmdHandled, rewritten) = await TryHandleSlashCommandAsync(text);
            if (cmdHandled) { Input.Clear(); return; }
            text = rewritten;
        }

        var p = _settings.Active();
        if (!p.Configured)
        {
            OpenSettings(p.Name, "providers");
            return;
        }

        if (!IsChatMode)
        {
            if (string.IsNullOrEmpty(_cur.Folder))
            {
                var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                _cur.Folder = Path.Combine(docs, "Cinder Projects", "scratch-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                _cur.FolderAutoCreated = true;
            }
            try { Directory.CreateDirectory(_cur.Folder); } catch { }
            if (!Directory.Exists(_cur.Folder)) { ShowError("The project folder doesn't exist: " + _cur.Folder); return; }
        }

        var attachments = new List<AttachmentItem>(_pendingAttachments);
        _pendingAttachments.Clear();
        RebuildAttachmentStrip();

        if (IsEmpty)
        {
            var titleSrc = text.Length > 0 ? text : string.Join(", ", attachments.Select(a => a.Name));
            _cur.Title = titleSrc.Length > 42 ? titleSrc[..42].TrimEnd() + "…" : titleSrc;
            if (!IsChatMode) _settings.LastFolder = _cur.Folder;
            _sessions.Insert(0, _cur);
            Push(_cur);
            Transcript.Children.Clear();
        }
        var userMsg = new ChatMsg { Role = "user", Text = text, Attachments = attachments };
        _cur.Messages.Add(userMsg);
        _cur.Updated = DateTime.Now;
        AddUser(userMsg);
        Input.Clear();
        RefreshAll();
        ScrollDown();

        if (!IsChatMode && _settings.Git.AutoCheckpoints && GitService.IsRepo(_cur.Folder))
        {
            var st = await GitService.GetStatusAsync(_cur.Folder);
            if (st.Count > 0)
                await GitService.RunGitAsync(_cur.Folder, $"stash push -u -m \"cinder-auto-{DateTime.Now:HHmmss}\"");
        }

        await RunAgentTurnAsync(_cur);
    }

    async Task RunAgentTurnAsync(Session session)
    {
        _agent.AutoAcceptEdits = _settings.AutoAcceptEdits;
        _agent.AutoApproveCommands = _settings.AutoApproveCommands;
        _agent.MaxSteps = _settings.MaxSteps;
        _agent.CustomInstructions = _settings.CustomInstructions ?? "";
        _agent.TerminalPanel = _terminalPanel;
        _agent.BrowserPanel = _browserPanel;

        _cts = new CancellationTokenSource();
        SetBusy(true);
        _statusBase = "Thinking…";
        UpdateStatusText();
        try { await _agent.RunAsync(_settings, session, _cts.Token); }
        catch (OperationCanceledException) { RemoveStreamBubble(); ShowError("Interrupted."); }
        catch (Exception ex) { RemoveStreamBubble(); ShowError(ex.Message); }
        finally
        {
            RemoveStreamBubble();
            SetBusy(false);
            if (_agent.AutoAcceptEdits != _settings.AutoAcceptEdits)
            {
                _settings.AutoAcceptEdits = _agent.AutoAcceptEdits;
                _settings.Permissions.FileModify = _settings.AutoAcceptEdits ? PermissionAction.Allow : PermissionAction.Ask;
            }
            Storage.SaveSettings(_settings);
            session.Updated = DateTime.Now;
            Storage.SaveSession(session);
            if (_activeRightMode == "git" && _gitPanel != null) _ = _gitPanel.RefreshAsync();
            RefreshAll();
            Input.Focus();
        }
    }
}
