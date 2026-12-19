using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentCode.Llm;
using AgentCode.Panels;
using AgentCode.Tools;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AgentCode;

public partial class MainWindow : Window
{
    AppSettings _settings;
    readonly List<Session> _sessions = new();
    readonly List<Session> _navBack = new();
    readonly List<Session> _navFwd = new();
    readonly HashSet<string> _collapsedFolders = new(StringComparer.OrdinalIgnoreCase);
    Session _cur;
    Session _lastChatSession;
    Session _lastCodeSession;
    readonly Agent _agent = new();
    readonly List<AttachmentItem> _pendingAttachments = new();
    readonly Dictionary<string, LinuxToolCard> _toolCards = new();
    LinuxWorkGroup _currentWorkGroup;
    CancellationTokenSource _cts;

    LinuxTerminalPanel _termPanel;
    LinuxEditorPanel _editorPanel;
    LinuxGitPanel _gitPanel;
    LinuxBrowserPanel _browserPanel;
    LinuxMusicPanel _musicPanel;

    MdStreamHost _streamHost;
    readonly StringBuilder _streamTargetSb = new();
    int _streamShownLen;
    readonly DispatcherTimer _streamTimer = new() { Interval = TimeSpan.FromMilliseconds(18) };
    readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    DateTime _turnStartUtc;
    string _baseStatusText = "Thinking…";
    int _spinStep;
    static readonly string[] SpinFrames = { "⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏" };

    bool _busy;
    bool _closingConfirmed;
    bool _changesExpanded;
    bool _sidebarCollapsed;
    bool _browserFullscreen;
    string _activeRightMode = ""; // "" | "editor" | "git" | "browser"

    bool IsChatMode => string.Equals(_cur?.Mode, "chat", StringComparison.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        _settings = Storage.LoadSettings();
        ThemeManager.Apply(_settings);
        ThemeManager.ThemeChanged += () => Dispatcher.UIThread.Post(RefreshAll);

        foreach (var s in Storage.LoadSessions())
        {
            if (s.Messages.Count == 0) { try { Storage.DeleteSession(s); } catch { } }
            else _sessions.Add(s);
        }

        if (_settings.StartupBehavior == StartupBehavior.RestoreLastWorkspace && _sessions.Count > 0)
        {
            _cur = _sessions.FirstOrDefault(s => s.Id == _settings.ActiveSessionId) ?? _sessions[0];
        }
        else
        {
            _cur = new Session
            {
                Mode = _settings.ActiveMode == "chat" ? "chat" : "code",
                Folder = _settings.StartupBehavior == StartupBehavior.OpenDefaultWorkspace ? _settings.DefaultFolder : _settings.LastFolder
            };
        }
        if (IsChatMode) _lastChatSession = _cur;
        else _lastCodeSession = _cur;

        BuildStaticIcons();
        InitPanels();
        ApplyAppearanceLayout();

        _agent.RequestApproval = (call, outside) =>
        {
            if (_settings.Permissions.ReadOnlyMode) return Task.FromResult(ApprovalResult.Deny);
            bool isEdit = call.Name is "write_file" or "edit_file" or "delete_file";
            bool isCmd = call.Name is "run_command";
            if (!outside)
            {
                if (isEdit && _settings.AutoAcceptEdits) return Task.FromResult(ApprovalResult.Allow);
                if (isCmd && _settings.AutoApproveCommands) return Task.FromResult(ApprovalResult.Allow);
                if (!isEdit && !isCmd) return Task.FromResult(ApprovalResult.Allow);
            }
            var tcs = new TaskCompletionSource<ApprovalResult>();
            Dispatcher.UIThread.Post(() =>
            {
                if (_toolCards.TryGetValue(call.Id, out var card))
                    card.ShowApproval(outside, isEdit, isCmd, res =>
                    {
                        if (res == ApprovalResult.AllowAlways)
                        {
                            if (isEdit) _settings.AutoAcceptEdits = true;
                            if (isCmd) _settings.AutoApproveCommands = true;
                            Storage.SaveSettings(_settings);
                            RefreshAll();
                        }
                        tcs.TrySetResult(res);
                    });
                else
                    tcs.TrySetResult(ApprovalResult.Allow);
            });
            return tcs.Task;
        };

        void OnUi(Action a) => Dispatcher.UIThread.Post(() => { try { a(); } catch (Exception ex) { App.LogCrash("Ui", ex); } });
        _agent.OnStreamStart = _ => OnUi(StartStream);
        _agent.OnStreamDelta = d => OnUi(() =>
        {
            _streamTargetSb.Append(d);
            if (!_streamTimer.IsEnabled) _streamTimer.Start();
        });
        _agent.OnStreamEnd = () => OnUi(FlushStreamToEnd);
        _agent.OnAssistant = m => OnUi(() => { RemoveStream(); RenderAssistant(m); ScrollIfNearBottom(); });
        _agent.OnToolStart = c => OnUi(() => { AppendToolCard(c); ScrollIfNearBottom(); });
        _agent.OnToolDone = (c, res, _) => OnUi(() => { FinishToolCard(c, res); ScrollIfNearBottom(); });
        _agent.OnStatus = s => OnUi(() => { _baseStatusText = string.IsNullOrWhiteSpace(s) ? "Thinking…" : s; UpdateStatusLabel(); });
        _agent.OnFilesChanged = () => OnUi(() => { RebuildChangesBar(); Storage.SaveSession(_cur); _ = RefreshGitChipAsync(); });
        _agent.OnFolderRenamed = _ => OnUi(() => { Storage.SaveSession(_cur); RefreshAll(); });
        _agent.OnCompacted = _ => OnUi(UpdateUsageRing);

        _streamTimer.Tick += (_, _) => AdvanceSmoothStream();
        _statusTimer.Tick += (_, _) => { _spinStep = (_spinStep + 1) % SpinFrames.Length; UpdateStatusLabel(); };

        AddHandler(DragDrop.DropEvent, OnDropFiles);
        KeyDown += Window_KeyDown;
        Closing += OnWindowClosing;

        RebuildTranscript();
        RefreshAll();

        Opened += async (_, _) =>
        {
            await McpManager.SyncServersAsync(_settings);
            await SyncMissingModelsAsync();
            if (_settings.Providers.All(x => !x.Configured)) OpenSettingsAt("providers");
        };
    }

    async void OnWindowClosing(object sender, WindowClosingEventArgs e)
    {
        if (_busy && _settings.ConfirmExitWithActiveTasks && !_closingConfirmed)
        {
            e.Cancel = true;
            if (await PopUi.ConfirmAsync(this, "Active Task Running", "A task is still running. Close Cinder Code anyway?"))
            {
                _closingConfirmed = true;
                try { _cts?.Cancel(); } catch { }
                Close();
            }
            return;
        }
        _settings.ActiveSessionId = _cur?.Id ?? "";
        _termPanel?.DisposeAll();
        _browserPanel?.DisposeAll();
        _musicPanel?.DisposeAll();
        Storage.SaveSettings(_settings);
        McpManager.DisposeAll();
    }

    async Task SyncMissingModelsAsync()
    {
        bool any = false;
        foreach (var p in _settings.Providers.Where(x => x.Configured && (x.Models.Count == 0 || x.IsOllama)).ToList())
        {
            try
            {
                var found = p.IsLocal
                    ? (await ModelLimits.ProbeLocalAsync(p, CancellationToken.None)).models
                    : await ModelLimits.FetchModelsAsync(p, CancellationToken.None);
                if (found.Count > 0)
                {
                    if (p.IsOllama)
                    {
                        p.Models.Clear();
                        p.Models.AddRange(found);
                        if (string.IsNullOrWhiteSpace(p.Model) || !p.Models.Contains(p.Model, StringComparer.OrdinalIgnoreCase))
                            p.Model = found[0];
                    }
                    else
                    {
                        p.Models.AddRange(found);
                        if (string.IsNullOrWhiteSpace(p.Model)) p.Model = found[0];
                    }
                    p.NormalizeModels();
                    any = true;
                }
            }
            catch { }
        }
        if (any)
        {
            Storage.SaveSettings(_settings);
            Dispatcher.UIThread.Post(RefreshAll);
        }
    }

    void InitPanels()
    {
        _termPanel = new LinuxTerminalPanel(_settings, () => _cur?.Folder ?? "");
        _termPanel.CloseRequested += () => SetTerminalVisible(false);
        BottomPanelHost.Child = _termPanel;
        _agent.TerminalPanel = _termPanel;

        _editorPanel = new LinuxEditorPanel(_settings, () => _cur?.Folder ?? "");
        _editorPanel.CloseRequested += () => SetRightPanel("");

        _gitPanel = new LinuxGitPanel(_settings, () => _cur?.Folder ?? "");
        _gitPanel.CloseRequested += () => SetRightPanel("");
        _gitPanel.BranchChanged += () => _ = RefreshGitChipAsync();

        _browserPanel = new LinuxBrowserPanel(_settings);
        _browserPanel.CloseRequested += () => { _browserFullscreen = false; SetRightPanel(""); };
        _browserPanel.FullscreenToggled += () =>
        {
            _browserFullscreen = !_browserFullscreen;
            double w = _browserFullscreen ? Math.Max(680, Bounds.Width - 340) : 540;
            MiddleSplitGrid.ColumnDefinitions[2].Width = new GridLength(w);
        };
        _agent.BrowserPanel = _browserPanel;

        _musicPanel = new LinuxMusicPanel();
        _musicPanel.CloseRequested += () => SetRightPanel("");
        _agent.MusicPanel = _musicPanel;
    }

