using AgentCode.Llm;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AgentCode;

internal static class PopUi
{
    public static Border Card(Control child, double width)
    {
        var b = new Border
        {
            Width = width, Background = CTheme.Card, BorderBrush = CTheme.Border,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6), Child = child, Focusable = true
        };
        CTheme.Bind(b, Border.BackgroundProperty, "Card");
        CTheme.Bind(b, Border.BorderBrushProperty, "Border");
        return b;
    }

    public static Border Sep()
    {
        var b = new Border { Height = 1, Margin = new Thickness(8, 4) };
        CTheme.Bind(b, Border.BackgroundProperty, "Border");
        return b;
    }

    public static Border HoverRow(Control child, Action onClick, bool selected = false)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7),
            Background = selected ? CTheme.Selected : Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand), Child = child
        };
        b.PointerEntered += (_, _) => { if (!selected) b.Background = CTheme.Hover; };
        b.PointerExited += (_, _) => b.Background = selected ? CTheme.Selected : Brushes.Transparent;
        if (onClick != null) b.PointerPressed += (_, e) => { if (e.GetCurrentPoint(b).Properties.IsLeftButtonPressed) onClick(); };
        return b;
    }

    static IDisposable _activeOverlay;
    static Control _activeAnchor;

    public static IDisposable ShowOverlay(Control anchor, Control content, bool alignRight, double verticalOffset = -6, Action onClose = null)
    {
        bool sameAnchor = _activeOverlay != null && ReferenceEquals(_activeAnchor, anchor);
        if (_activeOverlay != null)
        {
            var prev = _activeOverlay;
            _activeOverlay = null;
            _activeAnchor = null;
            prev.Dispose();
            if (sameAnchor) return null;
        }

        var layer = OverlayLayer.GetOverlayLayer(anchor);
        var top = TopLevel.GetTopLevel(anchor);
        if (layer == null || top == null) return null;

        var backdrop = new Canvas { Background = Brushes.Transparent };
        bool closed = false;
        void Close()
        {
            if (closed) return;
            closed = true;
            if (ReferenceEquals(_activeAnchor, anchor)) { _activeOverlay = null; _activeAnchor = null; }
            layer.Children.Remove(backdrop);
            onClose?.Invoke();
        }
        backdrop.PointerPressed += (_, e) =>
        {
            if (e.Source == backdrop) { Close(); e.Handled = true; }
        };

        backdrop.Children.Add(content);
        layer.Children.Add(backdrop);

        void Position()
        {
            var pt = anchor.TranslatePoint(new Point(0, 0), layer) ?? new Point(0, 0);
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var sz = content.DesiredSize;
            double x = alignRight ? (pt.X + anchor.Bounds.Width - sz.Width) : pt.X;
            double y = pt.Y - sz.Height + verticalOffset;
            x = Math.Clamp(x, 8, Math.Max(8, layer.Bounds.Width - sz.Width - 8));
            y = Math.Clamp(y, 8, Math.Max(8, layer.Bounds.Height - sz.Height - 8));
            Canvas.SetLeft(content, x);
            Canvas.SetTop(content, y);
        }

        Dispatcher.UIThread.Post(() => { Position(); content.Focus(); }, DispatcherPriority.Loaded);
        content.SizeChanged += (_, _) => Position();
        var handle = new OverlayHandle(Close);
        _activeOverlay = handle;
        _activeAnchor = anchor;
        return handle;
    }

    sealed class OverlayHandle(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message)
    {
        bool result = false;
        var dlg = new Window
        {
            Title = title, Width = 440, SizeToContent = SizeToContent.Height,
            Background = CTheme.Bg, Foreground = CTheme.Text,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            CanResize = false
        };
        var sp = new StackPanel { Spacing = 14, Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13.5 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        var no = new Button { Content = "No", Padding = new Thickness(14, 6) };
        var yes = new Button { Content = "Yes", Classes = { "primary" }, Padding = new Thickness(14, 6) };
        no.Click += (_, _) => { result = false; dlg.Close(); };
        yes.Click += (_, _) => { result = true; dlg.Close(); };
        row.Children.Add(no);
        row.Children.Add(yes);
        sp.Children.Add(row);
        dlg.Content = sp;
        dlg.KeyDown += (_, e) => { if (e.Key == Key.Escape) { result = false; dlg.Close(); } };
        if (owner != null) await dlg.ShowDialog(owner);
        else dlg.Show();
        return result;
    }
}

public sealed class UserMenuPopup
{
    IDisposable _overlay;
    bool _isOpen = true;
    readonly StackPanel _root = new();
    bool _showHelp;

    void ClosePopup() { if (_isOpen) { _isOpen = false; _overlay?.Dispose(); } }

