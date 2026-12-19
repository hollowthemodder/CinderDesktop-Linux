using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentCode.Llm;
using Microsoft.Win32;

namespace AgentCode;

public partial class SettingsWindow : Window
{
    AppSettings _work;
    readonly AppSettings _original;
    readonly SettingsPageBuilder _ui = new();
    readonly Dictionary<string, FrameworkElement> _pages = new();
    readonly Dictionary<string, Border> _navRows = new();
    readonly DispatcherTimer _autoSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    string _activeSection = "general";
    bool _dirty;
    bool _building;
    bool _isClosed;
    bool _saving;

    public AppSettings Result => _work;
    public Action<AppSettings> OnLiveApply { get; set; }
    public Func<Session> GetActiveSession { get; set; }

    static readonly (string Group, (string Key, string Title)[] Items)[] NavGroups =
    {
        ("GENERAL", new[] { ("general", "General"), ("providers", "Providers & API Keys"), ("models", "Models") }),
        ("AGENT", new[] { ("agent", "Agent Behavior"), ("context", "Context & Memory"), ("permissions", "Permissions & Security") }),
        ("DEVELOPMENT", new[] { ("terminal", "Terminal"), ("browser", "Browser"), ("editor", "Editor"), ("git", "Git") }),
        ("CUSTOMIZATION", new[] { ("appearance", "Appearance"), ("shortcuts", "Keyboard Shortcuts") }),
        ("ADVANCED", new[] { ("addons", "Addons & Skills"), ("mcp", "MCP & Integrations"), ("usage", "Usage & Statistics"), ("inspector", "Request Inspector"), ("advanced", "Advanced") }),
    };