    void ApplyAppearanceLayout()
    {
        bool rightSide = _settings.Appearance.SidebarPosition == SidebarSide.Right;
        Grid.SetColumn(Sidebar, rightSide ? 2 : 0);
        Sidebar.BorderThickness = rightSide ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
        Transcript.Margin = _settings.Appearance.CompactMode ? new Thickness(14, 10) : new Thickness(24, 20);
        Transcript.Spacing = _settings.Appearance.CompactMode ? 6 : 10;
    }

    void BuildStaticIcons()
    {
        MenuBtn.Content = Icons.Muted(Icons.Menu, 15);
        SideCollapseBtn.Content = Icons.Muted(Icons.Sidebar, 15);
        ShowSideBtn.Content = Icons.Muted(Icons.Sidebar, 15);
        BackBtn.Content = Icons.Muted(Icons.Back, 13);
        FwdBtn.Content = Icons.Muted(Icons.Forward, 13);
        TopSearchBtn.Content = Icons.Muted(Icons.Search, 13);
        SearchRowIco.Content = Icons.Muted(Icons.Search, 13);
        UserChevHost.Content = Icons.Muted(Icons.ChevDown, 10);
        PanelBtn.Content = Icons.Muted(Icons.Sliders, 15);
        SettingsTopBtn.Content = Icons.Muted(Icons.Settings, 15);
        PlusBtn.Content = Icons.Make(Icons.Plus, 15);

        NewBtn.Content = SideRow(Icons.NewChat, "New session");
        CreateBtn.Content = SideRow(Icons.Plus, "Create", rightChevron: true);
        ProjectsBtn.Content = SideRow(Icons.Folder, "Projects");
        LibraryBtn.Content = SideRow(Icons.Library, "Your library");
        ExploreBtn.Content = SideRow(Icons.Globe, "Explore");
        SideSearchBtn.Content = SideRow(Icons.Search, "Search");

        ChatModeTabBtn.Content = ModeChip(Icons.ChatBubble, "Chat");
        CodeModeTabBtn.Content = ModeChip(Icons.CodeGlyph, "Code");

        ComputerChip.Content = ChipContent(Icons.Computer, "This computer");
    }