    public UserMenuPopup(
        Control anchor,
        AppSettings settings,
        Session session,
        Action openProfile,
        Action openSettings,
        Action openUsage,
        Action toggleAutoAccept,
        Action<string> setEffort,
        Action openSessionsFolder,
        Action newSession,
        Action quit)
    {
        void Build()
        {
            _root.Children.Clear();
            var p = settings.Active();
            var eff = ModelLimits.EffectiveEffort(p, p.Model, settings.Effort);
            var effLabel = string.IsNullOrEmpty(eff) ? "Default" : ModelLimits.EffortLabel(eff);

            long used = UsagePopup.EstimateContextTokens(session);
            int limit = settings.GetModelTuning(p.Model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(p, p.Model);
            double frac = Math.Clamp((double)used / Math.Max(1, limit), 0, 1);
            string pctStr = used == 0 ? "0%" : (frac >= 0.01 ? $"{frac * 100:0}%" : "<1%");

            // Profile header
            var hdr = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var av = CTheme.BuildAvatar(settings, 32, 13.5);
            av.Margin = new Thickness(0, 0, 10, 0);
            hdr.Children.Add(av);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = settings.DisplayName(), FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock { Text = $"{p.Name} · {p.Model}", FontSize = 11.5, Foreground = CTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(info, 1);
            hdr.Children.Add(info);

            var edit = new TextBlock { Text = "Edit", FontSize = 11.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(edit, 2);
            hdr.Children.Add(edit);
            _root.Children.Add(PopUi.HoverRow(hdr, () => { ClosePopup(); openProfile(); }));

            _root.Children.Add(Row(Icons.Settings, "Settings", "Ctrl+,", () => { ClosePopup(); openSettings(); }));

            // Context usage row with live mini circular progress ring
            var ctxDp = new DockPanel();
            var ctxRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var ring = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
            var ringBg = new Avalonia.Controls.Shapes.Ellipse { Width = 12, Height = 12, StrokeThickness = 1.8 };
            CTheme.Bind(ringBg, Avalonia.Controls.Shapes.Shape.StrokeProperty, "Border");
            var ringArc = new Avalonia.Controls.Shapes.Arc
            {
                Width = 12, Height = 12, StartAngle = -90, SweepAngle = frac * 360.0,
                StrokeThickness = 1.8, StrokeLineCap = PenLineCap.Round,
                Stroke = frac >= 0.9 ? CTheme.Red : frac >= 0.75 ? CTheme.Accent : CTheme.Accent
            };
            ring.Children.Add(ringBg);
            ring.Children.Add(ringArc);
            ctxRight.Children.Add(ring);
            ctxRight.Children.Add(new TextBlock { Text = pctStr, FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = frac >= 0.75 ? CTheme.Accent : CTheme.Muted, VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(ctxRight, Dock.Right);
            ctxDp.Children.Add(ctxRight);
            var ctxLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            ctxLeft.Children.Add(Icons.Muted(Icons.Spark, 14));
            ctxLeft.Children.Add(new TextBlock { Text = "Context usage", FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            ctxDp.Children.Add(ctxLeft);
            _root.Children.Add(PopUi.HoverRow(ctxDp, () => { ClosePopup(); openUsage(); }));

            var supported = ModelLimits.SupportedEfforts(p, p.Model);
            var effRow = Row(Icons.Sliders, "Effort", supported.Count == 0 ? "Unavailable" : effLabel, () =>
            {
                if (supported.Count == 0) return;
                int idx = supported.FindIndex(o => o.Id == eff);
                setEffort(supported[(idx + 1) % supported.Count].Id);
                Build();
            });
            if (supported.Count == 0)
            {
                effRow.Opacity = 0.45;
                effRow.Cursor = new Cursor(StandardCursorType.Arrow);
            }
            _root.Children.Add(effRow);

            _root.Children.Add(Row(Icons.Check, "Auto-accept edits", settings.AutoAcceptEdits ? "On" : "Off", () =>
            {
                toggleAutoAccept();
                Build();
            }, accentRight: settings.AutoAcceptEdits));

            _root.Children.Add(PopUi.Sep());
            _root.Children.Add(Row(Icons.Folder, "Sessions folder", null, () => { ClosePopup(); openSessionsFolder(); }));
            _root.Children.Add(Row(Icons.CodeGlyph, "Help & shortcuts", _showHelp ? "▾" : "›", () => { _showHelp = !_showHelp; Build(); }));

            if (_showHelp)
            {
                var help = new StackPanel { Spacing = 3, Margin = new Thickness(10, 6) };
                foreach (var (k, d) in new[] { ("Enter", "Send"), ("Shift+Enter", "New line"), ("Esc", "Stop response"), ("Ctrl+,", "Settings"), ("Ctrl+N", "New session"), ("Ctrl+Shift+P", "Command palette"), ("Ctrl+`", "Toggle terminal") })
                {
                    var dp = new DockPanel();
                    var kt = new TextBlock { Text = k, FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Text };
                    DockPanel.SetDock(kt, Dock.Right);
                    dp.Children.Add(kt);
                    dp.Children.Add(new TextBlock { Text = d, FontSize = 11.5, Foreground = CTheme.Muted });
                    help.Children.Add(dp);
                }
                _root.Children.Add(new Border
                {
                    Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Margin = new Thickness(6, 2), Child = help
                });
            }

            _root.Children.Add(PopUi.Sep());
            _root.Children.Add(Row(Icons.NewChat, "New session", "Ctrl+N", () => { ClosePopup(); newSession(); }));
            _root.Children.Add(Row(Icons.Close, "Quit Cinder Code", null, () => { ClosePopup(); quit(); }));
        }

        Border Row(string iconPath, string label, string right, Action click, bool accentRight = false)
        {
            var dp = new DockPanel();
            if (!string.IsNullOrEmpty(right))
            {
                var rt = new TextBlock { Text = right, FontSize = 11.5, Foreground = accentRight ? CTheme.Accent : CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(rt, Dock.Right);
                dp.Children.Add(rt);
            }
            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            left.Children.Add(Icons.Muted(iconPath, 14));
            left.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            dp.Children.Add(left);
            return PopUi.HoverRow(dp, click);
        }

        Build();
        var card = PopUi.Card(_root, 276);
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { ClosePopup(); e.Handled = true; } };
        _overlay = PopUi.ShowOverlay(anchor, card, alignRight: false, onClose: () => _isOpen = false);
    }
}

public sealed class ModelPickerPopup
{
    readonly AppSettings _s;
    readonly Action _changed;
    readonly Action<string> _openSettings;
    readonly Action<string> _openAddModels;
    IDisposable _overlay;
    bool _isOpen = true;
    readonly StackPanel _list = new();
    readonly StackPanel _flyoutHost = new();
    readonly Border _flyoutCard;
    readonly DispatcherTimer _closeTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    bool _showMore;
    string _activeKey = "";

    void ClosePopup() { if (_isOpen) { _isOpen = false; _overlay?.Dispose(); } }

    public ModelPickerPopup(Control anchor, AppSettings s, Action changed, Action<string> openSettings, Action<string> openAddModels)
    {
        _s = s; _changed = changed; _openSettings = openSettings; _openAddModels = openAddModels;

        var scroll = new ScrollViewer { MaxHeight = 410, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AllowAutoHide = false, Content = _list };
        var mainCard = PopUi.Card(scroll, 340);
        mainCard.VerticalAlignment = VerticalAlignment.Bottom;

        _flyoutCard = PopUi.Card(_flyoutHost, 286);
        _flyoutCard.MaxHeight = 410;
        _flyoutCard.IsVisible = false;
        _flyoutCard.VerticalAlignment = VerticalAlignment.Bottom;

        var container = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
        container.Children.Add(_flyoutCard);
        container.Children.Add(mainCard);

        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (_flyoutCard.IsVisible && !_flyoutCard.IsPointerOver && !mainCard.IsPointerOver)
                HideFlyout();
        };
        _flyoutCard.PointerEntered += (_, _) => _closeTimer.Stop();
        _flyoutCard.PointerExited += (_, _) => _closeTimer.Start();

        Rebuild();

        mainCard.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_flyoutCard.IsVisible) { HideFlyout(); e.Handled = true; return; }
                ClosePopup();
                e.Handled = true;
                return;
            }
            int num = e.Key >= Key.D1 && e.Key <= Key.D9 ? (int)(e.Key - Key.D1)
                    : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? (int)(e.Key - Key.NumPad1) : -1;
            if (num >= 0 && num < _quickTargets.Count)
            {
                var (pn, mn) = _quickTargets[num];
                Select(pn, mn);
                e.Handled = true;
            }
        };
        _overlay = PopUi.ShowOverlay(anchor, container, alignRight: true, onClose: () => _isOpen = false);
        Dispatcher.UIThread.Post(() => mainCard.Focus(), DispatcherPriority.Loaded);
    }

    readonly List<(string Provider, string Model)> _quickTargets = new();

    void HideFlyout() { _flyoutCard.IsVisible = false; _activeKey = ""; }

    void Select(string provider, string model)
    {
        var p = _s.Providers.First(x => x.Name == provider);
        p.Model = model;
        _s.ActiveProvider = provider;
        _changed();
        ClosePopup();
    }

    static string Short(string name) => name switch
    {
        "Google Gemini" => "Gemini",
        "Anthropic (Claude)" => "Claude",
        "Ollama (local)" => "Ollama",
        "LM Studio (local)" => "LM Studio",
        _ => name
    };

    void Rebuild()
    {
        _list.Children.Clear();
        _quickTargets.Clear();
        var configured = _s.Providers.Where(p => p.Configured).ToList();
        bool multi = configured.Count > 1;

        _list.Children.Add(new TextBlock { Text = "Model", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(10, 4) });
        if (configured.Count == 0)
            _list.Children.Add(new TextBlock { Text = "No provider connected yet. Add an API key or Ollama model.", FontSize = 12.5, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 8) });

        foreach (var p in configured)
        {
            if (p.Models.Count > 2)
                _list.Children.Add(BrandRow(p));
            else
                foreach (var m in p.Models)
                {
                    int? idx = _quickTargets.Count < 9 ? _quickTargets.Count + 1 : null;
                    if (idx.HasValue) _quickTargets.Add((p.Name, m));
                    _list.Children.Add(ModelRow(p, m, multi, idx));
                }
        }

        var ap = _s.Active();
        var supported = ModelLimits.SupportedEfforts(ap, ap.Model);
        var eff = ModelLimits.EffectiveEffort(ap, ap.Model, _s.Effort);

        _list.Children.Add(PopUi.Sep());
        _list.Children.Add(EffortRow(supported, eff));
        _list.Children.Add(PopUi.Sep());
        _list.Children.Add(ActionRow(Icons.Plus, "Add or manage models…", null, () => { ClosePopup(); _openAddModels(null); }));

        var rest = _s.Providers.Where(p => !p.Configured).ToList();
        if (rest.Count > 0)
        {
            bool open = _showMore || configured.Count == 0;
            _list.Children.Add(ActionRow(open ? Icons.ChevDown : Icons.ChevRight, "More providers", $"{rest.Count} not connected", () => { _showMore = !_showMore; Rebuild(); }));
            if (open)
            {
                foreach (var p in rest)
                {
                    var name = p.Name;
                    var r = ActionRow(null, name, "Configure", () => { ClosePopup(); _openSettings(name); });
                    r.Padding = new Thickness(24, 6, 10, 6);
                    _list.Children.Add(r);
                }
            }
        }
        _list.Children.Add(PopUi.Sep());
        _list.Children.Add(ActionRow(Icons.Settings, "Providers & API keys…", null, () => { ClosePopup(); _openSettings(null); }));
    }

    Control BrandRow(ProviderProfile p)
    {
        bool active = p.Name == _s.ActiveProvider;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        g.Children.Add(new TextBlock { Text = Short(p.Name), FontSize = 13.5, FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center });
        var right = new TextBlock
        {
            Text = active && !string.IsNullOrEmpty(p.Model) ? p.Model : $"{p.Models.Count} models",
            FontSize = 11.5, Foreground = active ? CTheme.Accent : CTheme.Muted,
            TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0)
        };
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        var chev = Icons.Muted(Icons.ChevRight, 11);
        Grid.SetColumn(chev, 2);
        g.Children.Add(chev);

        var row = PopUi.HoverRow(g, () =>
        {
            if (_flyoutCard.IsVisible && _activeKey == "brand:" + p.Name) HideFlyout();
            else ShowBrandFlyout(p);
        });
        row.PointerEntered += (_, _) => { _closeTimer.Stop(); ShowBrandFlyout(p); };
        row.PointerExited += (_, _) => _closeTimer.Start();
        return row;
    }

    void ShowBrandFlyout(ProviderProfile p)
    {
        _activeKey = "brand:" + p.Name;
        _flyoutHost.Children.Clear();
        var hdr = new DockPanel { Margin = new Thickness(10, 4, 10, 6) };
        var cnt = new TextBlock { Text = $"{p.Models.Count} models", FontSize = 11.5, Foreground = CTheme.Muted };
        DockPanel.SetDock(cnt, Dock.Right);
        hdr.Children.Add(cnt);
        hdr.Children.Add(new TextBlock { Text = p.Name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted });
        _flyoutHost.Children.Add(hdr);

        var list = new StackPanel();
        foreach (var m in p.Models) list.Children.Add(ModelRow(p, m, false));
        _flyoutHost.Children.Add(new ScrollViewer { MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AllowAutoHide = false, Content = list });
        _flyoutHost.Children.Add(PopUi.Sep());
        var pName = p.Name;
        _flyoutHost.Children.Add(ActionRow(Icons.Plus, $"Manage {Short(p.Name)} models…", null, () => { ClosePopup(); _openAddModels(pName); }));
        _flyoutCard.IsVisible = true;
    }

    Control ModelRow(ProviderProfile p, string m, bool showProv, int? quickIdx = null)
    {
        bool cur = p.Name == _s.ActiveProvider && m == p.Model;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = m, FontSize = 13, FontWeight = cur ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        if (showProv) sp.Children.Add(new TextBlock { Text = Short(p.Name), FontSize = 11, Foreground = CTheme.Muted });
        g.Children.Add(sp);

        if (quickIdx.HasValue)
        {
            var hint = new TextBlock { Text = quickIdx.Value.ToString(), FontFamily = CTheme.Mono, FontSize = 10.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) };
            Grid.SetColumn(hint, 1);
            g.Children.Add(hint);
        }

        if (cur)
        {
            var ck = Icons.Accent(Icons.Check, 13);
            Grid.SetColumn(ck, 2);
            g.Children.Add(ck);
        }
        else if (p.Models.Count > 1)
        {
            var del = new Button
            {
                Content = "✕", FontSize = 10, Padding = new Thickness(5, 1),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Foreground = CTheme.Muted, IsVisible = false, VerticalAlignment = VerticalAlignment.Center
            };
            del.Click += (_, e) =>
            {
                e.Handled = true;
                p.Models.Remove(m);
                if (p.Model == m) p.Model = p.Models.FirstOrDefault() ?? "";
                _changed();
                Rebuild();
                if (_flyoutCard.IsVisible && _activeKey == "brand:" + p.Name) ShowBrandFlyout(p);
            };
            Grid.SetColumn(del, 2);
            g.Children.Add(del);
            var rowWrap = PopUi.HoverRow(g, () => Select(p.Name, m), selected: cur);
            rowWrap.PointerEntered += (_, _) => { _closeTimer.Start(); del.IsVisible = true; };
            rowWrap.PointerExited += (_, _) => del.IsVisible = false;
            return rowWrap;
        }
        var row = PopUi.HoverRow(g, () => Select(p.Name, m), selected: cur);
        row.PointerEntered += (_, _) => _closeTimer.Start();
        return row;
    }