    public SettingsWindow(AppSettings current, string preselectProvider = null, string initialTab = null, Action<AppSettings> onLiveApply = null, Func<Session> getActiveSession = null)
    {
        _original = current.Clone();
        _work = current.Clone();
        OnLiveApply = onLiveApply;
        GetActiveSession = getActiveSession;

        InitializeComponent();
        SourceInitialized += (_, _) => Theme.DarkTitleBar(this, !ThemeManager.Current.IsLight);

        _ui.OwnerWindow = () => this;
        _ui.OnDirty = MarkDirty;

        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            if (_isClosed || _saving) return;
            if (_work.AutoSaveSettings && _dirty)
            {
                CommitWorkCopy();
                Storage.SaveSettings(_work);
                OnLiveApply?.Invoke(_work);
                _dirty = false;
                UnsavedPill.Visibility = Visibility.Collapsed;
            }
        };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); if (!_isClosed) ToastBanner.Visibility = Visibility.Collapsed; };
        Closed += (_, _) =>
        {
            _isClosed = true;
            _autoSaveTimer.Stop();
            _toastTimer.Stop();
        };

        BuildNav();
        RebuildAllPages(preselectProvider);

        string startTab = initialTab ?? (preselectProvider != null ? "providers" : "general");
        SelectSection(startTab);
    }

    void MarkDirty()
    {
        if (_building) return;
        _dirty = true;
        UnsavedPill.Visibility = Visibility.Visible;
        if (_work.AutoSaveSettings)
        {
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }
    }

    public void ShowToast(string msg, bool error = false)
    {
        ToastText.Text = msg;
        ToastText.Foreground = error ? Theme.Red : Theme.Green;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    void BuildNav()
    {
        NavHost.Children.Clear();
        _navRows.Clear();
        foreach (var (grp, items) in NavGroups)
        {
            var hdr = new TextBlock
            {
                Text = grp, FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(10, NavHost.Children.Count == 0 ? 4 : 12, 0, 4)
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            NavHost.Children.Add(hdr);

            foreach (var (key, title) in items)
            {
                var k = key;
                var row = new Border
                {
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand,
                    Child = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }
                };
                row.MouseLeftButtonUp += (_, _) => { SettingsSearchBox.Clear(); SelectSection(k); };
                _navRows[key] = row;
                NavHost.Children.Add(row);
            }
        }
    }

    void UpdateNavHighlights()
    {
        foreach (var kv in _navRows)
        {
            bool sel = kv.Key == _activeSection;
            kv.Value.ClearValue(Border.BackgroundProperty);
            kv.Value.ClearValue(FrameworkElement.StyleProperty);
            if (sel)
            {
                kv.Value.SetResourceReference(Border.BackgroundProperty, "Selected");
            }
            else
            {
                var style = new Style(typeof(Border));
                style.Setters.Add(new Setter(Border.BackgroundProperty, Brushes.Transparent));
                var trig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
                trig.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("Hover")));
                style.Triggers.Add(trig);
                kv.Value.Style = style;
            }
        }
    }

    void RebuildAllPages(string preselectProvider = null)
    {
        _building = true;
        _ui.SearchIndex.Clear();
        _pages.Clear();

        _pages["general"] = BuildGeneralPage();
        BuildProvidersPage(preselectProvider);
        _pages["models"] = BuildModelsPage();
        _pages["agent"] = BuildAgentPage();
        _pages["context"] = BuildContextPage();
        _pages["permissions"] = BuildPermissionsPage();
        _pages["terminal"] = BuildTerminalPage();
        _pages["browser"] = BuildBrowserPage();
        _pages["editor"] = BuildEditorPage();
        _pages["git"] = BuildGitPage();
        _pages["appearance"] = BuildAppearancePage();
        _pages["shortcuts"] = BuildShortcutsPage();
        _pages["addons"] = BuildAddonsPage();
        _pages["mcp"] = BuildMcpPage();
        _pages["usage"] = BuildUsagePage();
        _pages["inspector"] = BuildInspectorPage();
        _pages["advanced"] = BuildAdvancedPage();

        _building = false;
    }

    public void SelectSection(string key)
    {
        if (!_pages.ContainsKey(key) && key != "providers") key = "general";
        _activeSection = key;
        UpdateNavHighlights();

        bool isProv = key == "providers";
        ProvidersTabHost.Visibility = isProv ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.Visibility = isProv ? Visibility.Collapsed : Visibility.Visible;
        if (!isProv)
        {
            if (key == "addons") _pages["addons"] = BuildAddonsPage();
            if (key == "usage") _pages["usage"] = BuildUsagePage();
            if (key == "inspector") _pages["inspector"] = BuildInspectorPage();
            SectionHost.Content = _pages[key];
            ContentScroll.ScrollToTop();
        }
    }

    void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SettingsSearchBox.Text.Trim();
        SearchHint.Visibility = SettingsSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (q.Length == 0)
        {
            SelectSection(_activeSection);
            return;
        }

        ProvidersTabHost.Visibility = Visibility.Collapsed;
        ContentScroll.Visibility = Visibility.Visible;

        var matches = _ui.SearchIndex
            .Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || x.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || x.SectionTitle.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(40)
            .ToList();

        var sp = _ui.CreatePage("search", $"Search: \"{q}\"", $"{matches.Count} matching setting(s)");
        if (matches.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "No settings match that query.", Foreground = Theme.Muted });
        }
        else
        {
            foreach (var m in matches)
            {
                var item = m;
                var row = new DockPanel();
                var secBadge = new Border { Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
                secBadge.SetResourceReference(Border.BackgroundProperty, "Card");
                secBadge.Child = new TextBlock { Text = item.SectionTitle, FontSize = 11, Foreground = Theme.Muted };
                DockPanel.SetDock(secBadge, Dock.Right);
                row.Children.Add(secBadge);

                var left = new StackPanel();
                left.Children.Add(new TextBlock { Text = item.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrWhiteSpace(item.Description))
                    left.Children.Add(new TextBlock { Text = item.Description, FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(left);

                var card = new Border { Child = row, Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                card.SetResourceReference(Border.BorderBrushProperty, "Border");
                Anim.Hover(card, Theme.HoverColor(), Colors.Transparent);
                card.MouseLeftButtonUp += (_, _) =>
                {
                    SettingsSearchBox.Clear();
                    SelectSection(item.SectionKey);
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => item.Target?.BringIntoView());
                };
                sp.Children.Add(card);
            }
        }
        SectionHost.Content = sp;
    }

    void CommitWorkCopy()
    {
        foreach (var p in _work.Providers) p.NormalizeModels();
        if (!_work.Providers.Any(p => p.Name == _work.ActiveProvider) && _work.Providers.Count > 0)
            _work.ActiveProvider = _work.Providers[0].Name;
        _work.Normalize();
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "JSON settings (*.json)|*.json", Title = "Import settings" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            _work = Storage.ImportSettings(d.FileName, _work);
            ThemeManager.Apply(_work);
            RebuildAllPages();
            SelectSection(_activeSection);
            MarkDirty();
            ShowToast("Imported settings from " + Path.GetFileName(d.FileName));
        }
        catch (Exception ex) { ShowToast("Import failed: " + ex.Message, error: true); }
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { Filter = "JSON settings (*.json)|*.json", FileName = "cindercode-settings.json", Title = "Export settings" };
        if (d.ShowDialog(this) != true) return;
        try
        {
            CommitWorkCopy();
            Storage.ExportSettings(_work, d.FileName, includeSecrets: false);
            ShowToast("Exported settings (API keys excluded for safety) to " + Path.GetFileName(d.FileName));
        }
        catch (Exception ex) { ShowToast("Export failed: " + ex.Message, error: true); }
    }

    void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Reset all settings to defaults? (API keys & providers will be preserved unless cleared.)", "Reset All Settings", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var provs = _work.Providers;
        var active = _work.ActiveProvider;
        _work = new AppSettings { Providers = provs, ActiveProvider = active };
        _work.Normalize();
        ThemeManager.Apply(_work);
        RebuildAllPages();
        SelectSection(_activeSection);
        MarkDirty();
        ShowToast("All settings reset to defaults.");
    }

    void TryCloseDialog(bool? result)
    {
        if (_isClosed) return;
        try
        {
            if (IsLoaded && IsVisible && System.Windows.Interop.ComponentDispatcher.IsThreadModal)
                DialogResult = result;
            else
                Close();
        }
        catch (InvalidOperationException)
        {
            try { if (!_isClosed) Close(); } catch { }
        }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _saving) return;
        _saving = true;
        _autoSaveTimer.Stop();
        bool isModal = IsLoaded && IsVisible && System.Windows.Interop.ComponentDispatcher.IsThreadModal;
        try
        {
            if (sender is Button saveBtn) saveBtn.IsEnabled = false;
            CommitWorkCopy();
            Storage.SaveSettings(_work);
            if (!isModal)
            {
                ThemeManager.Apply(_work);
                OnLiveApply?.Invoke(_work);
            }
        }
        catch (Exception ex)
        {
            App.LogCrash("SettingsSave", ex);
        }
        TryCloseDialog(true);
    }

    void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed) return;
        _autoSaveTimer.Stop();
        try { ThemeManager.Apply(_original); } catch { }
        TryCloseDialog(false);
    }
}