    static Control SideRow(string iconPath, string label, bool rightChevron = false)
    {
        var dp = new DockPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        if (rightChevron)
        {
            var chev = Icons.Muted(Icons.ChevRight, 11);
            DockPanel.SetDock(chev, Dock.Right);
            dp.Children.Add(chev);
        }
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        sp.Children.Add(Icons.Make(iconPath, 14));
        sp.Children.Add(new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        dp.Children.Add(sp);
        return dp;
    }

    static StackPanel ModeChip(string iconPath, string label) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { Icons.Make(iconPath, 12), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } }
    };

    static StackPanel ChipContent(string iconPath, string label) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { Icons.Muted(iconPath, 13), new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, Icons.Muted(Icons.ChevDown, 9) }
    };

    void RefreshAll()
    {
        var p = _settings.Active();
        bool chat = IsChatMode;

        ChatModeTabBtn.Background = !chat ? Brushes.Transparent : CTheme.Selected;
        CodeModeTabBtn.Background = chat ? Brushes.Transparent : CTheme.Selected;
        ChatModeTabBtn.Foreground = !chat ? CTheme.Muted : CTheme.Text;
        CodeModeTabBtn.Foreground = chat ? CTheme.Muted : CTheme.Text;

        ComputerChip.IsVisible = !chat;
        FolderChip.IsVisible = !chat;
        PermChip.IsVisible = !chat;
        var dirName = string.IsNullOrWhiteSpace(_cur?.Folder) ? "Start from scratch" : _cur.FolderName;
        FolderChip.Content = ChipContent(Icons.Folder, dirName);

        var eff = ModelLimits.EffectiveEffort(p, p.Model, _settings.Effort);
        var effStr = string.IsNullOrEmpty(eff) ? "" : " · " + ModelLimits.EffortLabel(eff);
        ModelChipText.Text = $"{p.Model}{effStr}";

        PermChipText.Text = _settings.Permissions.ReadOnlyMode
            ? "Read-only"
            : (_settings.AutoAcceptEdits ? "Auto" : "Ask");

        AvatarHost.Children.Clear();
        AvatarHost.Children.Add(CTheme.BuildAvatar(_settings, 22, 10.5));
        ProfileText.Text = _settings.DisplayName();
        ProfileSub.Text = p.Name;

        TitleText.Text = _cur.Messages.Count == 0
            ? (chat ? "New chat" : (string.IsNullOrEmpty(_cur.Folder) ? "New code session" : _cur.Folder))
            : _cur.Title;

        BackBtn.IsEnabled = _navBack.Count > 0;
        BackBtn.Opacity = _navBack.Count > 0 ? 1.0 : 0.35;
        FwdBtn.IsEnabled = _navFwd.Count > 0;
        FwdBtn.Opacity = _navFwd.Count > 0 ? 1.0 : 0.35;

        ApplyAppearanceLayout();
        UpdateSendButtonVisual();
        UpdateUsageRing();
        RebuildSidebar();
        RebuildChangesBar();
        RebuildAttachments();
        RebuildEmptyState();
        _ = RefreshGitChipAsync();
    }

    void UpdateSendButtonVisual()
    {
        SendBtn.Content = Icons.Make(_busy ? Icons.StopSquare : Icons.SendArrow, 15, Brushes.White);
        ToolTip.SetTip(SendBtn, _busy ? "Stop generation (Esc)" : "Send message");
    }

    void UpdateStatusLabel()
    {
        if (!_busy) { StatusText.IsVisible = false; return; }
        var sec = (int)(DateTime.UtcNow - _turnStartUtc).TotalSeconds;
        StatusText.Text = $"{SpinFrames[_spinStep]}  {_baseStatusText}  ({sec}s)  · esc to stop";
        StatusText.IsVisible = true;
        _currentWorkGroup?.SetElapsed(sec);
    }

    void UpdateUsageRing()
    {
        var p = _settings.Active();
        long used = UsagePopup.EstimateContextTokens(_cur);
        int limit = _settings.GetModelTuning(p.Model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(p, p.Model);
        double frac = Math.Clamp((double)used / Math.Max(1, limit), 0, 1);
        RingArc.SweepAngle = frac * 360.0;
        RingArc.Stroke = frac >= 0.90 ? CTheme.Red : frac >= 0.75 ? CTheme.B("#E5A93B") : CTheme.Accent;
        UsageChipText.Text = used == 0 ? "0%" : (frac >= 0.01 ? $"{frac * 100:0}%" : "<1%");
    }

    async Task RefreshGitChipAsync()
    {
        var dir = _cur?.Folder ?? "";
        if (!IsChatMode && _settings.Git.AutoDetectRepos && !string.IsNullOrWhiteSpace(dir) && GitService.IsRepo(dir))
        {
            var br = await GitService.GetBranchAsync(dir);
            GitChipText.Text = $"⎇ {br}";
            GitToggleBtn.IsVisible = true;
        }
        else GitToggleBtn.IsVisible = false;
    }

    static Canvas BuildMascot()
    {
        var c = new Canvas { Width = 52, Height = 44, HorizontalAlignment = HorizontalAlignment.Center };
        var body = new Rectangle { Width = 36, Height = 22, RadiusX = 6, RadiusY = 6, Fill = CTheme.Accent };
        Canvas.SetLeft(body, 8); Canvas.SetTop(body, 8);
        var lClaw = new Rectangle { Width = 7, Height = 10, RadiusX = 3, RadiusY = 3, Fill = CTheme.Accent };
        Canvas.SetLeft(lClaw, 1); Canvas.SetTop(lClaw, 12);
        var rClaw = new Rectangle { Width = 7, Height = 10, RadiusX = 3, RadiusY = 3, Fill = CTheme.Accent };
        Canvas.SetLeft(rClaw, 44); Canvas.SetTop(rClaw, 12);
        var lEye = new Rectangle { Width = 5, Height = 5, RadiusX = 1, RadiusY = 1, Fill = CTheme.Bg };
        Canvas.SetLeft(lEye, 16); Canvas.SetTop(lEye, 15);
        var rEye = new Rectangle { Width = 5, Height = 5, RadiusX = 1, RadiusY = 1, Fill = CTheme.Bg };
        Canvas.SetLeft(rEye, 31); Canvas.SetTop(rEye, 15);
        c.Children.Add(body); c.Children.Add(lClaw); c.Children.Add(rClaw); c.Children.Add(lEye); c.Children.Add(rEye);
        for (int i = 0; i < 4; i++)
        {
            var leg = new Rectangle { Width = 4, Height = 8, RadiusX = 2, RadiusY = 2, Fill = CTheme.Accent };
            Canvas.SetLeft(leg, 11 + i * 9); Canvas.SetTop(leg, 30);
            c.Children.Add(leg);
        }
        return c;
    }

    void RebuildEmptyState()
    {
        bool empty = _cur.Messages.Count == 0;
        ChatScroll.IsVisible = !empty;
        EmptyScroll.IsVisible = empty;
        if (!empty) return;

        EmptyHost.Children.Clear();
        var root = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12, MaxWidth = 580 };

        root.Children.Add(BuildMascot());

        var hr = DateTime.Now.Hour;
        var greet = hr < 12 ? "Good morning" : hr < 18 ? "Good afternoon" : "Good evening";
        root.Children.Add(new TextBlock
        {
            Text = $"{greet}, {_settings.DisplayName()}",
            FontSize = 24, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center
        });

        var p = _settings.Active();
        var modelBtn = new Button
        {
            Content = $"{p.Model} · {p.Name}",
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = CTheme.Accent, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(8, 2)
        };
        modelBtn.Click += ModelChip_Click;
        root.Children.Add(modelBtn);

        root.Children.Add(new TextBlock
        {
            Text = IsChatMode
                ? "Chat freely, upload files/images, or switch to Code mode anytime."
                : "Edit codebases, run Linux shell commands, inspect diffs, and use MCP tools.",
            FontSize = 13.5, Foreground = CTheme.Muted, HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center
        });

        var starters = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        void StarterCard(string title, string prompt)
        {
            var b = new Button
            {
                Margin = new Thickness(5), Padding = new Thickness(14, 10),
                Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = prompt, FontSize = 11.5, Foreground = CTheme.Muted, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis }
                    }
                }
            };
            b.Click += (_, _) => { InputBox.Text = prompt; InputBox.Focus(); InputBox.CaretIndex = prompt.Length; };
            starters.Children.Add(b);
        }

        if (IsChatMode)
        {
            StarterCard("Explain an architecture", "Break down how async/await state machines work in .NET");
            StarterCard("Debug an error", "Help me diagnose a segfault or stack trace step by step");
            StarterCard("Review my code", "Review this snippet for edge cases and performance improvements");
            StarterCard("Brainstorm ideas", "Propose 3 clean ways to structure a CLI + desktop app");
        }
        else
        {
            StarterCard("Explore this workspace", "Scan the project folder and summarize the architecture");
            StarterCard("Find & fix a bug", "Inspect recent git changes and check for potential bugs");
            var recentFolders = _sessions.Where(s => !string.IsNullOrWhiteSpace(s.Folder))
                .Select(s => s.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            if (recentFolders.Count > 0)
            {
                var rf = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
                rf.Children.Add(new TextBlock { Text = "Recent folders", FontSize = 11.5, Foreground = CTheme.Muted, HorizontalAlignment = HorizontalAlignment.Center });
                var rfWrap = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                foreach (var dir in recentFolders)
                {
                    var d = dir;
                    var fb = new Button { Content = System.IO.Path.GetFileName(d.TrimEnd('/')), FontSize = 11.5, Padding = new Thickness(9, 4), Margin = new Thickness(3) };
                    ToolTip.SetTip(fb, d);
                    fb.Click += (_, _) => { _cur.Folder = d; _settings.LastFolder = d; Storage.SaveSettings(_settings); RefreshAll(); };
                    rfWrap.Children.Add(fb);
                }
                rf.Children.Add(rfWrap);
                root.Children.Add(rf);
            }
        }

        root.Children.Add(starters);
        EmptyHost.Children.Add(root);
    }

    void RebuildSidebar()
    {
        SidePanel.Children.Clear();
        NewBtn.Background = _cur.Messages.Count == 0 ? CTheme.Selected : Brushes.Transparent;

        var q = (SearchBox.Text ?? "").Trim();
        var filtered = _sessions.Where(s => q.Length == 0 ||
            s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            (s.FolderName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(s => s.Updated)
            .ToList();

        var chats = filtered.Where(s => string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase)).ToList();
        var code = filtered.Where(s => !string.Equals(s.Mode, "chat", StringComparison.OrdinalIgnoreCase)).ToList();

        Button SessionRow(Session sess)
        {
            bool cur = sess == _cur;
            var dock = new DockPanel();
            var del = new Button
            {
                Content = "✕", FontSize = 10, Padding = new Thickness(5, 1),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = CTheme.Muted
            };
            del.Click += (_, e) => { e.Handled = true; if (!_busy) DeleteSession(sess); };
            DockPanel.SetDock(del, Dock.Right);
            dock.Children.Add(del);
            dock.Children.Add(new TextBlock { Text = sess.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

            var b = new Button
            {
                Content = dock, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6), Background = cur ? CTheme.Selected : Brushes.Transparent, BorderThickness = new Thickness(0)
            };
            b.Click += (_, _) => { if (!_busy) OpenSession(sess); };
            var cm = new ContextMenu();
            var delItem = new MenuItem { Header = sess.Mode == "chat" ? "Delete chat" : "Delete session" };
            delItem.Click += (_, _) => { if (!_busy) DeleteSession(sess); };
            cm.Items.Add(delItem);
            b.ContextMenu = cm;
            return b;
        }

        if (chats.Count > 0)
        {
            SidePanel.Children.Add(new TextBlock { Text = "Chats", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(8, 6, 4, 2) });
            foreach (var s in chats) SidePanel.Children.Add(SessionRow(s));
        }

        if (code.Count > 0)
        {
            SidePanel.Children.Add(new TextBlock { Text = "Folders", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(8, 10, 4, 2) });
            foreach (var grp in code.GroupBy(s => string.IsNullOrWhiteSpace(s.Folder) ? "(No folder)" : s.Folder, StringComparer.OrdinalIgnoreCase))
            {
                var key = grp.Key;
                bool collapsed = _collapsedFolders.Contains(key);
                var label = key == "(No folder)" ? key : System.IO.Path.GetFileName(key.TrimEnd('/'));
                var hdrBtn = new Button
                {
                    Content = $"{(collapsed ? "▸" : "▾")} {label} ({grp.Count()})",
                    FontSize = 11.5, Foreground = CTheme.Muted, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Padding = new Thickness(6, 3), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
                };
                hdrBtn.Click += (_, _) => { if (!_collapsedFolders.Add(key)) _collapsedFolders.Remove(key); RebuildSidebar(); };
                SidePanel.Children.Add(hdrBtn);
                if (!collapsed)
                    foreach (var s in grp) SidePanel.Children.Add(SessionRow(s));
            }
        }
    }

    void OpenSession(Session sess, bool pushBack = true)
    {
        if (sess == null || sess == _cur) return;
        if (pushBack && _cur != null) { _navBack.Add(_cur); _navFwd.Clear(); }
        _cur = sess;
        if (IsChatMode) _lastChatSession = _cur;
        else _lastCodeSession = _cur;
        RebuildTranscript();
        RefreshAll();
    }

    void DeleteSession(Session s)
    {
        Storage.DeleteSession(s);
        _sessions.Remove(s);
        _navBack.RemoveAll(x => x == s);
        _navFwd.RemoveAll(x => x == s);
        if (_lastChatSession == s) _lastChatSession = null;
        if (_lastCodeSession == s) _lastCodeSession = null;
        if (_cur == s)
        {
            _cur = new Session { Mode = IsChatMode ? "chat" : "code", Folder = IsChatMode ? "" : _settings.DefaultFolder };
            RebuildTranscript();
        }
        RefreshAll();
    }

    // ---- Navigation / Sidebar Actions ----
    void SidebarToggle_Click(object s, RoutedEventArgs e)
    {
        _sidebarCollapsed = !_sidebarCollapsed;
        Sidebar.IsVisible = !_sidebarCollapsed;
        ShowSideBtn.IsVisible = _sidebarCollapsed;
    }

    void Back_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _navBack.Count == 0) return;
        _navFwd.Add(_cur);
        var prev = _navBack[^1];
        _navBack.RemoveAt(_navBack.Count - 1);
        OpenSession(prev, pushBack: false);
    }

    void Forward_Click(object s, RoutedEventArgs e)
    {
        if (_busy || _navFwd.Count == 0) return;
        _navBack.Add(_cur);
        var nxt = _navFwd[^1];
        _navFwd.RemoveAt(_navFwd.Count - 1);
        OpenSession(nxt, pushBack: false);
    }

    void SearchToggle_Click(object s, RoutedEventArgs e)
    {
        SearchRow.IsVisible = !SearchRow.IsVisible;
        if (SearchRow.IsVisible) SearchBox.Focus();
        else SearchBox.Text = "";
    }

    void SearchBox_TextChanged(object s, TextChangedEventArgs e) => RebuildSidebar();
    void NewSession_Click(object s, RoutedEventArgs e) { if (!_busy) SwitchMode(IsChatMode ? "chat" : "code", forceNew: true); }

    void Create_Click(object s, RoutedEventArgs e)
    {
        var cm = new ContextMenu();
        var i1 = new MenuItem { Header = "New code session" }; i1.Click += (_, _) => { if (!_busy) SwitchMode("code", forceNew: true); };
        var i2 = new MenuItem { Header = "New chat" }; i2.Click += (_, _) => { if (!_busy) SwitchMode("chat", forceNew: true); };
        var i3 = new MenuItem { Header = "New workspace from folder…" }; i3.Click += (_, _) => ChooseFolder_Click(null, null);
        cm.Items.Add(i1); cm.Items.Add(i2); cm.Items.Add(i3);
        cm.Open(CreateBtn);
    }

    void Menu_Click(object s, RoutedEventArgs e) => UserBtn_Click(s, e);
    void Projects_Click(object s, RoutedEventArgs e) => ChooseFolder_Click(s, e);
    void Library_Click(object s, RoutedEventArgs e) => OpenPath(Storage.SessionsPath);
    void Explore_Click(object s, RoutedEventArgs e) => ModelChip_Click(s, e);

    void ChatModeTab_Click(object s, RoutedEventArgs e) => SwitchMode("chat", forceNew: false);
    void CodeModeTab_Click(object s, RoutedEventArgs e) => SwitchMode("code", forceNew: false);

    void SwitchMode(string mode, bool forceNew)
    {
        if (_busy) return;
        _settings.ActiveMode = mode;
        if (IsChatMode) _lastChatSession = _cur;
        else _lastCodeSession = _cur;

        if (!forceNew && _cur.Messages.Count == 0)
        {
            _cur.Mode = mode;
            if (mode == "code" && string.IsNullOrWhiteSpace(_cur.Folder)) _cur.Folder = _settings.DefaultFolder;
            if (mode == "chat") _cur.Folder = "";
        }
        else if (forceNew)
        {
            _cur = new Session { Mode = mode, Folder = mode == "code" ? _settings.DefaultFolder : "" };
            _termPanel?.OnNewChatSession();
        }
        else
        {
            var last = mode == "chat" ? _lastChatSession : _lastCodeSession;
            _cur = last ?? _sessions.FirstOrDefault(x => x.Mode == mode) ?? new Session { Mode = mode, Folder = mode == "code" ? _settings.DefaultFolder : "" };
        }
        RebuildTranscript();
        RefreshAll();
    }

    void Panel_Click(object s, RoutedEventArgs e)
    {
        var cm = new ContextMenu();
        var copy = new MenuItem { Header = "Copy conversation" };
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                await cb.SetTextAsync(string.Join("\n\n", _cur.Messages.Select(m => $"[{m.Role}]\n{m.Text}")));
        };
        var openDir = new MenuItem { Header = "Open project folder", IsEnabled = !string.IsNullOrWhiteSpace(_cur?.Folder) };
        openDir.Click += (_, _) => OpenPath(_cur.Folder);
        var usage = new MenuItem { Header = "Usage & Statistics…" };
        usage.Click += (_, _) => OpenSettingsAt("usage");
        var insp = new MenuItem { Header = "Request Inspector…" };
        insp.Click += (_, _) => OpenSettingsAt("inspector");
        var del = new MenuItem { Header = "Delete session" };
        del.Click += (_, _) => { if (!_busy) DeleteSession(_cur); };
        cm.Items.Add(copy); cm.Items.Add(openDir); cm.Items.Add(new Separator());
        cm.Items.Add(usage); cm.Items.Add(insp); cm.Items.Add(new Separator()); cm.Items.Add(del);
        cm.Open(PanelBtn);
    }

    void CommandPalette_Click(object s, RoutedEventArgs e)
    {
        string KeyFor(string id) => _settings.Shortcuts.FirstOrDefault(x => x.ActionId == id)?.Gesture ?? "";
        var cmds = new List<(string Title, string Category, string Shortcut, Action Run)>
        {
            ("Open Settings", "General", KeyFor("open_settings"), () => OpenSettingsAt("general")),
            ("Providers & API Keys", "Settings", "", () => OpenSettingsAt("providers")),
            ("Addons, Packages & Skills", "Extensions", "", () => OpenSettingsAt("addons")),
            ("Reload Addons & Skills", "Extensions", "", () => { Addons.AddonManager.Invalidate(); _ = McpManager.SyncServersAsync(_settings); }),
            ("Appearance & Themes", "Settings", "", () => OpenSettingsAt("appearance")),
            ("Usage & Cost Dashboard", "Analytics", "", () => OpenSettingsAt("usage")),
            ("Request Inspector & Context Debugger", "Debug", "", () => OpenSettingsAt("inspector")),
            ("New Conversation", "Session", KeyFor("new_conversation"), () => NewSession_Click(null, null)),
            ("Toggle Sidebar", "View", KeyFor("toggle_sidebar"), () => SidebarToggle_Click(null, null)),
            ("Toggle Terminal", "Development", KeyFor("toggle_terminal"), () => ToggleTerminal_Click(null, null)),
            ("New Terminal Tab", "Development", KeyFor("new_terminal"), () => { SetTerminalVisible(true); _termPanel.NewTab(); }),
            ("Toggle Built-in Browser", "Development", KeyFor("toggle_browser"), () => ToggleBrowser_Click(null, null)),
            ("New Browser Tab", "Development", KeyFor("new_browser_tab"), () => { if (_activeRightMode != "browser") SetRightPanel("browser"); _browserPanel.CreateTab(_settings.Browser.Homepage); }),
            ("Toggle Code Editor", "Development", KeyFor("toggle_editor"), () => ToggleEditor_Click(null, null)),
            ("Search Workspace Files", "Editor", KeyFor("search_files"), () => { if (_activeRightMode != "editor") SetRightPanel("editor"); _editorPanel.FocusSearch(); }),
            ("Save Active File", "Editor", KeyFor("save_file"), () => _editorPanel?.SaveActive()),
            ("Toggle Git Panel", "Development", KeyFor("toggle_git"), () => ToggleGit_Click(null, null)),
            ("Switch Model", "AI", KeyFor("switch_model"), () => ModelChip_Click(null, null)),
            ("Switch Provider", "AI", KeyFor("switch_provider"), () => OpenSettingsAt("providers")),
        };
        new CommandPaletteWindow(cmds).ShowDialog(this);
    }

    // ---- Popovers ----
    void UserBtn_Click(object s, RoutedEventArgs e)
    {
        _ = new UserMenuPopup(
            UserBtn, _settings, _cur,
            openProfile: () => OpenSettingsAt("general"),
            openSettings: () => OpenSettingsAt("general"),
            openUsage: () => UsageChip_Click(null, null),
            toggleAutoAccept: () => { _settings.AutoAcceptEdits = !_settings.AutoAcceptEdits; Storage.SaveSettings(_settings); RefreshAll(); },
            setEffort: eff => { _settings.Effort = eff; Storage.SaveSettings(_settings); RefreshAll(); },
            openSessionsFolder: () => OpenPath(Storage.SessionsPath),
            newSession: () => NewSession_Click(null, null),
            quit: Close);
    }

    void ModelChip_Click(object s, RoutedEventArgs e)
    {
        _ = new ModelPickerPopup(
            ModelChip, _settings,
            changed: () => { Storage.SaveSettings(_settings); RefreshAll(); },
            openSettings: prov => OpenSettingsAt("providers", prov),
            openAddModels: prov => _ = OpenAddModelsAsync(prov));
    }

    void PermChip_Click(object s, RoutedEventArgs e) =>
        _ = new PermPopup(PermChip, _settings, RefreshAll, () => OpenSettingsAt("permissions"));

    void UsageChip_Click(object s, RoutedEventArgs e) =>
        _ = new UsagePopup(UsageChip, _settings, _cur, CompactContextAsync);

    void ComputerChip_Click(object s, RoutedEventArgs e) => ToggleTerminal_Click(s, e);
    void FolderChip_Click(object s, RoutedEventArgs e) => ChooseFolder_Click(s, e);

    async Task OpenAddModelsAsync(string preselect)
    {
        var dlg = new AddModelsDialog(_settings, preselect);
        await dlg.ShowDialog(this);
        if (dlg.Changed) { Storage.SaveSettings(_settings); RefreshAll(); }
    }

    void Settings_Click(object s, RoutedEventArgs e) => OpenSettingsAt("general");

    async void OpenSettingsAt(string section, string preselectProvider = null)
    {
        var dlg = new SettingsWindow(_settings, preselectProvider, section, updated =>
        {
            _settings = updated;
            _editorPanel?.ApplySettings();
            _termPanel?.ApplySettings();
            _ = McpManager.SyncServersAsync(_settings);
            RefreshAll();
        });
        await dlg.ShowDialog(this);
        if (dlg.Saved)
        {
            _settings = dlg.Result;
            _editorPanel?.ApplySettings();
            _termPanel?.ApplySettings();
            _ = McpManager.SyncServersAsync(_settings);
            RefreshAll();
        }
    }

    async Task CompactContextAsync()
    {
        if (_busy || _cur.Messages.Count < 3) return;
        _busy = true; _turnStartUtc = DateTime.UtcNow; _baseStatusText = "Compacting context…";
        _statusTimer.Start(); UpdateSendButtonVisual(); UpdateStatusLabel();
        try { await _agent.CompactNowAsync(_settings, _settings.Active(), _cur, CancellationToken.None); }
        catch { }
        finally
        {
            _busy = false; _statusTimer.Stop(); StatusText.IsVisible = false;
            UpdateSendButtonVisual();
            RebuildTranscript(); RefreshAll();
        }
    }

    // ---- Docked Right / Bottom Panels ----
    bool IsTerminalVisible() => BottomPanelHost.IsVisible || (_activeRightMode == "terminal");

    void SetTerminalVisible(bool show)
    {
        if (_settings.Terminal.PanelPosition == PanelDockSide.Right)
        {
            BottomPanelHost.IsVisible = false;
            BottomSplitter.IsVisible = false;
            if (show) SetRightPanel("terminal");
            else if (_activeRightMode == "terminal") SetRightPanel("");
            TermToggleBtn.Background = show ? CTheme.Selected : Brushes.Transparent;
            if (show) { _termPanel.EnsureTab(); _termPanel.FocusInput(); }
            return;
        }
        if (_activeRightMode == "terminal") SetRightPanel("");
        WorkspaceGrid.RowDefinitions[2].Height = show ? new GridLength(Math.Clamp(_settings.Terminal.PanelHeight, 140, 500)) : GridLength.Auto;
        BottomPanelHost.IsVisible = show;
        BottomSplitter.IsVisible = show;
        if (show) BottomPanelHost.Child = _termPanel;
        TermToggleBtn.Background = show ? CTheme.Selected : Brushes.Transparent;
        if (show) { _termPanel.EnsureTab(); _termPanel.FocusInput(); }
    }

    void SetRightPanel(string mode)
    {
        _activeRightMode = mode;
        bool open = !string.IsNullOrEmpty(mode);
        RightPanelHost.IsVisible = open;
        RightSplitter.IsVisible = open;
        if (open)
        {
            double w = mode == "browser" ? (_browserFullscreen ? Math.Max(680, Bounds.Width - 340) : 540) : 460;
            MiddleSplitGrid.ColumnDefinitions[2].Width = new GridLength(w);
        }
        else
        {
            MiddleSplitGrid.ColumnDefinitions[2].Width = GridLength.Auto;
        }
        EditorToggleBtn.Background = mode == "editor" ? CTheme.Selected : Brushes.Transparent;
        BrowserToggleBtn.Background = mode == "browser" ? CTheme.Selected : Brushes.Transparent;
        MusicToggleBtn.Background = mode == "music" ? CTheme.Selected : Brushes.Transparent;
        GitToggleBtn.Background = mode == "git" ? CTheme.Selected : Brushes.Transparent;
        if (_settings.Terminal.PanelPosition == PanelDockSide.Right)
            TermToggleBtn.Background = mode == "terminal" ? CTheme.Selected : Brushes.Transparent;

        if (!open) { RightPanelHost.Child = null; return; }
        if (mode == "editor") RightPanelHost.Child = _editorPanel;
        else if (mode == "git") { RightPanelHost.Child = _gitPanel; _ = _gitPanel.RefreshAsync(); }
        else if (mode == "browser") RightPanelHost.Child = _browserPanel;
        else if (mode == "music") RightPanelHost.Child = _musicPanel;
        else if (mode == "terminal") { RightPanelHost.Child = _termPanel; _termPanel.EnsureTab(); _termPanel.FocusInput(); }
    }

    void ToggleTerminal_Click(object s, RoutedEventArgs e) => SetTerminalVisible(!IsTerminalVisible());
    void ToggleEditor_Click(object s, RoutedEventArgs e) => SetRightPanel(_activeRightMode == "editor" ? "" : "editor");
    void ToggleBrowser_Click(object s, RoutedEventArgs e) => SetRightPanel(_activeRightMode == "browser" ? "" : "browser");
    void ToggleMusic_Click(object s, RoutedEventArgs e) => SetRightPanel(_activeRightMode == "music" ? "" : "music");
    void ToggleGit_Click(object s, RoutedEventArgs e) => SetRightPanel(_activeRightMode == "git" ? "" : "git");

    // ---- Files / Drag & Drop / Clipboard / Changes ----
    async void ChooseFolder_Click(object s, RoutedEventArgs e)
    {
        var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose workspace folder", AllowMultiple = false });
        if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { Length: > 0 } p)
        {
            _cur.Folder = p;
            _cur.FolderAutoCreated = false;
            _settings.LastFolder = p;
            Storage.SaveSettings(_settings);
            RefreshAll();
        }
    }

    void Upload_Click(object s, RoutedEventArgs e)
    {
        var cm = new ContextMenu();
        var f1 = new MenuItem { Header = "Upload files or images…" };
        f1.Click += async (_, _) => await PickFilesAsync();
        var f2 = new MenuItem { Header = "Insert file path…" };
        f2.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Pick file to insert path", AllowMultiple = false });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { Length: > 0 } p)
            {
                InputBox.Text = (InputBox.Text ?? "") + (string.IsNullOrEmpty(InputBox.Text) ? "" : " ") + p;
                InputBox.Focus();
            }
        };
        var f3 = new MenuItem { Header = "Choose workspace folder…" };
        f3.Click += (_, _) => ChooseFolder_Click(null, null);
        cm.Items.Add(f1); cm.Items.Add(f2); cm.Items.Add(f3);
        cm.Open(PlusBtn);
    }

    async Task PickFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Upload files or images", AllowMultiple = true });
        AttachPaths(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)));
    }

    void AttachPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (!File.Exists(p)) continue;
            if (_pendingAttachments.Any(a => string.Equals(a.Path, p, StringComparison.OrdinalIgnoreCase))) continue;
            try { _pendingAttachments.Add(AttachmentHelper.LoadFromFile(p)); }
            catch (Exception ex) { ShowError($"Could not attach {System.IO.Path.GetFileName(p)}: {ex.Message}"); }
        }
        RebuildAttachments();
    }

    void OnDropFiles(object sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null) return;
        AttachPaths(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)));
    }

    async void TryPasteClipboardAttachmentAsync()
    {
        try
        {
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb == null) return;
            var formats = await cb.GetFormatsAsync();
            if (formats.Contains(DataFormats.Files) && await cb.GetDataAsync(DataFormats.Files) is IEnumerable<IStorageItem> items)
            {
                AttachPaths(items.Select(i => i.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)));
            }
        }
        catch { }
    }

    void RebuildAttachments()
    {
        AttachmentStrip.Children.Clear();
        AttachmentStrip.IsVisible = _pendingAttachments.Count > 0;
        foreach (var a in _pendingAttachments.ToList())
        {
            var att = a;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (att.IsImage && !string.IsNullOrEmpty(att.Base64Data))
            {
                try
                {
                    using var ms = new MemoryStream(Convert.FromBase64String(att.Base64Data));
                    sp.Children.Add(new Image { Source = new Bitmap(ms), Width = 22, Height = 22, Stretch = Stretch.UniformToFill });
                }
                catch { }
            }
            var sizeStr = att.SizeBytes > 0 ? $" ({att.SizeBytes / 1024.0:0.#} KB)" : "";
            sp.Children.Add(new TextBlock { Text = att.Name + sizeStr, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            var rm = new Button { Content = "✕", FontSize = 10, Padding = new Thickness(4, 1), BorderThickness = new Thickness(0) };
            rm.Click += (_, _) => { _pendingAttachments.Remove(att); RebuildAttachments(); };
            sp.Children.Add(rm);
            AttachmentStrip.Children.Add(new Border
            {
                Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 3), Child = sp
            });
        }
    }

    void RebuildChangesBar()
    {
        ChangesBarHost.Children.Clear();
        var files = _cur?.ChangedFiles;
        if (IsChatMode || files == null || files.Count == 0) { ChangesBarHost.IsVisible = false; return; }
        ChangesBarHost.IsVisible = true;
        int add = files.Sum(f => f.Added), rem = files.Sum(f => f.Removed);

        if (_changesExpanded)
        {
            var lst = new StackPanel { Spacing = 4 };
            foreach (var rec in files)
            {
                var r = rec;
                var row = new DockPanel();
                var stats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                stats.Children.Add(new TextBlock { Text = $"+{r.Added}", Foreground = CTheme.Green, FontFamily = CTheme.Mono, FontSize = 12 });
                stats.Children.Add(new TextBlock { Text = $"-{r.Removed}", Foreground = CTheme.Red, FontFamily = CTheme.Mono, FontSize = 12 });
                DockPanel.SetDock(stats, Dock.Right);
                row.Children.Add(stats);
                var badge = r.Kind == "created" ? "A" : r.Kind == "deleted" ? "D" : "M";
                var rel = !string.IsNullOrEmpty(_cur.Folder) && r.FilePath.StartsWith(_cur.Folder, StringComparison.OrdinalIgnoreCase)
                    ? System.IO.Path.GetRelativePath(_cur.Folder, r.FilePath) : r.FilePath;
                row.Children.Add(new TextBlock { Text = $"{badge}  {rel}", FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
                var b = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = row };
                b.Click += (_, _) => { SetRightPanel("editor"); _editorPanel.OpenReviewDiff(r.FilePath, r.BeforeText, r.AfterText); };
                lst.Children.Add(b);
            }
            ChangesBarHost.Children.Add(new Border
            {
                Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 4),
                Child = new ScrollViewer { MaxHeight = 160, Content = lst }
            });
        }

        var bar = new DockPanel();
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var rev = new Button { Content = "Review", FontSize = 12, Padding = new Thickness(10, 4) };
        rev.Click += (_, _) =>
        {
            SetRightPanel("editor");
            foreach (var r in files) _editorPanel.OpenReviewDiff(r.FilePath, r.BeforeText, r.AfterText);
        };
        var dis = new Button { Content = "Dismiss", FontSize = 11.5, Padding = new Thickness(8, 4), Foreground = CTheme.Muted };
        dis.Click += (_, _) => { _cur.ChangedFiles.Clear(); _changesExpanded = false; RebuildChangesBar(); Storage.SaveSession(_cur); };
        rightBtns.Children.Add(rev);
        rightBtns.Children.Add(dis);
        DockPanel.SetDock(rightBtns, Dock.Right);
        bar.Children.Add(rightBtns);

        var sumContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        sumContent.Children.Add(new TextBlock { Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")} changed", FontSize = 12.5 });
        sumContent.Children.Add(new TextBlock { Text = $"+{add}", Foreground = CTheme.Green, FontFamily = CTheme.Mono, FontSize = 12 });
        sumContent.Children.Add(new TextBlock { Text = $"-{rem}", Foreground = CTheme.Red, FontFamily = CTheme.Mono, FontSize = 12 });
        sumContent.Children.Add(new TextBlock { Text = _changesExpanded ? "▾" : "›", Foreground = CTheme.Muted });
        var sumBtn = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2), Content = sumContent };
        sumBtn.Click += (_, _) => { _changesExpanded = !_changesExpanded; RebuildChangesBar(); };
        bar.Children.Add(sumBtn);

        ChangesBarHost.Children.Add(new Border
        {
            Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5), Child = bar
        });
    }

    // ---- Transcript, Streaming & Tool Cards ----
    void RebuildTranscript()
    {
        Transcript.Children.Clear();
        _toolCards.Clear();
        _currentWorkGroup = null;
        foreach (var m in _cur.Messages)
        {
            if (m.Role == "user") { _currentWorkGroup = null; RenderUser(m); }
            else if (m.Role == "assistant") RenderAssistant(m);
            else if (_toolCards.TryGetValue(m.ToolCallId, out var card))
                card.SetDone(m.Text, m.IsError);
        }
        _currentWorkGroup?.MarkFinished(null);
        _currentWorkGroup = null;
        RebuildEmptyState();
    }

    void ScrollToBottomDeferred() => Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Background);

    void ScrollIfNearBottom()
    {
        var ext = ChatScroll.Extent.Height - ChatScroll.Viewport.Height;
        if (ext <= 0 || (ext - ChatScroll.Offset.Y) <= 120)
            ScrollToBottomDeferred();
    }

    void StartStream()
    {
        RemoveStream();
        _streamTargetSb.Clear();
        _streamShownLen = 0;
        _streamHost = new MdStreamHost(_settings.ChatFontSize, _settings.ExpandThinking);
        Transcript.Children.Add(_streamHost.Root);
    }

    void AdvanceSmoothStream()
    {
        if (_streamHost == null) { _streamTimer.Stop(); return; }
        int targetLen = _streamTargetSb.Length;
        if (_streamShownLen >= targetLen) { _streamTimer.Stop(); return; }
        int step = Math.Max(4, (targetLen - _streamShownLen) / 3);
        _streamShownLen = Math.Min(targetLen, _streamShownLen + step);
        _streamHost.Update(_streamTargetSb.ToString(0, _streamShownLen));
        ScrollIfNearBottom();
    }

    void FlushStreamToEnd()
    {
        _streamTimer.Stop();
        if (_streamHost != null && _streamTargetSb.Length > 0)
        {
            _streamShownLen = _streamTargetSb.Length;
            _streamHost.Update(_streamTargetSb.ToString());
            ScrollIfNearBottom();
        }
    }

    void RemoveStream()
    {
        _streamTimer.Stop();
        if (_streamHost != null)
        {
            Transcript.Children.Remove(_streamHost.Root);
            _streamHost.Clear();
            _streamHost = null;
        }
        _streamTargetSb.Clear();
        _streamShownLen = 0;
    }

    void ShowError(string msg)
    {
        var tb = new TextBox
        {
            Text = msg, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = CTheme.Red, FontSize = 13, Padding = new Thickness(0)
        };
        Transcript.Children.Add(new Border
        {
            Background = CTheme.DiffDel, BorderBrush = CTheme.Red, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Margin = new Thickness(0, 4),
            Child = tb
        });
        ScrollIfNearBottom();
    }

    void AddInfoCard(string title, string body, bool ok = true)
    {
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = ok ? CTheme.Accent : CTheme.Red });
        sp.Children.Add(new SelectableTextBlock { Text = body, FontFamily = CTheme.Mono, FontSize = 12, Foreground = CTheme.Text, TextWrapping = TextWrapping.Wrap });
        Transcript.Children.Add(new Border
        {
            Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8), Margin = new Thickness(0, 4),
            Child = sp
        });
        ScrollIfNearBottom();
    }

    void RenderUser(ChatMsg msg)
    {
        _currentWorkGroup = null;
        var cardStack = new StackPanel { Spacing = 6 };
        if (msg.Attachments is { Count: > 0 })
        {
            var attWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var a in msg.Attachments)
            {
                var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                if (a.IsImage && !string.IsNullOrEmpty(a.Base64Data))
                {
                    try
                    {
                        using var ms = new MemoryStream(Convert.FromBase64String(a.Base64Data));
                        chip.Children.Add(new Image { Source = new Bitmap(ms), Width = 28, Height = 28, Stretch = Stretch.UniformToFill });
                    }
                    catch { }
                }
                chip.Children.Add(new TextBlock { Text = "📎 " + a.Name, FontSize = 12, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center });
                attWrap.Children.Add(new Border { Background = CTheme.EditorBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 3), Margin = new Thickness(0, 0, 4, 4), Child = chip });
            }
            cardStack.Children.Add(attWrap);
        }
        if (!string.IsNullOrEmpty(msg.Text))
            cardStack.Children.Add(new SelectableTextBlock { Text = msg.Text, TextWrapping = TextWrapping.Wrap, FontSize = _settings.ChatFontSize });

        var card = new Border
        {
            Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8), MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Right, Child = cardStack
        };

        var act = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 4 };
        var editB = new Button { Content = Icons.Muted(Icons.Edit, 12), Padding = new Thickness(6, 3), BorderThickness = new Thickness(0) };
        ToolTip.SetTip(editB, "Edit prompt & resend");
        var redoB = new Button { Content = Icons.Muted(Icons.Redo, 12), Padding = new Thickness(6, 3), BorderThickness = new Thickness(0) };
        ToolTip.SetTip(redoB, "Redo from here");
        var copyB = new Button { Content = Icons.Muted(Icons.Copy, 12), Padding = new Thickness(6, 3), BorderThickness = new Thickness(0) };
        ToolTip.SetTip(copyB, "Copy prompt");

        void StartEdit()
        {
            if (_busy) return;
            var tb = new TextBox { Text = msg.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 340 };
            var go = new Button { Content = "Save & Resend", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 4) };
            var cancel = new Button { Content = "Cancel", FontSize = 11.5, Padding = new Thickness(10, 4) };
            async Task Submit() { msg.Text = (tb.Text ?? "").Trim(); await RerunFromUserAsync(msg); }
            go.Click += async (_, _) => await Submit();
            cancel.Click += (_, _) => card.Child = cardStack;
            tb.KeyDown += async (_, ke) =>
            {
                if (ke.Key == Key.Escape) { ke.Handled = true; card.Child = cardStack; }
                else if (ke.Key == Key.Enter && ke.KeyModifiers == KeyModifiers.Control) { ke.Handled = true; await Submit(); }
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { go, cancel } };
            card.Child = new StackPanel { Spacing = 6, Children = { tb, row } };
            Dispatcher.UIThread.Post(() => tb.Focus());
        }

        editB.Click += (_, _) => StartEdit();
        redoB.Click += async (_, _) => { if (!_busy) await RerunFromUserAsync(msg); };
        copyB.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                await cb.SetTextAsync(msg.Text ?? "");
        };
        act.Children.Add(editB); act.Children.Add(redoB); act.Children.Add(copyB);

        var cm = new ContextMenu();
        var mCopy = new MenuItem { Header = "Copy prompt" }; mCopy.Click += (_, _) => copyB.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var mEdit = new MenuItem { Header = "Edit & resend" }; mEdit.Click += (_, _) => StartEdit();
        var mRedo = new MenuItem { Header = "Redo from here" }; mRedo.Click += async (_, _) => { if (!_busy) await RerunFromUserAsync(msg); };
        cm.Items.Add(mCopy); cm.Items.Add(mEdit); cm.Items.Add(mRedo);
        card.ContextMenu = cm;

        Transcript.Children.Add(new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Right, Children = { card, act } });
    }

    void RenderAssistant(ChatMsg m)
    {
        if (!string.IsNullOrWhiteSpace(m.Text))
        {
            var hdr = new DockPanel();
            var act = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var redoB = new Button { Content = Icons.Muted(Icons.Redo, 12), Padding = new Thickness(6, 3), BorderThickness = new Thickness(0) };
            ToolTip.SetTip(redoB, "Regenerate reply");
            var copyB = new Button { Content = Icons.Muted(Icons.Copy, 12), Padding = new Thickness(6, 3), BorderThickness = new Thickness(0) };
            ToolTip.SetTip(copyB, "Copy response");

            redoB.Click += async (_, _) =>
            {
                if (_busy) return;
                int idx = _cur.Messages.IndexOf(m);
                for (int i = idx - 1; i >= 0; i--) if (_cur.Messages[i].Role == "user") { await RerunFromUserAsync(_cur.Messages[i]); break; }
            };
            copyB.Click += async (_, _) =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb)
                {
                    await cb.SetTextAsync(m.Text);
                    copyB.Content = Icons.Accent(Icons.Check, 12);
                    await Task.Delay(1200);
                    copyB.Content = Icons.Muted(Icons.Copy, 12);
                }
            };
            act.Children.Add(redoB); act.Children.Add(copyB);
            DockPanel.SetDock(act, Dock.Right);
            hdr.Children.Add(act);

            var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(Icons.Accent(Icons.Spark, 13));
            brand.Children.Add(new TextBlock
            {
                Text = _settings.ShowModelBadge && !string.IsNullOrEmpty(m.Model) ? $"Cinder · {m.Model}" : "Cinder",
                FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Accent, VerticalAlignment = VerticalAlignment.Center
            });
            hdr.Children.Add(brand);

            var body = new StackPanel { Spacing = 4 };
            MarkdownView.Render(body, m.Text, _settings.ChatFontSize, _settings.ExpandThinking);
            var wrap = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4), Children = { hdr, body } };
            var cm = new ContextMenu();
            var mCopy = new MenuItem { Header = "Copy response" }; mCopy.Click += (_, _) => copyB.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var mRedo = new MenuItem { Header = "Regenerate reply" }; mRedo.Click += (_, _) => redoB.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            cm.Items.Add(mCopy); cm.Items.Add(mRedo);
            wrap.ContextMenu = cm;
            Transcript.Children.Add(wrap);
        }
        foreach (var c in m.Calls) AppendToolCard(c);
    }

    void AppendToolCard(ToolCall c)
    {
        if (_toolCards.ContainsKey(c.Id)) return;
        if (_currentWorkGroup == null)
        {
            _currentWorkGroup = new LinuxWorkGroup();
            Transcript.Children.Add(_currentWorkGroup);
        }
        var card = new LinuxToolCard(c);
        _toolCards[c.Id] = card;
        _currentWorkGroup.AddTool(c, card);
    }

    void FinishToolCard(ToolCall c, ToolResult res)
    {
        if (_toolCards.TryGetValue(c.Id, out var card))
            card.SetDone(res.Output, res.IsError);
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _busy) { e.Handled = true; _cts?.Cancel(); return; }
        var k = e.Key;
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;

        var mods = new List<string>();
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) mods.Add("Ctrl");
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) mods.Add("Shift");
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) mods.Add("Alt");
        if (mods.Count == 0) return;

        if (mods.Count == 1 && mods[0] == "Ctrl" && (k == Key.D1 || k == Key.NumPad1))
        {
            e.Handled = true; SwitchMode("chat", forceNew: false); return;
        }
        if (mods.Count == 1 && mods[0] == "Ctrl" && (k == Key.D2 || k == Key.NumPad2))
        {
            e.Handled = true; SwitchMode("code", forceNew: false); return;
        }

        string keyName = k switch
        {
            Key.OemComma => "OemComma",
            Key.OemTilde => "OemTilde",
            _ => k.ToString()
        };
        mods.Add(keyName);
        var gesture = string.Join("+", mods);

        var hit = _settings.Shortcuts.FirstOrDefault(s =>
            string.Equals(s.Gesture, gesture, StringComparison.OrdinalIgnoreCase) ||
            (keyName == "OemTilde" && string.Equals(s.Gesture, gesture.Replace("OemTilde", "Oem3"), StringComparison.OrdinalIgnoreCase)));
        if (hit == null) return;

        e.Handled = true;
        switch (hit.ActionId)
        {
            case "open_settings": OpenSettingsAt("general"); break;
            case "command_palette": CommandPalette_Click(null, null); break;
            case "new_conversation": if (!_busy) NewSession_Click(null, null); break;
            case "toggle_sidebar": SidebarToggle_Click(null, null); break;
            case "toggle_terminal": ToggleTerminal_Click(null, null); break;
            case "new_terminal": SetTerminalVisible(true); _termPanel.NewTab(); break;
            case "toggle_browser": ToggleBrowser_Click(null, null); break;
            case "new_browser_tab": if (_activeRightMode != "browser") SetRightPanel("browser"); _browserPanel.CreateTab(_settings.Browser.Homepage); break;
            case "toggle_editor": ToggleEditor_Click(null, null); break;
            case "save_file": _editorPanel?.SaveActive(); break;
            case "search_files": if (_activeRightMode != "editor") SetRightPanel("editor"); _editorPanel.FocusSearch(); break;
            case "switch_model": ModelChip_Click(null, null); break;
            case "switch_provider": OpenSettingsAt("providers"); break;
            case "toggle_git": ToggleGit_Click(null, null); break;
            case "next_panel":
                if (IsTerminalVisible()) _termPanel.FocusInput();
                else InputBox.Focus();
                break;
        }
    }

    void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            TryPasteClipboardAttachmentAsync();
            return;
        }
        if (e.Key == Key.Enter)
        {
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            bool send = _settings.SendOnEnter ? !shift : ctrl;
            if (send)
            {
                e.Handled = true;
                if (!_busy) Send_Click(null, null);
            }
        }
    }

    async Task RerunFromUserAsync(ChatMsg u)
    {
        int i = _cur.Messages.IndexOf(u);
        if (i < 0) return;
        if (i + 1 < _cur.Messages.Count) _cur.Messages.RemoveRange(i + 1, _cur.Messages.Count - (i + 1));
        RebuildTranscript();
        await RunTurnAsync();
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
                if (didCompact) { Storage.SaveSession(_cur); UpdateUsageRing(); }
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
                if (string.IsNullOrWhiteSpace(rest)) { OpenSettingsAt("addons"); return (true, ""); }
                AddInfoCard("Installing Addon…", $"Installing `{rest}`…");
                var (ok, msg, _) = await Addons.AddonManager.InstallAsync(_settings, rest);
                if (ok) Storage.SaveSettings(_settings);
                AddInfoCard(ok ? "Addon Installed" : "Install Failed", msg, ok);
                return (true, "");

            case "remove":
            case "uninstall":
                var rmTarget = _settings.Addons.FirstOrDefault(a => string.Equals(a.Name, rest, StringComparison.OrdinalIgnoreCase));
                if (rmTarget == null) { AddInfoCard("Remove Addon", $"Addon '{rest}' not found.", false); return (true, ""); }
                Addons.AddonManager.Remove(_settings, rmTarget);
                Storage.SaveSettings(_settings);
                await McpManager.SyncServersAsync(_settings);
                AddInfoCard("Addon Removed", $"Removed '{rmTarget.Name}'.");
                return (true, "");
        }

        if (cmdLower.StartsWith("skill:", StringComparison.Ordinal))
        {
            var sk = Addons.AddonManager.FindSkill(_settings, _cur.Folder, cmd[6..]);
            if (sk == null) { AddInfoCard("Skill Not Found", $"No skill matching '{cmd[6..]}'. Type /skills to see loaded skills.", false); return (true, ""); }
            var body = $"[Using skill '{sk.Name}' from {sk.FilePath}]\n\n{sk.RawContent}";
            if (!string.IsNullOrWhiteSpace(rest)) body += $"\n\nTask:\n{rest}";
            return (false, body);
        }

        var pt = Addons.AddonManager.FindPrompt(_settings, _cur.Folder, cmd);
        if (pt != null) return (false, Addons.AddonManager.ExpandPrompt(pt, rest));

        return (false, input);
    }

    async void Send_Click(object s, RoutedEventArgs e)
    {
        if (_busy) { _cts?.Cancel(); return; }
        var text = (InputBox.Text ?? "").Trim();
        if (text.Length == 0 && _pendingAttachments.Count == 0) return;

        var (handled, rewritten) = await TryHandleSlashCommandAsync(text);
        if (handled) { InputBox.Text = ""; return; }
        text = rewritten;

        if (!_settings.Active().Configured)
        {
            OpenSettingsAt("providers");
            return;
        }

        if (!IsChatMode && string.IsNullOrEmpty(_cur.Folder))
        {
            var baseDir = !string.IsNullOrWhiteSpace(_settings.DefaultProjectDir)
                ? _settings.DefaultProjectDir
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "CinderProjects");
            _cur.Folder = System.IO.Path.Combine(baseDir, "scratch-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            _cur.FolderAutoCreated = true;
            Directory.CreateDirectory(_cur.Folder);
        }

        if (!IsChatMode && _settings.Git.AutoCheckpoints && !string.IsNullOrWhiteSpace(_cur.Folder) && GitService.IsRepo(_cur.Folder))
        {
            try { await GitService.RunGitAsync(_cur.Folder, $"stash push -u -m \"cinder-auto-{DateTime.Now:HHmmss}\""); }
            catch { }
        }

        var atts = new List<AttachmentItem>(_pendingAttachments);
        _pendingAttachments.Clear();
        RebuildAttachments();

        if (_cur.Messages.Count == 0)
        {
            _cur.Title = text.Length > 42 ? text[..42] + "…" : (atts.Count > 0 ? atts[0].Name : "New");
            _sessions.Insert(0, _cur);
        }
        var u = new ChatMsg { Role = "user", Text = text, Attachments = atts };
        _cur.Messages.Add(u);
        _cur.Updated = DateTime.Now;
        RenderUser(u);
        InputBox.Text = "";
        RefreshAll();
        ScrollToBottomDeferred();
        await RunTurnAsync();
    }

    async Task RunTurnAsync()
    {
        _busy = true;
        _turnStartUtc = DateTime.UtcNow;
        _baseStatusText = "Thinking…";
        UpdateSendButtonVisual();
        _statusTimer.Start();
        UpdateStatusLabel();
        _cts = new CancellationTokenSource();
        try { await _agent.RunAsync(_settings, _cur, _cts.Token); }
        catch (OperationCanceledException) { ShowError("Generation stopped."); }
        catch (Exception ex) { ShowError("Error: " + ex.Message); }
        finally
        {
            RemoveStream();
            var elapsedSec = Math.Max(1, (int)(DateTime.UtcNow - _turnStartUtc).TotalSeconds);
            _currentWorkGroup?.MarkFinished(elapsedSec);
            _currentWorkGroup = null;
            _busy = false;
            _statusTimer.Stop();
            UpdateSendButtonVisual();
            StatusText.IsVisible = false;
            _cur.Updated = DateTime.Now;
            Storage.SaveSession(_cur);
            Storage.SaveSettings(_settings);
            RefreshAll();
        }
    }

    static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false }); }
        catch { }
    }
}