    Control EffortRow(List<EffortOption> supported, string effective)
    {
        bool avail = supported.Count > 0;
        var dp = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock { Text = avail ? ModelLimits.EffortLabel(effective) : "Unavailable", FontSize = 12, Foreground = CTheme.Muted });
        if (avail) right.Children.Add(Icons.Muted(Icons.ChevRight, 11));
        DockPanel.SetDock(right, Dock.Right);
        dp.Children.Add(right);
        dp.Children.Add(new TextBlock { Text = "Effort", FontSize = 13, Foreground = avail ? CTheme.Text : CTheme.Muted });

        var row = PopUi.HoverRow(dp, () =>
        {
            if (!avail) return;
            if (_flyoutCard.IsVisible && _activeKey == "effort") HideFlyout();
            else ShowEffortFlyout(supported, effective);
        });
        row.PointerEntered += (_, _) => { if (avail) { _closeTimer.Stop(); ShowEffortFlyout(supported, effective); } };
        row.PointerExited += (_, _) => _closeTimer.Start();
        return row;
    }

    void ShowEffortFlyout(List<EffortOption> supported, string effective)
    {
        _activeKey = "effort";
        _flyoutHost.Children.Clear();
        _flyoutHost.Children.Add(new TextBlock
        {
            Text = "Higher effort means more thorough reasoning, but takes longer and uses more tokens.",
            FontSize = 11.5, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 6)
        });
        foreach (var opt in supported)
        {
            bool cur = opt.Id == effective;
            var id = opt.Id;
            var dp = new DockPanel();
            if (cur)
            {
                var ck = Icons.Accent(Icons.Check, 13);
                DockPanel.SetDock(ck, Dock.Right);
                dp.Children.Add(ck);
            }
            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            left.Children.Add(new TextBlock { Text = opt.Label, FontSize = 13, FontWeight = cur ? FontWeight.SemiBold : FontWeight.Normal });
            if (!string.IsNullOrEmpty(opt.Badge))
            {
                left.Children.Add(new Border
                {
                    Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1),
                    Child = new TextBlock { Text = opt.Badge, FontSize = 10.5, Foreground = opt.IsWarningBadge ? CTheme.Accent : CTheme.Muted }
                });
            }
            dp.Children.Add(left);
            _flyoutHost.Children.Add(PopUi.HoverRow(dp, () =>
            {
                _s.Effort = id;
                _changed();
                HideFlyout();
                Rebuild();
            }, selected: cur));
        }
        _flyoutCard.IsVisible = true;
    }

    static Border ActionRow(string iconPath, string label, string right, Action click)
    {
        var dp = new DockPanel();
        if (!string.IsNullOrEmpty(right))
        {
            var rt = new TextBlock { Text = right, FontSize = 11.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rt, Dock.Right);
            dp.Children.Add(rt);
        }
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (iconPath != null) sp.Children.Add(Icons.Muted(iconPath, 13));
        sp.Children.Add(new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        dp.Children.Add(sp);
        return PopUi.HoverRow(dp, click);
    }
}

