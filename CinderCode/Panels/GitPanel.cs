using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using AgentCode.Llm;

namespace AgentCode.Panels;

public class GitPanel : Border
{
    readonly AppSettings _settings;
    readonly Func<string> _getWorkspace;
    readonly TextBlock _branchLabel = new() { FontSize = 13, FontWeight = FontWeights.SemiBold };
    readonly ListBox _changesList = new() { MaxHeight = 200 };
    readonly RichTextBox _diffBox = new() { IsReadOnly = true, BorderThickness = new Thickness(0), FontFamily = Theme.Mono, FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBox _commitBox = new() { AcceptsReturn = true, Height = 56, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
    readonly TextBlock _statusLabel = new() { FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) };
    List<GitFileChange> _changes = new();

    public event Action BranchChanged;
    public event Action CloseRequested;

    public GitPanel(AppSettings settings, Func<string> getWorkspace)
    {
        _settings = settings;
        _getWorkspace = getWorkspace;

        SetResourceReference(BackgroundProperty, "SideBg");
        SetResourceReference(BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // header
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // changes
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // diff
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // commit controls

        // Header
        var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        btns.Children.Add(SmallBtn("Refresh", () => _ = RefreshAsync()));
        btns.Children.Add(SmallBtn("Checkpoint", () => _ = CheckpointAsync()));
        btns.Children.Add(SmallBtn("New Branch", () => _ = CreateBranchAsync()));
        btns.Children.Add(SmallBtn("✕", () => CloseRequested?.Invoke()));
        DockPanel.SetDock(btns, Dock.Right);
        hdr.Children.Add(btns);
        hdr.Children.Add(_branchLabel);
        Grid.SetRow(hdr, 0);
        root.Children.Add(hdr);

        // Changes list
        _changesList.SetResourceReference(BackgroundProperty, "Card");
        _changesList.SelectionChanged += (_, _) => _ = ShowDiffForSelectedAsync();
        Grid.SetRow(_changesList, 1);
        root.Children.Add(_changesList);

        // Diff viewer
        _diffBox.SetResourceReference(BackgroundProperty, "EditorBg");
        var diffBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 8, 0, 8), Child = _diffBox };
        diffBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(diffBorder, 2);
        root.Children.Add(diffBorder);

        // Commit box + buttons
        var commitPanel = new StackPanel();
        commitPanel.Children.Add(_commitBox);
        var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var commitBtn = new Button { Content = "Commit staged / all", Padding = new Thickness(12, 5, 12, 5), FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
        if (Application.Current?.TryFindResource("PrimaryButton") is Style ps) commitBtn.Style = ps;
        commitBtn.Click += (_, _) => _ = CommitAsync();
        actRow.Children.Add(commitBtn);
        actRow.Children.Add(SmallBtn("AI Summary", () => _ = SummarizeDiffAsync()));
        commitPanel.Children.Add(actRow);
        _statusLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        commitPanel.Children.Add(_statusLabel);
        Grid.SetRow(commitPanel, 3);
        root.Children.Add(commitPanel);

        Child = root;
    }

    static Button SmallBtn(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 4, 8, 4), FontSize = 11.5, Margin = new Thickness(4, 0, 0, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    public async Task RefreshAsync()
    {
        var dir = _getWorkspace();
        if (!GitService.IsRepo(dir))
        {
            _branchLabel.Text = "Not a Git repository";
            _changesList.ItemsSource = null;
            _diffBox.Document = new FlowDocument();
            return;
        }
        var branch = await GitService.GetBranchAsync(dir);
        _branchLabel.Text = $"⎇ {branch}";
        _changes = await GitService.GetStatusAsync(dir);
        _changesList.ItemsSource = _changes.Select(c => $"{c.Status,-3} {c.Path}").ToList();
        _statusLabel.Text = _changes.Count == 0 ? "Working tree clean" : $"{_changes.Count} changed file(s)";
        BranchChanged?.Invoke();
    }

    async Task ShowDiffForSelectedAsync()
    {
        var dir = _getWorkspace();
        int idx = _changesList.SelectedIndex;
        string file = idx >= 0 && idx < _changes.Count ? _changes[idx].Path : "";
        var (_, diff) = await GitService.GetDiffAsync(dir, file);
        var doc = new FlowDocument { PagePadding = new Thickness(6), FontFamily = Theme.Mono, FontSize = 11.5 };
        foreach (var line in (string.IsNullOrWhiteSpace(diff) ? "(no unstaged diff)" : diff).Replace("\r\n", "\n").Split('\n'))
        {
            var p = new Paragraph(new Run(line)) { Margin = new Thickness(0) };
            if (line.StartsWith('+') && !line.StartsWith("+++")) { p.Background = Theme.DiffAdd; p.Foreground = Theme.Text; }
            else if (line.StartsWith('-') && !line.StartsWith("---")) { p.Background = Theme.DiffDel; p.Foreground = Theme.Text; }
            else if (line.StartsWith("@@")) p.Foreground = Theme.Accent;
            else p.Foreground = Theme.Muted;
            doc.Blocks.Add(p);
        }
        _diffBox.Document = doc;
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
        var name = _commitBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Contains(' '))
        {
            _statusLabel.Text = "Type a branch name (no spaces) in the box above first.";
            return;
        }
        var (_, outp) = await GitService.RunGitAsync(dir, $"checkout -b \"{name}\"");
        _commitBox.Clear();
        _statusLabel.Text = outp;
        await RefreshAsync();
    }

    async Task CommitAsync()
    {
        var dir = _getWorkspace();
        if (!GitService.IsRepo(dir)) return;
        var msg = _commitBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(msg)) { _statusLabel.Text = "Enter a commit message."; return; }

        var sensitive = GitService.FindSensitiveMatches(_changes.Select(c => c.Path), _settings.Git.ExcludedSensitiveFiles);
        if (sensitive.Count > 0)
        {
            var r = MessageBox.Show($"Sensitive file(s) detected:\n{string.Join("\n", sensitive)}\n\nProceed anyway?", "Sensitive Files", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
        }
        if (_settings.Git.ConfirmCommits)
        {
            var r = MessageBox.Show($"Stage all changes and commit with message:\n\"{msg}\"?", "Confirm Commit", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        await GitService.RunGitAsync(dir, "add -A");
        var (_, outp) = await GitService.RunGitAsync(dir, $"commit -m \"{msg.Replace("\"", "\\\"")}\"");
        _commitBox.Clear();
        _statusLabel.Text = outp;
        await RefreshAsync();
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
            var res = await client.CompleteAsync("Write a concise 1-line git commit message for this diff.", new List<ChatMsg> { new() { Role = "user", Text = capped } }, new List<ToolDef>(), cts.Token, "low");
            _commitBox.Text = res.Text.Trim().Trim('"');
            _statusLabel.Text = "Summary ready.";
        }
        catch (Exception ex) { _statusLabel.Text = "Summary failed: " + ex.Message; }
    }
}