internal sealed class LinuxWorkGroup : Border
{
    readonly TextBlock _titleText = new() { Text = "Working… 0s", FontSize = 12.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _outerArrow = new() { Text = "▾", FontSize = 11, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _summaryText = new() { Text = "Working", FontSize = 12.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _innerArrow = new() { Text = "▾", FontSize = 11, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _rowsHost = new() { Spacing = 2, Margin = new Thickness(12, 4, 0, 0), IsVisible = true };
    readonly StackPanel _innerBody = new() { Spacing = 4, Margin = new Thickness(12, 4, 0, 0), IsVisible = true };
    readonly HashSet<string> _categories = new();
    bool _outerOpen = true;
    bool _innerOpen = true;

    public LinuxWorkGroup()
    {
        Margin = new Thickness(0, 2, 0, 6);
        Padding = new Thickness(4, 2);

        var outerHdr = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Cursor = new Cursor(StandardCursorType.Hand),
            Children = { _titleText, _outerArrow }
        };
        outerHdr.PointerPressed += (_, _) =>
        {
            _outerOpen = !_outerOpen;
            _innerBody.IsVisible = _outerOpen;
            _outerArrow.Text = _outerOpen ? "▾" : "▸";
        };

        var innerHdr = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Cursor = new Cursor(StandardCursorType.Hand),
            Children = { _summaryText, _innerArrow }
        };
        innerHdr.PointerPressed += (_, _) =>
        {
            _innerOpen = !_innerOpen;
            _rowsHost.IsVisible = _innerOpen;
            _innerArrow.Text = _innerOpen ? "▾" : "▸";
        };

        _innerBody.Children.Add(innerHdr);
        _innerBody.Children.Add(_rowsHost);
        Child = new StackPanel { Spacing = 2, Children = { outerHdr, _innerBody } };
    }

    public void SetElapsed(int seconds)
    {
        _titleText.Text = $"Working… {seconds}s";
    }

    public void MarkFinished(int? seconds)
    {
        _titleText.Text = seconds.HasValue ? $"Worked for {seconds.Value}s" : "Worked";
    }

    public void AddTool(ToolCall c, LinuxToolCard card)
    {
        var cat = c.Name switch
        {
            "read_file" or "list_dir" or "search_files" => "Explored",
            "run_command" => "ran commands",
            "edit_file" or "write_file" or "delete_file" => "edited files",
            "browser_navigate" or "browser_inspect" or "browser_click" or "browser_type" or "browser_screenshot" => "used browser",
            _ => "ran tools"
        };
        _categories.Add(cat);
        _summaryText.Text = string.Join(", ", _categories);
        _rowsHost.Children.Add(card);
    }
}

internal sealed class LinuxToolCard : Border
{
    readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _body = new() { Spacing = 6, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
    readonly StackPanel _approvalHost = new() { Spacing = 6, IsVisible = false };
    readonly TextBox _outputBox = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        FontFamily = CTheme.Mono, FontSize = 11.5, MaxHeight = 260,
        BorderThickness = new Thickness(0), Padding = new Thickness(6)
    };
    readonly TextBlock _arrow = new() { Text = "▸", FontSize = 11, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
    bool _open;

    static string DisplayName(string tool) => tool switch
    {
        "read_file" => "Read file",
        "write_file" => "Write file",
        "edit_file" => "Edit file",
        "delete_file" => "Delete file",
        "list_dir" => "List directory",
        "search_files" => "Search files",
        "run_command" => "Run command",
        "browser_navigate" => "Browser navigate",
        "browser_inspect" => "Browser inspect",
        "browser_click" => "Browser click",
        "browser_type" => "Browser type",
        "browser_screenshot" => "Browser screenshot",
        "play_music" => "Play music",
        "music_control" => "Music control",
        _ => tool
    };

    public LinuxToolCard(ToolCall c)
    {
        CTheme.Bind(this, Border.BackgroundProperty, "Card");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(10, 6);

        _dot.Fill = CTheme.Accent;
        CTheme.Bind(_outputBox, TextBox.BackgroundProperty, "EditorBg");
        CTheme.Bind(_outputBox, TextBox.ForegroundProperty, "Muted");

        var hdr = new DockPanel { Cursor = new Cursor(StandardCursorType.Hand) };
        DockPanel.SetDock(_arrow, Dock.Right);
        hdr.Children.Add(_arrow);

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(_dot);
        left.Children.Add(new TextBlock { Text = DisplayName(c.Name), FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        left.Children.Add(new TextBlock { Text = ToolRunner.Summarize(c.Name, c.ArgsJson), FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420, VerticalAlignment = VerticalAlignment.Center });
        AppendDiffCounts(left, c);
        hdr.Children.Add(left);
        hdr.PointerPressed += (_, _) => { _open = !_open; _body.IsVisible = _open; _arrow.Text = _open ? "▾" : "▸"; };

        var argsView = BuildArgsView(c);
        if (argsView != null) _body.Children.Add(argsView);
        _body.Children.Add(_outputBox);

        Child = new StackPanel { Children = { hdr, _approvalHost, _body } };
    }

    static void AppendDiffCounts(StackPanel row, ToolCall c)
    {
        if (string.IsNullOrWhiteSpace(c.ArgsJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(c.ArgsJson);
            var root = doc.RootElement;
            if (c.Name == "edit_file" && root.TryGetProperty("old_text", out var oldEl) && root.TryGetProperty("new_text", out var newEl))
            {
                int del = (oldEl.GetString() ?? "").Split('\n').Length;
                int add = (newEl.GetString() ?? "").Split('\n').Length;
                row.Children.Add(new TextBlock { Text = $"+{add}", FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Green, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = $"-{del}", FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Red, VerticalAlignment = VerticalAlignment.Center });
            }
            else if (c.Name == "write_file" && root.TryGetProperty("content", out var contEl))
            {
                int add = (contEl.GetString() ?? "").Split('\n').Length;
                row.Children.Add(new TextBlock { Text = $"+{add}", FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Green, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = "-0", FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Red, VerticalAlignment = VerticalAlignment.Center });
            }
        }
        catch { }
    }

    static Control BuildArgsView(ToolCall c)
    {
        if (string.IsNullOrWhiteSpace(c.ArgsJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(c.ArgsJson);
            var root = doc.RootElement;
            if (c.Name == "run_command" && root.TryGetProperty("command", out var cmdEl))
                return new SelectableTextBlock { Text = "$ " + cmdEl.GetString(), FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Accent, TextWrapping = TextWrapping.Wrap };
            if (c.Name == "edit_file" && root.TryGetProperty("old_text", out var oldEl) && root.TryGetProperty("new_text", out var newEl))
            {
                var sp = new StackPanel { Spacing = 1 };
                foreach (var l in (oldEl.GetString() ?? "").Split('\n').Take(40))
                    sp.Children.Add(new Border { Background = CTheme.DiffDel, Padding = new Thickness(4, 1), Child = new SelectableTextBlock { Text = "- " + l, FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Red } });
                foreach (var l in (newEl.GetString() ?? "").Split('\n').Take(40))
                    sp.Children.Add(new Border { Background = CTheme.DiffAdd, Padding = new Thickness(4, 1), Child = new SelectableTextBlock { Text = "+ " + l, FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Green } });
                return new ScrollViewer { MaxHeight = 160, Content = sp };
            }
            if (c.Name == "write_file" && root.TryGetProperty("content", out var contEl))
            {
                var sp = new StackPanel { Spacing = 1 };
                foreach (var l in (contEl.GetString() ?? "").Split('\n').Take(40))
                    sp.Children.Add(new Border { Background = CTheme.DiffAdd, Padding = new Thickness(4, 1), Child = new SelectableTextBlock { Text = "+ " + l, FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Green } });
                return new ScrollViewer { MaxHeight = 160, Content = sp };
            }
        }
        catch { }
        return null;
    }

    public void ShowApproval(bool outside, bool isEdit, bool isCmd, Action<ApprovalResult> reply)
    {
        _approvalHost.Children.Clear();
        _approvalHost.IsVisible = true;
        _open = true; _body.IsVisible = true; _arrow.Text = "▾";
        var msg = outside ? "⚠ Path is outside the current workspace. Allow this action?" : "Allow this tool call to proceed?";
        _approvalHost.Children.Add(new TextBlock { Text = msg, FontSize = 12, Foreground = outside ? CTheme.Red : CTheme.Accent, Margin = new Thickness(0, 6, 0, 0) });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Done(ApprovalResult r) { _approvalHost.IsVisible = false; reply(r); }
        var allow = new Button { Content = "Allow", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 4) };
        allow.Click += (_, _) => Done(ApprovalResult.Allow);
        row.Children.Add(allow);
        if (!outside && (isEdit || isCmd))
        {
            var always = new Button { Content = isEdit ? "Auto-accept edits" : "Always allow commands", FontSize = 11.5, Padding = new Thickness(10, 4) };
            always.Click += (_, _) => Done(ApprovalResult.AllowAlways);
            row.Children.Add(always);
        }
        var deny = new Button { Content = "Deny", FontSize = 11.5, Padding = new Thickness(10, 4) };
        deny.Click += (_, _) => Done(ApprovalResult.Deny);
        row.Children.Add(deny);
        _approvalHost.Children.Add(row);
    }

    public void SetDone(string output, bool isError)
    {
        _dot.Fill = isError ? CTheme.Red : CTheme.Green;
        var text = output ?? "";
        _outputBox.Text = text.Length > 6000 ? text[..6000] + "\n… (truncated)" : text;
        _outputBox.Foreground = isError ? CTheme.Red : CTheme.Muted;
    }
}