public sealed class UsagePopup
{
    IDisposable _overlay;
    bool _isOpen = true;
    readonly StackPanel _root = new() { Margin = new Thickness(6) };
    readonly StackPanel _quotaHost = new() { Spacing = 2 };
    CancellationTokenSource _cts;

    public static long EstimateContextTokens(Session session)
    {
        if (session == null) return 0;
        if (session.LastContextTokens > 0) return session.LastContextTokens;
        long chars = session.Messages.Sum(m => (long)(m.Text?.Length ?? 0) + m.Calls.Sum(c => c.ArgsJson?.Length ?? 0));
        return chars == 0 ? 0 : Math.Max(1, chars / 4);
    }

    public UsagePopup(Control anchor, AppSettings settings, Session session, Func<Task> onCompact)
    {
        var provider = settings.Active();

        void AddStat(StackPanel host, string k, string v, bool bold = false)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 2) };
            var vt = new TextBlock { Text = v, FontFamily = CTheme.Mono, FontSize = 12, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal };
            DockPanel.SetDock(vt, Dock.Right);
            dp.Children.Add(vt);
            dp.Children.Add(new TextBlock { Text = k, FontSize = 12, Foreground = CTheme.Muted });
            host.Children.Add(dp);
        }

        void PopulateQuota(AccountQuotaInfo account = null, string statusNote = null)
        {
            _quotaHost.Children.Clear();
            var rl = session?.LastRateLimits;
            bool hasAny = false;

            if (rl?.RateLimitRequestsRemaining != null)
            {
                hasAny = true;
                var lim = rl.RateLimitRequestsLimit?.ToString("N0") ?? "?";
                AddStat(_quotaHost, "Requests left", $"{rl.RateLimitRequestsRemaining:N0} / {lim}");
            }
            if (rl?.RateLimitTokensRemaining != null)
            {
                hasAny = true;
                var rem = ModelLimits.FormatTokens(rl.RateLimitTokensRemaining.Value);
                var lim = rl.RateLimitTokensLimit.HasValue ? ModelLimits.FormatTokens(rl.RateLimitTokensLimit.Value) : "?";
                AddStat(_quotaHost, "Tokens/min left", $"{rem} / {lim}");
            }
            if (account != null)
            {
                hasAny = true;
                AddStat(_quotaHost, account.Label, account.PrimaryText, bold: true);
                if (account.UsedFraction.HasValue)
                {
                    _quotaHost.Children.Add(new ProgressBar
                    {
                        Minimum = 0, Maximum = 100, Value = Math.Clamp(account.UsedFraction.Value * 100, 0, 100),
                        Height = 6, Foreground = CTheme.Accent, Margin = new Thickness(0, 3, 0, 5)
                    });
                }
                if (!string.IsNullOrEmpty(account.SecondaryText))
                    _quotaHost.Children.Add(new TextBlock { Text = account.SecondaryText, FontSize = 11.5, Foreground = CTheme.Muted, Margin = new Thickness(0, 0, 0, 2) });
            }
            if (!hasAny)
            {
                _quotaHost.Children.Add(new TextBlock
                {
                    Text = statusNote ?? "This provider doesn't expose account quota headers via API.",
                    FontSize = 12, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap
                });
            }
        }

        void Build()
        {
            _root.Children.Clear();
            var p = settings.Active();
            int limit = settings.GetModelTuning(p.Model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(p, p.Model);
            long ctx = EstimateContextTokens(session);
            double frac = Math.Clamp((double)ctx / Math.Max(1, limit), 0, 1);

            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var pill = new Border
            {
                Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2),
                Child = new TextBlock { Text = p.Model, FontFamily = CTheme.Mono, FontSize = 11, Foreground = CTheme.Muted, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            DockPanel.SetDock(pill, Dock.Right);
            hdr.Children.Add(pill);
            hdr.Children.Add(new TextBlock { Text = "Model usage", FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            _root.Children.Add(hdr);

            var ctxRow = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var pctTxt = new TextBlock { Text = $"{ModelLimits.FormatTokens(ctx)} / {ModelLimits.FormatTokens(limit)} ({frac * 100:0.#}%)", FontFamily = CTheme.Mono, FontSize = 11.5 };
            DockPanel.SetDock(pctTxt, Dock.Right);
            ctxRow.Children.Add(pctTxt);
            ctxRow.Children.Add(new TextBlock { Text = "Context window", FontSize = 12, Foreground = CTheme.Muted });
            _root.Children.Add(ctxRow);

            var fillBrush = frac >= 0.9 ? CTheme.Red : frac >= 0.75 ? CTheme.B("#E5A93B") : CTheme.Accent;
            var pb = new ProgressBar { Minimum = 0, Maximum = 100, Value = frac * 100, Height = 6, Foreground = fillBrush };
            _root.Children.Add(pb);

            var ctxNote = ctx == 0 ? "Empty session"
                : session?.LastContextTokens > 0 ? "Measured from last API / compact" : "Estimated (~4 chars/token)";
            _root.Children.Add(new TextBlock { Text = ctxNote, FontSize = 11, Foreground = CTheme.Muted, Margin = new Thickness(0, 4, 0, 0) });

            if (onCompact != null && session != null && session.Messages.Count >= 3)
            {
                var cmp = new Button { Content = "Compact context now", Margin = new Thickness(0, 8, 0, 2), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
                cmp.Click += async (_, _) =>
                {
                    cmp.IsEnabled = false;
                    cmp.Content = "Compacting…";
                    try { await onCompact(); } catch { }
                    if (_isOpen) Build();
                };
                _root.Children.Add(cmp);
            }

            _root.Children.Add(PopUi.Sep());
            _root.Children.Add(new TextBlock { Text = "Session totals", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(0, 4, 0, 4) });
            if (session == null || session.ApiCalls == 0)
            {
                _root.Children.Add(new TextBlock { Text = "No API calls recorded in this session yet.", FontSize = 12, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap });
            }
            else
            {
                long total = session.TotalInputTokens + session.TotalOutputTokens;
                AddStat(_root, "Input tokens", session.TotalInputTokens.ToString("N0"));
                AddStat(_root, "Output tokens", session.TotalOutputTokens.ToString("N0"));
                if (session.TotalCachedTokens > 0) AddStat(_root, "Cached", session.TotalCachedTokens.ToString("N0"));
                AddStat(_root, "Total", $"{total:N0} ({session.ApiCalls} calls)", bold: true);
            }

            _root.Children.Add(PopUi.Sep());
            _root.Children.Add(new TextBlock { Text = "Provider quota & rate limits", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(0, 4, 0, 4) });
            PopulateQuota();
            _root.Children.Add(_quotaHost);
        }

        async Task LoadLiveQuotaAsync()
        {
            var baseUrl = (provider.BaseUrl ?? "").ToLowerInvariant();
            if (!baseUrl.Contains("openrouter.ai") && !baseUrl.Contains("api.deepseek.com")) return;
            try
            {
                _cts = new CancellationTokenSource();
                var info = await ModelLimits.FetchAccountQuotaAsync(provider, _cts.Token);
                if (info != null && _isOpen)
                    Dispatcher.UIThread.Post(() => PopulateQuota(info));
            }
            catch { }
        }

        void OnLedgerUpdated() => Dispatcher.UIThread.Post(() => { if (_isOpen) Build(); });

        Build();
        var card = PopUi.Card(_root, 326);
        UsageLedger.Updated += OnLedgerUpdated;
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { _overlay?.Dispose(); e.Handled = true; } };
        _overlay = PopUi.ShowOverlay(anchor, card, alignRight: true, onClose: () =>
        {
            _isOpen = false;
            UsageLedger.Updated -= OnLedgerUpdated;
            try { _cts?.Cancel(); _cts?.Dispose(); } catch { }
        });
        _ = LoadLiveQuotaAsync();
    }
}

public sealed class PermPopup
{
    public PermPopup(Control anchor, AppSettings s, Action changed, Action openPermSettings)
    {
        var sp = new StackPanel { Spacing = 4, Margin = new Thickness(4) };
        sp.Children.Add(new TextBlock { Text = "Permissions", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(6, 2) });

        void ToggleRow(string label, Func<bool> get, Action<bool> set)
        {
            var cb = new CheckBox { Content = label, IsChecked = get(), FontSize = 13, Margin = new Thickness(6, 3) };
            cb.IsCheckedChanged += (_, _) => { set(cb.IsChecked == true); Storage.SaveSettings(s); changed(); };
            sp.Children.Add(cb);
        }

        ToggleRow("Auto-accept file edits", () => s.AutoAcceptEdits, v => s.AutoAcceptEdits = v);
        ToggleRow("Auto-approve terminal commands", () => s.AutoApproveCommands, v => s.AutoApproveCommands = v);
        ToggleRow("Read-only safe mode", () => s.Permissions.ReadOnlyMode, v => s.Permissions.ReadOnlyMode = v);

        IDisposable overlay = null;
        sp.Children.Add(PopUi.Sep());
        sp.Children.Add(PopUi.HoverRow(new TextBlock { Text = "Detailed permissions…", FontSize = 12.5 }, () => { overlay?.Dispose(); openPermSettings(); }));

        var card = PopUi.Card(sp, 250);
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) { overlay?.Dispose(); e.Handled = true; } };
        overlay = PopUi.ShowOverlay(anchor, card, alignRight: true);
    }
}

