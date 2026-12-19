using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentCode.Llm;

namespace AgentCode;

/// <summary>Animated popup for choosing a model (with brand flyouts for >2 models), setting reasoning effort, and opening Add/Manage Models.</summary>
public class ModelPicker
{
    readonly AppSettings _s;
    readonly Action _changed;
    readonly Action<string> _openSettings;
    readonly Action<string> _openAddModels;
    readonly Popup _popup;
    readonly StackPanel _list = new();
    readonly StackPanel _flyoutHost = new();
    readonly Border _flyoutCard;
    readonly FontFamily _icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    readonly DispatcherTimer _flyoutCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    readonly List<(string prov, string model)> _flat = new();

    bool _showMore;
    Border _activeFlyoutAnchor;
    string _activeFlyoutKey = "";

    const double FlyoutSlotWidth = 310;
    const double MainCardWidth = 360;

    public ModelPicker(FrameworkElement anchor, AppSettings s, Action changed, Action<string> openSettings, Action<string> openAddModels)
    {
        _s = s; _changed = changed; _openSettings = openSettings; _openAddModels = openAddModels;

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 400, Content = _list };
        var card = new Border
        {
            Width = MainCardWidth, MaxHeight = 420, VerticalAlignment = VerticalAlignment.Bottom,
            Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Child = scroll, Focusable = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
        };
        TextElement.SetForeground(card, Theme.Text);
        TextElement.SetFontFamily(card, new FontFamily("Segoe UI"));
        card.PreviewKeyDown += OnKey;

        // Shared left flyout card (fixed bottom baseline inside a 460px transparent container so opening never pushes popup downward)
        _flyoutCard = new Border
        {
            Width = 294, MaxHeight = 420, Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Child = _flyoutHost,
            VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
        };
        TextElement.SetForeground(_flyoutCard, Theme.Text);
        TextElement.SetFontFamily(_flyoutCard, new FontFamily("Segoe UI"));

        _flyoutCloseTimer.Tick += (_, _) =>
        {
            _flyoutCloseTimer.Stop();
            if (_flyoutCard.Visibility == Visibility.Visible && !_flyoutCard.IsMouseOver && (_activeFlyoutAnchor == null || !_activeFlyoutAnchor.IsMouseOver))
                HideFlyout();
        };
        _flyoutCard.MouseEnter += (_, _) => _flyoutCloseTimer.Stop();
        _flyoutCard.MouseLeave += (_, _) => _flyoutCloseTimer.Start();

        var grid = new Grid { Height = 450, Background = null };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FlyoutSlotWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var flyoutWrap = new Border { Padding = new Thickness(12, 16, 4, 6), Background = null, VerticalAlignment = VerticalAlignment.Bottom, Child = _flyoutCard };
        var mainHost = new Border { Padding = new Thickness(4, 16, 16, 6), Background = null, VerticalAlignment = VerticalAlignment.Bottom, Child = card };
        Grid.SetColumn(flyoutWrap, 0);
        Grid.SetColumn(mainHost, 1);
        grid.Children.Add(flyoutWrap);
        grid.Children.Add(mainHost);

