using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentCode.Llm;

namespace AgentCode;

/// <summary>Spacious modal dialog for browsing, fetching, adding, and removing models per provider.</summary>
public class AddModelWindow : Window
{
    readonly AppSettings _settings;
    readonly WrapPanel _provPills = new() { Margin = new Thickness(0, 0, 0, 12) };
    readonly TextBox _queryBox = new() { FontFamily = Theme.Mono, FontSize = 13 };
    readonly TextBlock _queryHint = new()
    {
        Text = "Type a model ID to add or filter fetched models…",
        Foreground = Theme.Muted, FontSize = 12.5, IsHitTestVisible = false,
        Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button _fetchBtn = new() { Content = "Fetch models", Padding = new Thickness(12, 6, 12, 6), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0) };
    readonly Button _addBtn = new() { Content = "Add & use", Padding = new Thickness(14, 6, 14, 6), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0) };
    readonly TextBlock _statusText = new() { FontSize = 12, Foreground = Theme.Muted, Margin = new Thickness(2, 0, 0, 8) };
    readonly StackPanel _savedList = new();
    readonly StackPanel _availList = new();
    readonly Dictionary<string, List<string>> _cache = new();
    readonly FontFamily _icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    ProviderProfile _selected;
    CancellationTokenSource _cts;
    bool _isClosed;
    public bool Changed { get; private set; }

    public AddModelWindow(AppSettings settings, string initialProvider = null)
    {
        _settings = settings;
        _selected = settings.Providers.FirstOrDefault(p => p.Name == (initialProvider ?? settings.ActiveProvider))
                    ?? settings.Providers.First();

        Title = "Add & manage models";
        Width = 580;
        Height = 560;
        MinWidth = 460;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.B("#191919");
        Foreground = Theme.Text;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/CinderCode;component/Assets/icon.png")); } catch { }
        SourceInitialized += (_, _) => Theme.DarkTitleBar(this);

        _addBtn.Style = (Style)Application.Current.FindResource("PrimaryButton");

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // provider pills
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // search + buttons
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // status
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // lists
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // footer

        Grid.SetRow(_provPills, 0);
        root.Children.Add(_provPills);

        var inputGrid = new Grid();
        inputGrid.Children.Add(_queryBox);
        inputGrid.Children.Add(_queryHint);

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_addBtn, Dock.Right);
        DockPanel.SetDock(_fetchBtn, Dock.Right);
        bar.Children.Add(_addBtn);
        bar.Children.Add(_fetchBtn);
        bar.Children.Add(inputGrid);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        Grid.SetRow(_statusText, 2);
        root.Children.Add(_statusText);

        var bodyStack = new StackPanel();
        bodyStack.Children.Add(new TextBlock { Text = "YOUR MODELS", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, Margin = new Thickness(2, 2, 0, 6) });
        bodyStack.Children.Add(_savedList);
        var availHdr = new DockPanel { Margin = new Thickness(2, 14, 2, 6) };
        var addAllBtn = new TextBlock
        {
            Text = "+ Add all", FontSize = 11.5, Foreground = Theme.Accent, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center
        };
        addAllBtn.MouseLeftButtonUp += (_, _) =>
        {
            if (!_cache.TryGetValue(_selected.Name, out var fetched) || fetched.Count == 0) return;
            var filter = _queryBox.Text.Trim();
            foreach (var m in fetched.Where(m => filter.Length == 0 || m.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                if (!_selected.Models.Contains(m, StringComparer.OrdinalIgnoreCase))
                    _selected.Models.Add(m);
            _selected.NormalizeModels();
            Changed = true;
            RebuildLists();
        };
        DockPanel.SetDock(addAllBtn, Dock.Right);
        availHdr.Children.Add(addAllBtn);
        availHdr.Children.Add(new TextBlock { Text = "AVAILABLE FROM PROVIDER", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
        bodyStack.Children.Add(availHdr);
        bodyStack.Children.Add(_availList);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = bodyStack };
        var listCard = new Border
        {
            Background = Theme.B("#1E1E1E"), BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = scroll
        };
        Grid.SetRow(listCard, 3);
        root.Children.Add(listCard);

        var closeBtn = new Button { Content = "Done", MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        closeBtn.Click += (_, _) => Close();
        Grid.SetRow(closeBtn, 4);
        root.Children.Add(closeBtn);

        Content = root;

        _queryBox.TextChanged += (_, _) =>
        {
            _queryHint.Visibility = _queryBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _addBtn.IsEnabled = !string.IsNullOrWhiteSpace(_queryBox.Text);
            RebuildLists();
        };
        _queryBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddCustomAndUse(); e.Handled = true; } };
        _addBtn.IsEnabled = false;
        _addBtn.Click += (_, _) => AddCustomAndUse();
        _fetchBtn.Click += (_, _) => _ = FetchForSelectedAsync(force: true);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        Closed += (_, _) => { _isClosed = true; try { _cts?.Cancel(); } catch { } };

        RebuildProviderPills();
        RebuildLists();
        Loaded += (_, _) => { _queryBox.Focus(); _ = FetchForSelectedAsync(force: false); };
    }

    void AddCustomAndUse()
    {
        var id = _queryBox.Text.Trim();
        if (id.Length == 0) return;
        if (!_selected.Models.Contains(id, StringComparer.OrdinalIgnoreCase)) _selected.Models.Add(id);
        _selected.Model = id;
        _selected.NormalizeModels();
        if (_selected.Configured) _settings.ActiveProvider = _selected.Name;
        Changed = true;
        _queryBox.Clear();
        RebuildLists();
    }

    void RebuildProviderPills()
    {
        _provPills.Children.Clear();
        foreach (var p in _settings.Providers)
        {
            bool sel = p == _selected;
            var pill = new Border
            {
                Background = sel ? Theme.B("#352721") : Theme.Card,
                BorderBrush = sel ? Theme.Accent : Theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 5, 11, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                Opacity = p.Configured ? 1.0 : 0.65,
                Child = new TextBlock
                {
                    Text = p.Name,
                    FontSize = 12.5,
                    Foreground = sel ? Theme.Text : Theme.Muted
                }
            };
            var prov = p;
            pill.MouseLeftButtonUp += (_, _) =>
            {
                _selected = prov;
                RebuildProviderPills();
                RebuildLists();
                _ = FetchForSelectedAsync(force: false);
            };
            _provPills.Children.Add(pill);
        }
    }

    async Task FetchForSelectedAsync(bool force)
    {
        if (!force && _cache.ContainsKey(_selected.Name))
        {
            _statusText.Text = $"{_cache[_selected.Name].Count} models loaded from {_selected.Name}.";
            RebuildLists();
            return;
        }
        if (!_selected.Configured && _selected.NeedsKey)
        {
            _statusText.Text = $"Connect {_selected.Name} in Settings to fetch its live model list, or type any model ID above.";
            RebuildLists();
            return;
        }

        _cts?.Cancel();
        _cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var target = _selected;
        _fetchBtn.IsEnabled = false;
        _statusText.Text = $"Fetching models from {target.Name}…";
        try
        {
            var list = await ModelLimits.FetchModelsAsync(target, _cts.Token);
            if (_isClosed) return;
            _cache[target.Name] = list;
            if (target == _selected)
            {
                _statusText.Text = list.Count > 0
                    ? $"Loaded {list.Count} models from {target.Name}."
                    : (target.IsLocal
                        ? $"Could not reach {target.Name} at {target.BaseUrl} (or no models loaded) — start your local server or type a model ID above."
                        : $"{target.Name} didn't return a model list — type a custom ID above.");
                RebuildLists();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_isClosed && target == _selected)
                _statusText.Text = "Could not fetch models: " + ex.Message;
        }
        finally { if (!_isClosed) _fetchBtn.IsEnabled = true; }
    }

    void RebuildLists()
    {
        _savedList.Children.Clear();
        _availList.Children.Clear();
        var filter = _queryBox.Text.Trim();

        var saved = _selected.Models.Where(m => filter.Length == 0 || m.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        if (saved.Count == 0)
        {
            _savedList.Children.Add(new TextBlock { Text = "No matching saved models.", Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(8, 4, 0, 4) });
        }
        foreach (var model in saved)
        {
            bool active = _selected.Name == _settings.ActiveProvider && _selected.Model == model;
            _savedList.Children.Add(SavedRow(model, active));
        }

        if (_cache.TryGetValue(_selected.Name, out var fetched) && fetched.Count > 0)
        {
            var avail = fetched
                .Where(m => !_selected.Models.Contains(m))
                .Where(m => filter.Length == 0 || m.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Take(80)
                .ToList();

            if (avail.Count == 0)
            {
                _availList.Children.Add(new TextBlock { Text = "No other matching models from provider.", Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(8, 4, 0, 4) });
            }
            foreach (var model in avail)
                _availList.Children.Add(AvailRow(model));
        }
        else
        {
            _availList.Children.Add(new TextBlock
            {
                Text = _selected.Configured ? "Click \"Fetch models\" to browse models from this provider." : "Not connected — type any model ID above to pre-add it.",
                Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(8, 4, 0, 4)
            });
        }
    }

    UIElement SavedRow(string model, bool active)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = model, FontFamily = Theme.Mono, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        AddCapabilityBadges(left, model);
        g.Children.Add(left);

        if (active)
        {
            var badge = new TextBlock { Text = "Active ✓", FontSize = 11.5, Foreground = Theme.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            Grid.SetColumn(badge, 1);
            g.Children.Add(badge);
        }
        else
        {
            var useBtn = new Button { Content = "Use", Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5, Margin = new Thickness(6, 0, 6, 0) };
            useBtn.Click += (_, _) =>
            {
                _selected.Model = model;
                if (_selected.Configured) _settings.ActiveProvider = _selected.Name;
                Changed = true;
                RebuildLists();
            };
            Grid.SetColumn(useBtn, 1);
            g.Children.Add(useBtn);
        }

        if (_selected.Models.Count > 1)
        {
            var rm = new TextBlock
            {
                Text = "", FontFamily = _icons, FontSize = 11, Foreground = Theme.Muted, Cursor = Cursors.Hand,
                Padding = new Thickness(6, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove model"
            };
            rm.MouseEnter += (_, _) => rm.Foreground = Theme.Red;
            rm.MouseLeave += (_, _) => rm.Foreground = Theme.Muted;
            rm.MouseLeftButtonUp += (_, _) =>
            {
                _selected.Models.Remove(model);
                if (_selected.Model == model) _selected.Model = _selected.Models[0];
                Changed = true;
                RebuildLists();
            };
            Grid.SetColumn(rm, 2);
            g.Children.Add(rm);
        }

        var b = new Border { Child = g, Padding = new Thickness(8, 6, 6, 6), CornerRadius = new CornerRadius(7) };
        Anim.Hover(b, Color.FromRgb(0x2B, 0x2B, 0x2B), Colors.Transparent);
        return b;
    }

    UIElement AvailRow(string model)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = model, FontFamily = Theme.Mono, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        AddCapabilityBadges(left, model);
        g.Children.Add(left);

        var addBtn = new Button { Content = "+ Add", Padding = new Thickness(10, 3, 10, 3), FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0) };
        addBtn.Click += (_, _) =>
        {
            if (!_selected.Models.Contains(model)) _selected.Models.Add(model);
            Changed = true;
            RebuildLists();
        };
        Grid.SetColumn(addBtn, 1);
        g.Children.Add(addBtn);

        var b = new Border { Child = g, Padding = new Thickness(8, 6, 6, 6), CornerRadius = new CornerRadius(7) };
        Anim.Hover(b, Color.FromRgb(0x2B, 0x2B, 0x2B), Colors.Transparent);
        return b;
    }

    void AddCapabilityBadges(StackPanel host, string model)
    {
        int ctx = ModelLimits.ContextWindow(_selected, model);
        host.Children.Add(Pill(ModelLimits.FormatTokens(ctx) + " ctx", Theme.B("#292929"), Theme.Muted));
        if (ModelLimits.SupportedEfforts(_selected, model).Count > 0)
            host.Children.Add(Pill("Effort", Theme.B("#242D38"), Theme.B("#8BB8E8")));
    }

    static Border Pill(string text, Brush bg, Brush fg) => new()
    {
        Background = bg, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2),
        Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = fg }
    };
}