public sealed class AddModelsDialog : Window
{
    public bool Changed { get; private set; }

    public AddModelsDialog(AppSettings s, string preselectProvider = null)
    {
        Title = "Add or Manage Models";
        Width = 660;
        Height = 580;
        Background = CTheme.Bg;
        Foreground = CTheme.Text;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var selectedName = preselectProvider ?? s.ActiveProvider;
        ProviderProfile Cur() => s.Providers.FirstOrDefault(p => p.Name == selectedName) ?? s.Providers[0];

        var pills = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var queryBox = new TextBox { Watermark = "Search / filter models…", Margin = new Thickness(0, 0, 0, 8) };
        var list = new StackPanel { Spacing = 4 };
        var status = new TextBlock { FontSize = 12, Foreground = CTheme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        var customBox = new TextBox { Watermark = "Add model ID (e.g. qwen3:14b or gpt-4.1)…" };
        var detected = new List<string>();

        static void AddCapabilityBadges(StackPanel host, ProviderProfile p, string model)
        {
            int ctx = ModelLimits.ContextWindow(p, model);
            if (ctx > 0)
            {
                host.Children.Add(new Border
                {
                    Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1), Margin = new Thickness(6, 0, 0, 0),
                    Child = new TextBlock { Text = $"{ModelLimits.FormatTokens(ctx)} ctx", FontFamily = CTheme.Mono, FontSize = 10, Foreground = CTheme.Muted }
                });
            }
            if (ModelLimits.SupportedEfforts(p, model).Count > 0)
            {
                host.Children.Add(new Border
                {
                    Background = CTheme.EditorBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1), Margin = new Thickness(4, 0, 0, 0),
                    Child = new TextBlock { Text = "Effort", FontSize = 10, Foreground = CTheme.Accent }
                });
            }
        }