        _popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None, Child = grid
        };
        _popup.Opened += (_, _) => { Anim.PopIn(card); card.Focus(); };

        Rebuild();
        _popup.HorizontalOffset = anchor.ActualWidth - (FlyoutSlotWidth + 4 + MainCardWidth);
        _popup.VerticalOffset = -2;
        _popup.IsOpen = true;
    }

    void Close() => _popup.IsOpen = false;

    void HideFlyout()
    {
        _flyoutCard.Visibility = Visibility.Collapsed;
        _activeFlyoutAnchor = null;
        _activeFlyoutKey = "";
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        int n = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D1
              : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (n >= 0 && n < _flat.Count) { Select(_flat[n].prov, _flat[n].model); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_flyoutCard.Visibility == Visibility.Visible) HideFlyout();
            else Close();
            e.Handled = true;
        }
    }

    void Select(string provider, string model)
    {
        var p = _s.Providers.First(x => x.Name == provider);
        p.Model = model;
        _s.ActiveProvider = provider;
        _changed();
        Close();
    }

    void SelectEffort(string effortId)
    {
        _s.Effort = effortId;
        _changed();
        HideFlyout();
        Rebuild();
    }

    // ---------- building ----------
    void Rebuild()
    {
        _list.Children.Clear();
        _flat.Clear();

        var configured = _s.Providers.Where(p => p.Configured).ToList();
        bool multi = configured.Count > 1;

        _list.Children.Add(new TextBlock
        {
            Text = "Model", Foreground = Theme.Muted, FontSize = 12, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(10, 4, 10, 4)
        });

        if (configured.Count == 0)
            _list.Children.Add(new TextBlock
            {
                Text = "No provider connected yet. Add an API key to start.", Foreground = Theme.Muted, FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 10)
            });

        // Direct models (providers with <= 2 models) first, or in configured order with >2 model brands as hover flyouts
        foreach (var p in configured)
        {
            if (p.Models.Count > 2)
                _list.Children.Add(BrandRow(p));
            else
                foreach (var m in p.Models)
                    _list.Children.Add(ModelRow(p, m, multi, inFlyout: false));
        }

        // Effort row (based on active provider + model availability)
        var activeProv = _s.Active();
        var supported = ModelLimits.SupportedEfforts(activeProv, activeProv.Model);
        var effective = ModelLimits.EffectiveEffort(activeProv, activeProv.Model, _s.Effort);

        _list.Children.Add(Sep());
        _list.Children.Add(EffortRow(supported, effective));

        _list.Children.Add(Sep());
        _list.Children.Add(ActionRow("", "Add or manage models…", null, () => { Close(); _openAddModels(null); }));

        var rest = _s.Providers.Where(p => !p.Configured).ToList();
        if (rest.Count > 0)
        {
            bool open = _showMore || configured.Count == 0;
            _list.Children.Add(ActionRow(open ? "" : "", "More providers", rest.Count + " not connected", () => { _showMore = !_showMore; Rebuild(); }));
            if (open)
                foreach (var p in rest)
                {
                    var name = p.Name;
                    var r = ActionRow(null, name, "Add API key", () => { Close(); _openSettings(name); });
                    ((Border)r).Padding = new Thickness(26, 8, 10, 8);
                    _list.Children.Add(r);
                }
        }

        _list.Children.Add(Sep());
        _list.Children.Add(ActionRow("", "Providers & API keys…", null, () => { Close(); _openSettings(null); }));
    }

    Border BrandRow(ProviderProfile p)
    {
        bool isActiveBrand = p.Name == _s.ActiveProvider;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        g.Children.Add(new TextBlock
        {
            Text = Short(p.Name), FontSize = 14,
            FontWeight = isActiveBrand ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (isActiveBrand && !string.IsNullOrEmpty(p.Model))
        {
            var cur = new TextBlock
            {
                Text = p.Model, FontSize = 11.5, Foreground = Theme.B("#5B9BD5"),
                TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0)
            };
            Grid.SetColumn(cur, 1);
            g.Children.Add(cur);
        }
        else
        {
            var cnt = new TextBlock
            {
                Text = $"{p.Models.Count} models", FontSize = 11.5, Foreground = Theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 8, 0)
            };
            Grid.SetColumn(cnt, 1);
            g.Children.Add(cnt);
        }

        var chev = new TextBlock
        {
            Text = "", FontFamily = _icons, FontSize = 10, Foreground = Theme.Muted,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chev, 2);
        g.Children.Add(chev);

        var b = new Border { Child = g, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
        b.MouseEnter += (_, _) =>
        {
            _flyoutCloseTimer.Stop();
            ShowBrandFlyout(b, p);
        };
        b.MouseLeave += (_, _) => _flyoutCloseTimer.Start();
        b.MouseLeftButtonUp += (_, _) =>
        {
            if (_flyoutCard.Visibility == Visibility.Visible && _activeFlyoutKey == "brand:" + p.Name) HideFlyout();
            else ShowBrandFlyout(b, p);
        };
        return b;
    }

    void ShowBrandFlyout(Border anchorRow, ProviderProfile p, bool force = false)
    {
        var key = "brand:" + p.Name;
        _activeFlyoutAnchor = anchorRow;
        if (!force && _flyoutCard.Visibility == Visibility.Visible && _activeFlyoutKey == key) return;
        _activeFlyoutKey = key;

        _flyoutHost.Children.Clear();

        var hdr = new DockPanel { Margin = new Thickness(10, 4, 10, 6) };
        var countText = new TextBlock { Text = $"{p.Models.Count} models", FontSize = 11.5, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(countText, Dock.Right);
        hdr.Children.Add(countText);
        hdr.Children.Add(new TextBlock { Text = p.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });
        _flyoutHost.Children.Add(hdr);

        var listStack = new StackPanel();
        foreach (var m in p.Models)
            listStack.Children.Add(ModelRow(p, m, showProvider: false, inFlyout: true));

        var scroll = new ScrollViewer
        {
            MaxHeight = 310,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listStack
        };
        _flyoutHost.Children.Add(scroll);

        _flyoutHost.Children.Add(Sep());
        var provName = p.Name;
        _flyoutHost.Children.Add(ActionRow("", $"Manage {Short(p.Name)} models…", null, () => { Close(); _openAddModels(provName); }));

        bool wasHidden = _flyoutCard.Visibility != Visibility.Visible;
        _flyoutCard.Visibility = Visibility.Visible;
        if (wasHidden) Anim.PopIn(_flyoutCard, 130);
    }

    Border EffortRow(List<EffortOption> supported, string effective)
    {
        bool available = supported.Count > 0;
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock
        {
            Text = "Effort", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center,
            Foreground = available ? Theme.Text : Theme.Muted
        };
        g.Children.Add(left);

        var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightPanel.Children.Add(new TextBlock
        {
            Text = available ? ModelLimits.EffortLabel(effective) : "Unavailable",
            FontSize = 12.5, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, available ? 6 : 0, 0)
        });
        if (available)
            rightPanel.Children.Add(new TextBlock { Text = "", FontFamily = _icons, FontSize = 10, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center });

        Grid.SetColumn(rightPanel, 1);
        g.Children.Add(rightPanel);

        var b = new Border
        {
            Child = g, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8),
            Cursor = available ? Cursors.Hand : Cursors.Arrow,
            ToolTip = available ? null : $"{_s.Active().Model} doesn't expose an effort / thinking setting."
        };
        if (available)
        {
            Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
            b.MouseEnter += (_, _) =>
            {
                _flyoutCloseTimer.Stop();
                ShowEffortFlyout(b, supported, effective);
            };
            b.MouseLeave += (_, _) => _flyoutCloseTimer.Start();
            b.MouseLeftButtonUp += (_, _) =>
            {
                if (_flyoutCard.Visibility == Visibility.Visible && _activeFlyoutKey == "effort") HideFlyout();
                else ShowEffortFlyout(b, supported, effective);
            };
        }
        else
        {
            b.MouseEnter += (_, _) => { if (_flyoutCard.Visibility == Visibility.Visible) _flyoutCloseTimer.Start(); };
        }
        return b;
    }

    void ShowEffortFlyout(Border anchorRow, List<EffortOption> supported, string effective)
    {
        _activeFlyoutAnchor = anchorRow;
        if (_flyoutCard.Visibility == Visibility.Visible && _activeFlyoutKey == "effort") return;
        _activeFlyoutKey = "effort";

        _flyoutHost.Children.Clear();
        _flyoutHost.Children.Add(new TextBlock
        {
            Text = "Higher effort means more thorough responses, but takes longer and uses your limits faster.",
            Foreground = Theme.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(8, 6, 8, 8), LineHeight = 17
        });

        foreach (var opt in supported)
        {
            bool sel = opt.Id == effective;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });

            row.Children.Add(new TextBlock { Text = opt.Label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });

            if (!string.IsNullOrEmpty(opt.Badge))
            {
                var badge = new Border
                {
                    Background = opt.IsWarningBadge ? Theme.B("#3A2B16") : Theme.B("#333333"),
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Child = new TextBlock
                    {
                        Text = (opt.IsWarningBadge ? "⚠ " : "") + opt.Badge,
                        FontSize = 11,
                        Foreground = opt.IsWarningBadge ? Theme.B("#E8A849") : Theme.B("#BFBFBF")
                    }
                };
                Grid.SetColumn(badge, 1);
                row.Children.Add(badge);
            }

            if (sel)
            {
                var ck = new TextBlock
                {
                    Text = "", FontFamily = _icons, FontSize = 12.5, Foreground = Theme.B("#5B9BD5"),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(ck, 2);
                row.Children.Add(ck);
            }

            var b = new Border { Child = row, Padding = new Thickness(10, 8, 8, 8), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
            Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
            var id = opt.Id;
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectEffort(id); };
            _flyoutHost.Children.Add(b);
        }

        bool wasHidden = _flyoutCard.Visibility != Visibility.Visible;
        _flyoutCard.Visibility = Visibility.Visible;
        if (wasHidden) Anim.PopIn(_flyoutCard, 130);
    }

    static Border Sep() => new() { Height = 1, Background = Theme.Border, Margin = new Thickness(6, 4, 6, 4) };

    UIElement ModelRow(ProviderProfile p, string model, bool showProvider, bool inFlyout)
    {
        bool active = p.Name == _s.ActiveProvider && p.Model == model;
        int idx = -1;
        if (!inFlyout)
        {
            idx = _flat.Count;
            _flat.Add((p.Name, model));
        }

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

        var name = new TextBlock { Text = model, FontSize = inFlyout ? 13 : 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(name);

        if (showProvider && !inFlyout)
        {
            var tag = new Border
            {
                Background = Theme.B("#303030"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = Short(p.Name), FontSize = 11, Foreground = Theme.Muted }
            };
            Grid.SetColumn(tag, 1); g.Children.Add(tag);
        }

        var right = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        UIElement hint = active
            ? new TextBlock { Text = "", FontFamily = _icons, FontSize = 13, Foreground = Theme.B("#5B9BD5") }
            : new TextBlock { Text = !inFlyout && idx < 9 ? (idx + 1).ToString() : "", FontSize = 12, Foreground = Theme.Muted };
        right.Children.Add(hint);

        TextBlock del = null;
        if (p.Models.Count > 1)
        {
            del = new TextBlock
            {
                Text = "", FontFamily = _icons, FontSize = 11, Foreground = Theme.Muted, Opacity = 0, IsHitTestVisible = false,
                Cursor = Cursors.Hand, ToolTip = "Remove this model from the list", Padding = new Thickness(4)
            };
            del.MouseEnter += (_, _) => del.Foreground = Theme.Red;
            del.MouseLeave += (_, _) => del.Foreground = Theme.Muted;
            del.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                p.Models.Remove(model);
                if (p.Model == model) p.Model = p.Models[0];
                _changed();
                if (inFlyout && p.Models.Count > 2) ShowBrandFlyout(_activeFlyoutAnchor, p, force: true);
                else { HideFlyout(); Rebuild(); }
            };
            right.Children.Add(del);
        }
        Grid.SetColumn(right, 2); g.Children.Add(right);

        var b = new Border { Child = g, Padding = new Thickness(10, 7, 6, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
        b.MouseEnter += (_, _) =>
        {
            if (!inFlyout && _flyoutCard.Visibility == Visibility.Visible) _flyoutCloseTimer.Start();
            if (del != null) { hint.Opacity = 0; del.Opacity = 1; del.IsHitTestVisible = true; }
        };
        b.MouseLeave += (_, _) =>
        {
            if (del != null) { hint.Opacity = 1; del.Opacity = 0; del.IsHitTestVisible = false; }
        };
        var prov = p.Name;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; Select(prov, model); };
        return b;
    }

    UIElement ActionRow(string glyph, string text, string sub, Action click)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null)
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = _icons, FontSize = 12, Foreground = Theme.Muted, Width = 22, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        if (sub != null) sp.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = Theme.Muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Border { Child = sp, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
        b.MouseEnter += (_, _) => { if (_flyoutCard.Visibility == Visibility.Visible && _flyoutHost.Children.Contains(b) == false) _flyoutCloseTimer.Start(); };
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    static string Short(string n) => n.Contains('(') ? n[..n.IndexOf('(')].Trim() : n.Replace("Google ", "");
}
