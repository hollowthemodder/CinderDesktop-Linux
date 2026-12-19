using AgentCode.Addons;
using AgentCode.Llm;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentCode;

public sealed class SettingsDialog : Window
{
    readonly AppSettings _work;
    readonly ListBox _provList = new();
    readonly TextBox _urlBox = new();
    readonly TextBox _modelBox = new();
    readonly TextBox _keyBox = new() { PasswordChar = '•' };
    readonly CheckBox _needsKeyBox = new() { Content = "Requires API key" };
    readonly TextBlock _statusText = new() { FontSize = 12, Foreground = Brush.Parse("#8F8F8F"), TextWrapping = TextWrapping.Wrap };
    readonly TextBox _addonSrcBox = new() { Watermark = "owner/repo (e.g. DietrichGebert/ponytail), npm:pkg, URL, or folder" };
    readonly StackPanel _addonList = new() { Spacing = 6 };
    readonly TextBox _profileNameBox = new();
    readonly TextBox _defFolderBox = new();
    bool _loading;
    public bool Saved { get; private set; }
    public AppSettings Result => _work;

    public SettingsDialog(AppSettings current)
    {
        _work = current.Clone();
        Title = "Cinder Code Settings";
        Width = 820;
        Height = 560;
        Background = Brush.Parse("#191919");
        Foreground = Brush.Parse("#E6E6E6");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var tabs = new TabControl();

        // Tab 1: Providers & Local LLMs
        var provGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,16,*"), Margin = new Thickness(12) };
        _provList.Background = Brush.Parse("#1E1E1E");
        foreach (var p in _work.Providers) _provList.Items.Add(p);
        Grid.SetColumn(_provList, 0);
        provGrid.Children.Add(_provList);

        var detail = new StackPanel { Spacing = 10 };
        detail.Children.Add(new TextBlock { Text = "Base URL", FontSize = 12, Foreground = Brush.Parse("#8F8F8F") });
        detail.Children.Add(_urlBox);
        detail.Children.Add(new TextBlock { Text = "Active Model ID", FontSize = 12, Foreground = Brush.Parse("#8F8F8F") });
        detail.Children.Add(_modelBox);
        detail.Children.Add(new TextBlock { Text = "API Key (encrypted on disk)", FontSize = 12, Foreground = Brush.Parse("#8F8F8F") });
        detail.Children.Add(_keyBox);
        detail.Children.Add(_needsKeyBox);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var setActiveBtn = new Button { Content = "Set Active Provider", Classes = { "primary" } };
        var scanLocalBtn = new Button { Content = "Detect Local Models" };
        var testBtn = new Button { Content = "Test Connection" };
        btnRow.Children.Add(setActiveBtn);
        btnRow.Children.Add(scanLocalBtn);
        btnRow.Children.Add(testBtn);
        detail.Children.Add(btnRow);
        detail.Children.Add(_statusText);

        Grid.SetColumn(detail, 2);
        provGrid.Children.Add(detail);

        ProviderProfile Sel() => _provList.SelectedItem as ProviderProfile;
        void LoadProv()
        {
            var p = Sel();
            if (p == null) return;
            _loading = true;
            _urlBox.Text = p.BaseUrl;
            _modelBox.Text = p.Model;
            _keyBox.Text = p.ApiKey;
            _needsKeyBox.IsChecked = p.NeedsKey;
            _statusText.Text = _work.ActiveProvider == p.Name ? $"Active provider · {p.Models.Count} models" : $"{p.Models.Count} models";
            _loading = false;
        }
        void SaveProv()
        {
            if (_loading) return;
            var p = Sel();
            if (p == null) return;
            p.BaseUrl = (_urlBox.Text ?? "").Trim();
            p.Model = (_modelBox.Text ?? "").Trim();
            p.ApiKey = (_keyBox.Text ?? "").Trim();
            p.NeedsKey = _needsKeyBox.IsChecked == true;
            p.NormalizeModels();
        }
        _provList.SelectionChanged += (_, _) => LoadProv();
        _urlBox.TextChanged += (_, _) => SaveProv();
        _modelBox.TextChanged += (_, _) => SaveProv();
        _keyBox.TextChanged += (_, _) => SaveProv();
        _needsKeyBox.IsCheckedChanged += (_, _) => SaveProv();
        _provList.SelectedItem = _work.Providers.FirstOrDefault(p => p.Name == _work.ActiveProvider) ?? _work.Providers.FirstOrDefault();

        setActiveBtn.Click += (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            _work.ActiveProvider = p.Name;
            _statusText.Text = $"Switched active provider to {p.Name} ({p.Model}).";
        };
        scanLocalBtn.Click += async (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            _statusText.Text = "Probing local runtime…";
            var (ok, models, detailTxt) = await ModelLimits.ProbeLocalAsync(p, CancellationToken.None);
            if (ok && models.Count > 0)
            {
                foreach (var m in models) if (!p.Models.Contains(m, StringComparer.OrdinalIgnoreCase)) p.Models.Add(m);
                if (string.IsNullOrWhiteSpace(p.Model) || p.Model == "local-model") p.Model = models[0];
                p.NormalizeModels();
                _modelBox.Text = p.Model;
            }
            _statusText.Text = detailTxt;
        };
        testBtn.Click += async (_, _) =>
        {
            var p = Sel(); if (p == null) return;
            _statusText.Text = "Testing…";
            try
            {
                var client = Agent.CreateClient(p);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var r = await client.CompleteAsync("Reply with OK.", new List<ChatMsg> { new() { Role = "user", Text = "ping" } }, new List<ToolDef>(), cts.Token);
                _statusText.Text = $"Connected ✓ {r.Text.Trim()}";
            }
            catch (Exception ex) { _statusText.Text = "Failed: " + ex.Message; }
        };

        tabs.Items.Add(new TabItem { Header = "Providers & Models", Content = provGrid });

        // Tab 2: Addons & Skills (Ponytail etc.)
        var addonRoot = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(_addonSrcBox, 0);
        var instBtn = new Button { Content = "Install Addon", Classes = { "primary" } };
        Grid.SetColumn(instBtn, 2);
        addRow.Children.Add(_addonSrcBox);
        addRow.Children.Add(instBtn);

        var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var pBtn = new Button { Content = "Preset: Ponytail" };
        pBtn.Click += (_, _) => _addonSrcBox.Text = "DietrichGebert/ponytail";
        var rBtn = new Button { Content = "Preset: REA" };
        rBtn.Click += (_, _) => _addonSrcBox.Text = "npm:rea-agents";
        presetRow.Children.Add(pBtn); presetRow.Children.Add(rBtn);

        var addonStatus = new TextBlock { FontSize = 12, Foreground = Brush.Parse("#8F8F8F"), TextWrapping = TextWrapping.Wrap };
        void RefreshAddons()
        {
            _addonList.Children.Clear();
            foreach (var a in _work.Addons)
            {
                var ad = a;
                var row = new DockPanel();
                var rm = new Button { Content = "Remove", FontSize = 11.5, Padding = new Thickness(8, 3) };
                rm.Click += async (_, _) => { AddonManager.Remove(_work, ad); await McpManager.SyncServersAsync(_work); RefreshAddons(); };
                DockPanel.SetDock(rm, Dock.Right);
                row.Children.Add(rm);
                row.Children.Add(new TextBlock { Text = $"{ad.Name} ({ad.SourceType}) — {ad.Source}", VerticalAlignment = VerticalAlignment.Center });
                _addonList.Children.Add(new Border { Background = Brush.Parse("#1E1E1E"), BorderBrush = Brush.Parse("#333333"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6), Child = row });
            }
        }
        RefreshAddons();

        instBtn.Click += async (_, _) =>
        {
            var src = (_addonSrcBox.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(src)) return;
            instBtn.IsEnabled = false;
            addonStatus.Text = $"Installing {src}…";
            var (ok, msg, _) = await AddonManager.InstallAsync(_work, src);
            instBtn.IsEnabled = true;
            addonStatus.Text = msg;
            if (ok) _addonSrcBox.Text = "";
            RefreshAddons();
        };

        addonRoot.Children.Add(addRow);
        addonRoot.Children.Add(presetRow);
        addonRoot.Children.Add(addonStatus);
        addonRoot.Children.Add(new ScrollViewer { Content = _addonList, MaxHeight = 290 });
        tabs.Items.Add(new TabItem { Header = "Addons & Skills", Content = addonRoot });

        // Tab 3: General
        var gen = new StackPanel { Spacing = 10, Margin = new Thickness(12) };
        _profileNameBox.Text = _work.ProfileName;
        _defFolderBox.Text = _work.DefaultFolder;
        gen.Children.Add(new TextBlock { Text = "Display Name", FontSize = 12, Foreground = Brush.Parse("#8F8F8F") });
        gen.Children.Add(_profileNameBox);
        gen.Children.Add(new TextBlock { Text = "Default Workspace Directory", FontSize = 12, Foreground = Brush.Parse("#8F8F8F") });
        gen.Children.Add(_defFolderBox);
        tabs.Items.Add(new TabItem { Header = "General", Content = gen });

        // Root layout
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Margin = new Thickness(14) };
        Grid.SetRow(tabs, 0); root.Children.Add(tabs);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel" };
        var save = new Button { Content = "Save & Apply", Classes = { "primary" } };
        cancel.Click += (_, _) => Close();
        save.Click += (_, _) =>
        {
            _work.ProfileName = (_profileNameBox.Text ?? "").Trim();
            _work.DefaultFolder = (_defFolderBox.Text ?? "").Trim();
            _work.Normalize();
            Storage.SaveSettings(_work);
            Saved = true;
            Close();
        };
        footer.Children.Add(cancel); footer.Children.Add(save);
        Grid.SetRow(footer, 1); root.Children.Add(footer);
        Content = root;
    }
}