        void RebuildPills()
        {
            pills.Children.Clear();
            foreach (var pr in s.Providers)
            {
                var pName = pr.Name;
                bool active = pName == selectedName;
                var b = new Button
                {
                    Content = pName, FontSize = 12, Padding = new Thickness(10, 4), Margin = new Thickness(0, 0, 6, 6),
                    Background = active ? CTheme.Accent : CTheme.Card,
                    Foreground = active ? Brushes.White : CTheme.Text,
                    BorderBrush = active ? CTheme.Accent : CTheme.Border
                };
                b.Click += async (_, _) =>
                {
                    selectedName = pName;
                    detected.Clear();
                    RebuildPills();
                    RebuildList();
                    await FetchAsync();
                };
                pills.Children.Add(b);
            }
        }

        void RebuildList()
        {
            list.Children.Clear();
            var p = Cur();
            var q = (queryBox.Text ?? "").Trim();

            list.Children.Add(new TextBlock { Text = $"CONFIGURED ({p.Models.Count})", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, Margin = new Thickness(2, 2, 0, 4) });
            foreach (var m in p.Models.Where(x => q.Length == 0 || x.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var model = m;
                var dp = new DockPanel();
                if (p.Models.Count > 1)
                {
                    var rm = new Button { Content = "✕", FontSize = 11, Padding = new Thickness(7, 2), Margin = new Thickness(4, 0, 0, 0) };
                    rm.Click += (_, _) =>
                    {
                        if (p.Models.Count <= 1) return;
                        p.Models.Remove(model);
                        if (p.Model == model) p.Model = p.Models.FirstOrDefault() ?? "";
                        Changed = true;
                        RebuildList();
                    };
                    DockPanel.SetDock(rm, Dock.Right);
                    dp.Children.Add(rm);
                }

                bool cur = s.ActiveProvider == p.Name && p.Model == model;
                var rowSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                rowSp.Children.Add(new TextBlock { Text = cur ? $"✓ {model}" : model, FontSize = 13, FontWeight = cur ? FontWeight.SemiBold : FontWeight.Normal });
                AddCapabilityBadges(rowSp, p, model);

                var act = new Button
                {
                    Content = rowSp,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                    BorderThickness = new Thickness(0),
                    Background = cur ? CTheme.Selected : Brushes.Transparent
                };
                act.Click += (_, _) => { p.Model = model; s.ActiveProvider = p.Name; Changed = true; RebuildList(); };
                dp.Children.Add(act);
                list.Children.Add(dp);
            }

            var avail = detected.Where(m => !p.Models.Contains(m, StringComparer.OrdinalIgnoreCase))
                .Where(m => q.Length == 0 || m.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (avail.Count > 0)
            {
                var hdrRow = new DockPanel { Margin = new Thickness(2, 10, 0, 4) };
                var addAll = new Button { Content = $"+ Add all ({avail.Count})", FontSize = 11, Padding = new Thickness(8, 2) };
                addAll.Click += (_, _) =>
                {
                    foreach (var m in avail) p.Models.Add(m);
                    p.NormalizeModels();
                    Changed = true;
                    RebuildList();
                };
                DockPanel.SetDock(addAll, Dock.Right);
                hdrRow.Children.Add(addAll);
                hdrRow.Children.Add(new TextBlock { Text = $"AVAILABLE FROM PROVIDER ({avail.Count})", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center });
                list.Children.Add(hdrRow);

                foreach (var m in avail)
                {
                    var model = m;
                    var dp = new DockPanel();
                    var addOne = new Button { Content = "+ Add", FontSize = 11, Padding = new Thickness(8, 2) };
                    addOne.Click += (_, _) =>
                    {
                        if (!p.Models.Contains(model, StringComparer.OrdinalIgnoreCase)) p.Models.Add(model);
                        p.Model = model;
                        s.ActiveProvider = p.Name;
                        Changed = true;
                        RebuildList();
                    };
                    DockPanel.SetDock(addOne, Dock.Right);
                    dp.Children.Add(addOne);

                    var info = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                    info.Children.Add(new TextBlock { Text = model, FontSize = 12.5, Foreground = CTheme.Text });
                    AddCapabilityBadges(info, p, model);
                    dp.Children.Add(info);
                    list.Children.Add(dp);
                }
            }

            status.Text = $"{p.Name}: {p.Models.Count} configured" + (detected.Count > 0 ? $" · {detected.Count} detected" : "");
        }

        var fetchBtn = new Button { Content = "Fetch / Detect" };
        async Task FetchAsync()
        {
            var p = Cur();
            fetchBtn.IsEnabled = false;
            status.Text = $"Querying {p.Name}…";
            try
            {
                detected = p.IsLocal
                    ? (await ModelLimits.ProbeLocalAsync(p, CancellationToken.None)).models
                    : await ModelLimits.FetchModelsAsync(p, CancellationToken.None);
                RebuildList();
                if (detected.Count == 0) status.Text = "No models returned by endpoint.";
            }
            catch (Exception ex) { status.Text = "Failed: " + ex.Message; }
            fetchBtn.IsEnabled = true;
        }
        fetchBtn.Click += async (_, _) => await FetchAsync();

        void AddCustomAndUse()
        {
            var id = (customBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(id)) return;
            var p = Cur();
            if (!p.Models.Contains(id, StringComparer.OrdinalIgnoreCase)) p.Models.Add(id);
            p.Model = id;
            s.ActiveProvider = p.Name;
            customBox.Text = "";
            Changed = true;
            RebuildList();
        }

        var addBtn = new Button { Content = "Add & Use", Classes = { "primary" } };
        addBtn.Click += (_, _) => AddCustomAndUse();
        customBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { AddCustomAndUse(); e.Handled = true; } };
        queryBox.TextChanged += (_, _) => RebuildList();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Storage.SaveSettings(s); Close(); e.Handled = true; } };

        RebuildPills();
        RebuildList();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto"), Margin = new Thickness(16) };
        var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto") };
        Grid.SetColumn(pills, 0); Grid.SetColumn(fetchBtn, 2);
        topRow.Children.Add(pills); topRow.Children.Add(fetchBtn);

        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,Auto"), Margin = new Thickness(0, 8, 0, 8) };
        Grid.SetColumn(customBox, 0); Grid.SetColumn(addBtn, 2);
        addRow.Children.Add(customBox); addRow.Children.Add(addBtn);

        var done = new Button { Content = "Done", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        done.Click += (_, _) => { Storage.SaveSettings(s); Close(); };

        Grid.SetRow(topRow, 0); root.Children.Add(topRow);
        Grid.SetRow(queryBox, 1); root.Children.Add(queryBox);
        Grid.SetRow(status, 2); root.Children.Add(status);
        var sc = new Border { Background = CTheme.SideBg, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = new ScrollViewer { Content = list } };
        Grid.SetRow(sc, 3); root.Children.Add(sc);
        Grid.SetRow(addRow, 4); root.Children.Add(addRow);
        Grid.SetRow(done, 5); root.Children.Add(done);
        Content = root;
        Opened += async (_, _) => await FetchAsync();
    }
}

