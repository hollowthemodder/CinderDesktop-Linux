using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentCode.Panels;

public sealed class LinuxGitPanel : Border
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly TextBlock _branchLabel = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly ListBox _changesList = new() { MaxHeight = 180 };
    readonly StackPanel _diffStack = new() { Spacing = 1 };
    readonly TextBox _commitBox = new() { AcceptsReturn = true, Height = 56, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Watermark = "Commit message…" };
    readonly TextBlock _statusLabel = new() { FontSize = 11.5, Foreground = CTheme.Muted, Margin = new Thickness(0, 4, 0, 0) };
    List<GitFileChange> _changes = new();

    public event Action BranchChanged;
    public event Action CloseRequested;

    public LinuxGitPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;

        CTheme.Bind(this, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(10) };

        var hdr = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        btns.Children.Add(SmallBtn("Refresh", () => _ = RefreshAsync()));
        btns.Children.Add(SmallBtn("Checkpoint", () => _ = CheckpointAsync()));
        btns.Children.Add(SmallBtn("New Branch", () => _ = CreateBranchAsync()));
        btns.Children.Add(SmallBtn("✕", () => CloseRequested?.Invoke()));
        DockPanel.SetDock(btns, Dock.Right);
        hdr.Children.Add(btns);
        hdr.Children.Add(_branchLabel);
        Grid.SetRow(hdr, 0); root.Children.Add(hdr);

        CTheme.Bind(_changesList, ListBox.BackgroundProperty, "Card");
        _changesList.SelectionChanged += (_, _) => _ = ShowDiffForSelectedAsync();
        Grid.SetRow(_changesList, 1); root.Children.Add(_changesList);

        var diffBorder = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(6),
            Child = new ScrollViewer { Content = _diffStack }
        };
        CTheme.Bind(diffBorder, Border.BackgroundProperty, "EditorBg");
        CTheme.Bind(diffBorder, Border.BorderBrushProperty, "Border");
        Grid.SetRow(diffBorder, 2); root.Children.Add(diffBorder);

        var commitPanel = new StackPanel { Spacing = 6 };
        commitPanel.Children.Add(_commitBox);
        var actRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var commitBtn = new Button { Content = "Commit staged / all", Classes = { "primary" }, FontSize = 12, Padding = new Thickness(12, 5) };
        commitBtn.Click += (_, _) => _ = CommitAsync();
        var aiBtn = SmallBtn("AI Summary", () => _ = SummarizeDiffAsync());
        actRow.Children.Add(commitBtn);
        actRow.Children.Add(aiBtn);
        commitPanel.Children.Add(actRow);
        commitPanel.Children.Add(_statusLabel);
        Grid.SetRow(commitPanel, 3); root.Children.Add(commitPanel);

        Child = root;
    }

    static Button SmallBtn(string text, Action click)
    {
        var b = new Button { Content = text, FontSize = 11.5, Padding = new Thickness(8, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    public async Task RefreshAsync()
    {
        var dir = _getWorkspace();
        if (string.IsNullOrWhiteSpace(dir) || !GitService.IsRepo(dir))
        {
            _branchLabel.Text = "Not a Git repository";
            _changesList.ItemsSource = null;
            _diffStack.Children.Clear();
            return;
        }
        var branch = await GitService.GetBranchAsync(dir);
        _branchLabel.Text = $"⎇ {branch}";
        _changes = await GitService.GetStatusAsync(dir);
        _changesList.ItemsSource = _changes.Select(c => $"{c.Status}  {c.Path}").ToList();
        _statusLabel.Text = $"{_changes.Count} changed file(s)";
        if (_changes.Count > 0) _changesList.SelectedIndex = 0;
        else _diffStack.Children.Clear();
        BranchChanged?.Invoke();
    }

    async Task ShowDiffForSelectedAsync()
    {
        _diffStack.Children.Clear();
        int idx = _changesList.SelectedIndex;
        if (idx < 0 || idx >= _changes.Count) return;
        var (_, diff) = await GitService.GetDiffAsync(_getWorkspace(), _changes[idx].Path);
        if (string.IsNullOrWhiteSpace(diff))
        {
            _diffStack.Children.Add(new TextBlock { Text = "(binary or untracked file with no unified diff)", Foreground = CTheme.Muted, FontSize = 12 });
            return;
        }
        foreach (var line in diff.Split('\n').Take(400))
        {
            IBrush fg = CTheme.Text;
            IBrush bg = Brushes.Transparent;
            if (line.StartsWith("+") && !line.StartsWith("+++")) { fg = CTheme.Green; bg = CTheme.DiffAdd; }
            else if (line.StartsWith("-") && !line.StartsWith("---")) { fg = CTheme.Red; bg = CTheme.DiffDel; }
            else if (line.StartsWith("@@")) fg = CTheme.Accent;
            _diffStack.Children.Add(new Border
            {
                Background = bg, Padding = new Thickness(4, 1),
                Child = new SelectableTextBlock { Text = line.TrimEnd('\r'), FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = fg }
            });
        }
    }

    async Task CheckpointAsync()
    {
        var dir = _getWorkspace();
        if (!GitService.IsRepo(dir)) return;
        var (_, outp) = await GitService.RunGitAsync(dir, $"stash push -u -m \"cinder-checkpoint-{DateTime.Now:HHmmss}\"");
        _statusLabel.Text = outp;
        await RefreshAsync();
    }

    async Task CreateBranchAsync()
    {
        var dir = _getWorkspace();
        if (!GitService.IsRepo(dir)) return;
        var name = (_commitBox.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Contains(' '))
        {
            _statusLabel.Text = "Type a branch name (no spaces) in the box above first.";
            return;
        }
        var (_, outp) = await GitService.RunGitAsync(dir, $"checkout -b \"{name}\"");
        _commitBox.Text = "";
        _statusLabel.Text = outp;
        await RefreshAsync();
    }

    async Task CommitAsync()
    {
        var dir = _getWorkspace();
        if (!GitService.IsRepo(dir)) return;
        var msg = (_commitBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(msg)) { _statusLabel.Text = "Enter a commit message first."; return; }

        var owner = TopLevel.GetTopLevel(this) as Window;
        var sensitive = GitService.FindSensitiveMatches(_changes.Select(c => c.Path), _settings.Git.ExcludedSensitiveFiles);
        if (sensitive.Count > 0)
        {
            if (!await PopUi.ConfirmAsync(owner, "Sensitive Files", $"Sensitive file(s) detected:\n{string.Join("\n", sensitive)}\n\nProceed anyway?"))
                return;
        }
        if (_settings.Git.ConfirmCommits)
        {
            if (!await PopUi.ConfirmAsync(owner, "Confirm Commit", $"Stage all changes and commit with message:\n\"{msg}\"?"))
                return;
        }

        await GitService.RunGitAsync(dir, "add -A");
        var (code, detail) = await GitService.RunGitAsync(dir, $"commit -m \"{msg.Replace("\"", "\\\"")}\"");
        _statusLabel.Text = detail;
        if (code == 0) { _commitBox.Text = ""; await RefreshAsync(); }
    }

    async Task SummarizeDiffAsync()
    {
        var dir = _getWorkspace();
        var (_, diff) = await GitService.GetDiffAsync(dir);
        if (string.IsNullOrWhiteSpace(diff)) { _statusLabel.Text = "No diff to summarize."; return; }
        var p = _settings.Active();
        if (!p.Configured) { _statusLabel.Text = "Configure a provider first."; return; }
        _statusLabel.Text = "Generating commit summary…";
        try
        {
            var client = Agent.CreateClient(p);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var capped = diff.Length > 8000 ? diff[..8000] : diff;
            var res = await client.CompleteAsync("Write a concise 1-line git commit message for this diff.", new List<AgentCode.Llm.ChatMsg> { new() { Role = "user", Text = capped } }, new List<AgentCode.Llm.ToolDef>(), cts.Token, "low");
            _commitBox.Text = (res.Text ?? "").Trim().Trim('"');
            _statusLabel.Text = "Summary ready.";
        }
        catch (Exception ex) { _statusLabel.Text = "Summary failed: " + ex.Message; }
    }
}