public sealed class CommandPaletteWindow : Window
{
    public CommandPaletteWindow(IEnumerable<(string Title, string Category, string Shortcut, Action Run)> commands)
    {
        Title = "Command Palette";
        Width = 540;
        Height = 420;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Foreground = CTheme.Text;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var all = commands.ToList();
        var filtered = new List<(string Title, string Category, string Shortcut, Action Run)>();
        int selIdx = 0;
        var box = new TextBox { Watermark = "Type a command or search…", BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 14 };
        var list = new StackPanel { Spacing = 2 };
        var sv = new ScrollViewer { Content = list };

        void Rebuild()
        {
            list.Children.Clear();
            var q = (box.Text ?? "").Trim();
            filtered = all.Where(x => q.Length == 0 ||
                x.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(x.Category) && x.Category.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
            if (selIdx >= filtered.Count) selIdx = Math.Max(0, filtered.Count - 1);

            for (int i = 0; i < filtered.Count; i++)
            {
                int idx = i;
                var cmd = filtered[i];
                var dp = new DockPanel();
                if (!string.IsNullOrEmpty(cmd.Shortcut))
                {
                    var sc = new TextBlock { Text = cmd.Shortcut, FontFamily = CTheme.Mono, FontSize = 11.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(sc, Dock.Right);
                    dp.Children.Add(sc);
                }
                var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                if (!string.IsNullOrEmpty(cmd.Category))
                    left.Children.Add(new TextBlock { Text = cmd.Category, FontSize = 11, Foreground = CTheme.Accent, VerticalAlignment = VerticalAlignment.Center });
                left.Children.Add(new TextBlock { Text = cmd.Title, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                dp.Children.Add(left);
                var row = PopUi.HoverRow(dp, () => { Close(); cmd.Run(); }, selected: idx == selIdx);
                list.Children.Add(row);
            }
            if (selIdx >= 0 && selIdx < list.Children.Count)
                list.Children[selIdx].BringIntoView();
        }

        box.TextChanged += (_, _) => { selIdx = 0; Rebuild(); };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Down && filtered.Count > 0) { selIdx = (selIdx + 1) % filtered.Count; Rebuild(); e.Handled = true; }
            else if (e.Key == Key.Up && filtered.Count > 0) { selIdx = (selIdx - 1 + filtered.Count) % filtered.Count; Rebuild(); e.Handled = true; }
            else if (e.Key == Key.Enter && selIdx >= 0 && selIdx < filtered.Count)
            {
                var run = filtered[selIdx].Run;
                Close();
                run();
                e.Handled = true;
            }
        };
        Deactivated += (_, _) => { try { Close(); } catch { } };
        Rebuild();

        var inner = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var boxWrap = new Border { Padding = new Thickness(12, 8), Child = box };
        Grid.SetRow(boxWrap, 0); inner.Children.Add(boxWrap);
        var sep = new Border { Height = 1, Background = CTheme.Border };
        Grid.SetRow(sep, 1); inner.Children.Add(sep);
        sv.Margin = new Thickness(6);
        Grid.SetRow(sv, 2); inner.Children.Add(sv);

        Content = new Border
        {
            Background = CTheme.Card, BorderBrush = CTheme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = inner
        };
        Opened += (_, _) => box.Focus();
    }
}
