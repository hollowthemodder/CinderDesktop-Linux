using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentCode.Panels;

public class BrowserTab
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "New Tab";
    public string Url { get; set; } = "";
    public bool IsLoading { get; set; }
    public WebView2 View { get; } = new();
    public UIElement ErrorOverlay { get; set; }
    public bool Initialized { get; set; }
    public List<string> ConsoleLogs { get; } = new();
    public List<string> NetworkLogs { get; } = new();
}

public class BrowserPanel : Border, IBrowserHost
{
    readonly AppSettings _settings;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal };
    readonly TextBox _urlBox = new() { FontSize = 12.5, Padding = new Thickness(8, 5, 8, 5) };
    readonly ProgressBar _loadingBar = new() { Height = 2, IsIndeterminate = true, Visibility = Visibility.Collapsed };
    readonly Grid _viewportSlot = new();
    readonly Grid _viewportHost = new();
    readonly ScrollViewer _viewportScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly Border _webFrame = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    readonly ComboBox _viewportBox = new() { Width = 105, FontSize = 11.5 };
    readonly TextBlock _zoomLabel = new() { Text = "100%", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
    readonly StackPanel _localServerBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 8, 4), Visibility = Visibility.Collapsed };
    readonly Border _devDrawer = new() { Height = 155, BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBox _devLogBox = new() { IsReadOnly = true, BorderThickness = new Thickness(0), FontFamily = Theme.Mono, FontSize = 11.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly List<BrowserTab> _tabs = new();
    readonly string _sessionUserDataDir;
    CoreWebView2Environment _sharedEnv;
    BrowserTab _active;
    bool _showDevDrawer;
    bool _devModeConsole = true;

    public bool IsFullscreen { get; private set; }
    public event Action FullscreenToggled;
    public event Action CloseRequested;

    public BrowserPanel(AppSettings settings)
    {
        _settings = settings;
        _sessionUserDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CinderCode", "WebView2",
            settings.Browser.IsolateSessions ? "session-" + Guid.NewGuid().ToString("N")[..8] : "default");

        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // tabs
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // nav bar
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // localhost chips
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // loading bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // webview
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // dev drawer

        // Row 0: Tabs
        var tabBar = new DockPanel { Margin = new Thickness(6, 4, 6, 4) };
        var tabActions = new StackPanel { Orientation = Orientation.Horizontal };
        tabActions.Children.Add(SmallBtn("＋", "New browser tab", () => CreateTab(_settings.Browser.Homepage)));
        tabActions.Children.Add(SmallBtn("⛶", "Toggle fullscreen", () => { IsFullscreen = !IsFullscreen; FullscreenToggled?.Invoke(); }));
        tabActions.Children.Add(SmallBtn("✕", "Close browser panel", () => CloseRequested?.Invoke()));
        DockPanel.SetDock(tabActions, Dock.Right);
        tabBar.Children.Add(tabActions);
        tabBar.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tabStrip });

        var tabBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = tabBar };
        tabBorder.SetResourceReference(BackgroundProperty, "SideBg");
        tabBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(tabBorder, 0);
        root.Children.Add(tabBorder);

        // Row 1: Address & Dev controls
        var nav = new DockPanel { Margin = new Thickness(6, 5, 6, 5) };
        var leftNav = new StackPanel { Orientation = Orientation.Horizontal };
        leftNav.Children.Add(SmallBtn("←", "Back", () => { if (_active?.View.CanGoBack == true) _active.View.GoBack(); }));
        leftNav.Children.Add(SmallBtn("→", "Forward", () => { if (_active?.View.CanGoForward == true) _active.View.GoForward(); }));
        leftNav.Children.Add(SmallBtn("↻", "Reload", () => _active?.View.Reload()));
        leftNav.Children.Add(SmallBtn("■", "Stop loading", () => _active?.View.CoreWebView2?.Stop()));
        leftNav.Children.Add(SmallBtn("⌂", "Homepage", () => NavigateActive(_settings.Browser.Homepage)));
        DockPanel.SetDock(leftNav, Dock.Left);

        var rightNav = new StackPanel { Orientation = Orientation.Horizontal };
        _viewportBox.Items.Add("Desktop");
        _viewportBox.Items.Add("Tablet");
        _viewportBox.Items.Add("Mobile");
        _viewportBox.Items.Add("Custom");
        _viewportBox.SelectedItem = _settings.Browser.DefaultViewport;
        if (_viewportBox.SelectedIndex < 0) _viewportBox.SelectedIndex = 0;
        _viewportBox.SelectionChanged += (_, _) => ApplyViewport();

        rightNav.Children.Add(SmallBtn("★", "Bookmark current page", ToggleBookmark));
        rightNav.Children.Add(SmallBtn("▾", "Bookmarks & History", ShowBookmarksAndHistory));
        rightNav.Children.Add(SmallBtn("−", "Zoom out", () => SetZoom((_active?.View.ZoomFactor ?? 1.0) - 0.1)));
        rightNav.Children.Add(_zoomLabel);
        rightNav.Children.Add(SmallBtn("+", "Zoom in", () => SetZoom((_active?.View.ZoomFactor ?? 1.0) + 0.1)));
        rightNav.Children.Add(_viewportBox);
        rightNav.Children.Add(SmallBtn("Console", "Toggle console & network drawer", () => { _showDevDrawer = !_showDevDrawer; _devDrawer.Visibility = _showDevDrawer ? Visibility.Visible : Visibility.Collapsed; RefreshDevLog(); }));
        rightNav.Children.Add(SmallBtn("DevTools", "Open Chromium DevTools", () => _active?.View.CoreWebView2?.OpenDevToolsWindow()));
        DockPanel.SetDock(rightNav, Dock.Right);

        _urlBox.Margin = new Thickness(6, 0, 6, 0);
        _urlBox.GotKeyboardFocus += (_, _) => _urlBox.SelectAll();
        _urlBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; NavigateActive(_urlBox.Text); } };
        nav.Children.Add(leftNav);
        nav.Children.Add(rightNav);
        nav.Children.Add(_urlBox);

        var navBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = nav };
        navBorder.SetResourceReference(BackgroundProperty, "Bg");
        navBorder.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(navBorder, 1);
        root.Children.Add(navBorder);

        // Row 2: Localhost detection bar
        Grid.SetRow(_localServerBar, 2);
        root.Children.Add(_localServerBar);

        // Row 3: Loading bar
        _loadingBar.SetResourceReference(Control.ForegroundProperty, "Accent");
        _loadingBar.SetResourceReference(Control.BackgroundProperty, "Card");
        Grid.SetRow(_loadingBar, 3);
        root.Children.Add(_loadingBar);

        // Row 4: Viewport container
        _webFrame.Child = _viewportHost;
        _viewportSlot.Children.Add(_webFrame);
        Grid.SetRow(_viewportSlot, 4);
        root.Children.Add(_viewportSlot);

        // Row 5: Console / Network drawer
        var devGrid = new Grid();
        devGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        devGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var devHdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 4, 8, 4) };
        devHdr.Children.Add(SmallBtn("Console", "Console messages", () => { _devModeConsole = true; RefreshDevLog(); }));
        devHdr.Children.Add(SmallBtn("Network", "Network responses", () => { _devModeConsole = false; RefreshDevLog(); }));
        devHdr.Children.Add(SmallBtn("Clear", "Clear logs", () => { _active?.ConsoleLogs.Clear(); _active?.NetworkLogs.Clear(); RefreshDevLog(); }));
        devHdr.Children.Add(SmallBtn("Scan localhost", "Detect running local dev servers", () => _ = ScanLocalServersAsync()));
        Grid.SetRow(devHdr, 0);
        _devLogBox.SetResourceReference(Control.BackgroundProperty, "EditorBg");
        _devLogBox.SetResourceReference(Control.ForegroundProperty, "Text");
        Grid.SetRow(_devLogBox, 1);
        devGrid.Children.Add(devHdr);
        devGrid.Children.Add(_devLogBox);

        _devDrawer.Child = devGrid;
        _devDrawer.SetResourceReference(BackgroundProperty, "SideBg");
        _devDrawer.SetResourceReference(BorderBrushProperty, "Border");
        Grid.SetRow(_devDrawer, 5);
        root.Children.Add(_devDrawer);

        Child = root;
        CreateTab(_settings.Browser.Homepage);
        if (_settings.Browser.AutoDetectLocalhost)
            _ = ScanLocalServersAsync();
    }

    static Button SmallBtn(string text, string tip, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(7, 3, 7, 3), FontSize = 11.5, Margin = new Thickness(2, 0, 2, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    async Task<CoreWebView2Environment> EnsureEnvAsync()
    {
        if (_sharedEnv != null) return _sharedEnv;
        Directory.CreateDirectory(_sessionUserDataDir);
        _sharedEnv = await CoreWebView2Environment.CreateAsync(null, _sessionUserDataDir);
        return _sharedEnv;
    }

    public BrowserTab CreateTab(string initialUrl)
    {
        var tab = new BrowserTab { Url = NormalizeUrl(initialUrl) };
        _tabs.Add(tab);
        SelectTab(tab);
        _ = InitTabAsync(tab);
        return tab;
    }

    async Task InitTabAsync(BrowserTab tab)
    {
        try
        {
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            var env = await EnsureEnvAsync();
            await tab.View.EnsureCoreWebView2Async(env);
            tab.Initialized = true;
            tab.ErrorOverlay = null;
            var core = tab.View.CoreWebView2;

            try
            {
                var bg = (Color)ColorConverter.ConvertFromString(ThemeManager.Current.Bg)!;
                tab.View.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
            }
            catch { }

            // Security isolation
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsStatusBarEnabled = true;

            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!string.IsNullOrWhiteSpace(e.Uri))
                    Dispatcher.BeginInvoke(() => CreateTab(e.Uri));
            };

            core.DocumentTitleChanged += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
                {
                    tab.Title = core.DocumentTitle;
                    RebuildTabs();
                }
            });

            core.SourceChanged += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                var src = core.Source ?? "";
                if (!string.IsNullOrEmpty(src) && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    tab.Url = src == "about:blank" ? "" : src;
                    if (_active == tab && !_urlBox.IsKeyboardFocused) _urlBox.Text = tab.Url;
                }
            });

            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri != null && e.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    return;
                if (!IsUrlAllowed(e.Uri, out var reason))
                {
                    e.Cancel = true;
                    tab.ConsoleLogs.Add($"[Blocked] {reason}: {e.Uri}");
                    if (_active == tab) RefreshDevLog();
                    return;
                }
                tab.IsLoading = true;
                if (_active == tab) _loadingBar.Visibility = Visibility.Visible;
            };

            core.NavigationCompleted += (_, e) =>
            {
                tab.IsLoading = false;
                var src = core.Source ?? tab.Url;
                if (!src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    tab.Url = src == "about:blank" ? "" : src;
                tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle)
                    ? (string.IsNullOrWhiteSpace(tab.Url) ? "New Tab" : tab.Url)
                    : core.DocumentTitle;
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    tab.ConsoleLogs.Add($"[Navigation Failed] {e.WebErrorStatus}: {tab.Url}");
                    if (_active == tab) RefreshDevLog();
                }
                if (!string.IsNullOrWhiteSpace(tab.Url) && tab.Url != "about:blank")
                {
                    _settings.Browser.History.Remove(tab.Url);
                    _settings.Browser.History.Insert(0, tab.Url);
                    if (_settings.Browser.History.Count > 50) _settings.Browser.History.RemoveAt(50);
                }
                if (_active == tab)
                {
                    _loadingBar.Visibility = Visibility.Collapsed;
                    if (!_urlBox.IsKeyboardFocused) _urlBox.Text = tab.Url;
                }
                RebuildTabs();
            };

            core.WebResourceResponseReceived += (_, e) =>
            {
                var line = $"[{e.Response.StatusCode}] {e.Request.Method} {e.Request.Uri}";
                tab.NetworkLogs.Add(line);
                if (tab.NetworkLogs.Count > 300) tab.NetworkLogs.RemoveAt(0);
                if (_active == tab && !_devModeConsole) Dispatcher.BeginInvoke(RefreshDevLog);
            };

            core.WebMessageReceived += (_, e) =>
            {
                try
                {
                    var msg = e.TryGetWebMessageAsString();
                    tab.ConsoleLogs.Add(msg);
                    if (tab.ConsoleLogs.Count > 300) tab.ConsoleLogs.RemoveAt(0);
                    if (_active == tab && _devModeConsole) Dispatcher.BeginInvoke(RefreshDevLog);
                }
                catch { }
            };

            await core.AddScriptToExecuteOnDocumentCreatedAsync("""
                (() => {
                    if (window.__cinderHooked) return;
                    window.__cinderHooked = true;
                    const send = (lvl, args) => {
                        try {
                            const txt = Array.from(args).map(a => typeof a === 'object' ? JSON.stringify(a) : String(a)).join(' ');
                            window.chrome.webview.postMessage('[' + lvl + '] ' + txt);
                        } catch {}
                    };
                    ['log','warn','error'].forEach(l => {
                        const orig = console[l];
                        console[l] = (...a) => { send(l.toUpperCase(), a); return orig.apply(console, a); };
                    });
                    window.addEventListener('error', e => send('UNCAUGHT', [e.message, e.filename + ':' + e.lineno]));
                })();
                """);

            tab.View.ZoomFactor = Math.Clamp(_settings.Browser.DefaultZoom, 0.5, 2.5);
            NavigateTabCore(tab, tab.Url);
        }
        catch (Exception ex)
        {
            tab.ConsoleLogs.Add("[WebView2 Error] " + ex.Message);
            tab.ErrorOverlay = BuildWebViewErrorPanel(tab, ex.Message);
            if (_active == tab)
            {
                SelectTab(tab);
                RefreshDevLog();
            }
        }
    }

    UIElement BuildWebViewErrorPanel(BrowserTab tab, string message)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420, Margin = new Thickness(24) };
        sp.Children.Add(new TextBlock { Text = "Browser could not start WebView2", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.Red, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) });
        sp.Children.Add(new TextBlock { Text = message, FontSize = 12.5, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 14) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var retry = new Button { Content = "Retry", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        retry.Click += (_, _) => { tab.ErrorOverlay = null; SelectTab(tab); _ = InitTabAsync(tab); };
        var dl = new Button { Content = "Download WebView2 Runtime", Padding = new Thickness(14, 6, 14, 6) };
        dl.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://developer.microsoft.com/en-us/microsoft-edge/webview2/") { UseShellExecute = true }); } catch { } };
        row.Children.Add(retry); row.Children.Add(dl);
        sp.Children.Add(row);
        return sp;
    }

    void NavigateTabCore(BrowserTab tab, string target)
    {
        var core = tab.View.CoreWebView2;
        if (core == null) return;
        if (string.IsNullOrWhiteSpace(target) || target == "about:blank")
        {
            tab.Title = "New Tab";
            tab.Url = "";
            if (_active == tab && !_urlBox.IsKeyboardFocused) _urlBox.Text = "";
            core.NavigateToString(BuildStartPageHtml());
            RebuildTabs();
        }
        else
        {
            core.Navigate(target);
        }
    }

    static string BuildStartPageHtml()
    {
        var t = ThemeManager.Current;
        return $$"""
        <!doctype html>
        <html>
        <head>
        <meta charset="utf-8">
        <title>New Tab</title>
        <style>
          * { box-sizing: border-box; font-family: "Segoe UI", system-ui, sans-serif; }
          body { margin: 0; min-height: 100vh; display: flex; flex-direction: column; align-items: center; justify-content: center; background: {{t.Bg}}; color: {{t.Text}}; padding: 24px; }
          .box { width: 100%; max-width: 520px; text-align: center; }
          h1 { font-size: 20px; font-weight: 600; margin: 0 0 14px; color: {{t.Text}}; }
          form { display: flex; gap: 8px; margin-bottom: 18px; }
          input { flex: 1; padding: 10px 14px; border-radius: 10px; border: 1px solid {{t.Border}}; background: {{t.Card}}; color: {{t.Text}}; font-size: 14px; outline: none; }
          input:focus { border-color: {{t.Accent}}; }
          button { padding: 10px 16px; border-radius: 10px; border: none; background: {{t.Accent}}; color: #fff; font-weight: 600; cursor: pointer; }
          .links { display: flex; flex-wrap: wrap; gap: 8px; justify-content: center; }
          a { padding: 7px 12px; border-radius: 8px; border: 1px solid {{t.Border}}; background: {{t.SideBg}}; color: {{t.Muted}}; text-decoration: none; font-size: 12.5px; }
          a:hover { color: {{t.Text}}; border-color: {{t.Accent}}; }
        </style>
        </head>
        <body>
          <div class="box">
            <h1>Cinder Browser</h1>
            <form action="https://www.google.com/search" method="GET">
              <input name="q" placeholder="Search Google or enter a URL above…" autofocus>
              <button type="submit">Go</button>
            </form>
            <div class="links">
              <a href="https://www.google.com">Google</a>
              <a href="https://github.com">GitHub</a>
              <a href="http://localhost:3000">localhost:3000</a>
              <a href="http://localhost:5173">localhost:5173</a>
              <a href="http://localhost:8080">localhost:8080</a>
            </div>
          </div>
        </body>
        </html>
        """;
    }

    bool IsUrlAllowed(string url, out string reason)
    {
        reason = "";
        if (string.IsNullOrWhiteSpace(url) || url == "about:blank") return true;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) { reason = "Invalid URL"; return false; }

        if (uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase) && _settings.Browser.BlockLocalFiles)
        {
            reason = "Local file:// access is disabled in Browser settings";
            return false;
        }
        if ((uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1") && !_settings.Browser.AllowLocalhost)
        {
            reason = "Localhost access is disabled in Browser settings";
            return false;
        }
        foreach (var dom in _settings.Browser.RestrictedDomains ?? new())
        {
            if (!string.IsNullOrWhiteSpace(dom) && url.Contains(dom.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                reason = $"Restricted pattern '{dom}'";
                return false;
            }
        }
        return true;
    }

    void SelectTab(BrowserTab tab)
    {
        _active = tab;
        _viewportHost.Children.Clear();
        _viewportHost.Children.Add(tab.ErrorOverlay ?? (UIElement)tab.View);
        _urlBox.Text = tab.Url == "about:blank" ? "" : tab.Url;
        _loadingBar.Visibility = tab.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _zoomLabel.Text = $"{(int)Math.Round(tab.View.ZoomFactor * 100)}%";
        ApplyViewport();
        RefreshDevLog();
        RebuildTabs();
    }

    void RebuildTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var t in _tabs)
        {
            var tab = t;
            bool act = tab == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(tab.Title) ? "New Tab" : tab.Title,
                FontSize = 12, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            });
            var close = new TextBlock { Text = "✕", FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            close.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseTab(tab); };
            sp.Children.Add(close);

            var b = new Border { Child = sp, Padding = new Thickness(9, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand };
            b.SetResourceReference(BackgroundProperty, act ? "Selected" : "Card");
            b.MouseLeftButtonUp += (_, _) => SelectTab(tab);
            _tabStrip.Children.Add(b);
        }
    }

    void CloseTab(BrowserTab tab)
    {
        _tabs.Remove(tab);
        try { tab.View.Dispose(); } catch { }
        if (_tabs.Count == 0) CreateTab(_settings.Browser.Homepage);
        else if (_active == tab) SelectTab(_tabs[0]);
        else RebuildTabs();
    }

    public void NavigateActive(string rawUrl)
    {
        if (_active == null) CreateTab(rawUrl);
        var url = NormalizeUrl(rawUrl);
        _active.Url = url == "about:blank" ? "" : url;
        _urlBox.Text = _active.Url;
        if (_active.Initialized && _active.View.CoreWebView2 != null)
            NavigateTabCore(_active, url);
    }

    static string NormalizeUrl(string raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0 || s == "about:blank") return "about:blank";
        if (s.Contains("://")) return s;
        if (s.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || s.StartsWith("127.0.0.1"))
            return "http://" + s;
        if (s.Contains(' ') || (!s.Contains('.') && !s.Contains(':')))
            return "https://www.google.com/search?q=" + Uri.EscapeDataString(s);
        return "https://" + s;
    }

    void SetZoom(double factor)
    {
        if (_active == null) return;
        factor = Math.Clamp(factor, 0.5, 2.5);
        _active.View.ZoomFactor = factor;
        _zoomLabel.Text = $"{(int)Math.Round(factor * 100)}%";
    }

    void ApplyViewport()
    {
        var mode = _viewportBox.SelectedItem?.ToString() ?? "Desktop";
        if (mode == "Desktop")
        {
            if (!ReferenceEquals(_viewportSlot.Children.Count > 0 ? _viewportSlot.Children[0] : null, _webFrame))
            {
                _viewportScroll.Content = null;
                _viewportSlot.Children.Clear();
                _viewportSlot.Children.Add(_webFrame);
            }
            _webFrame.Width = double.NaN;
            _webFrame.Height = double.NaN;
            _webFrame.HorizontalAlignment = HorizontalAlignment.Stretch;
            _webFrame.VerticalAlignment = VerticalAlignment.Stretch;
            _webFrame.BorderThickness = new Thickness(0);
        }
        else
        {
            if (!ReferenceEquals(_viewportSlot.Children.Count > 0 ? _viewportSlot.Children[0] : null, _viewportScroll))
            {
                _viewportSlot.Children.Clear();
                _viewportScroll.Content = _webFrame;
                _viewportSlot.Children.Add(_viewportScroll);
            }
            _viewportScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _viewportScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            (double w, double h) = mode switch
            {
                "Tablet" => (768, 1024),
                "Mobile" => (390, 844),
                _ => (Math.Clamp(_settings.Browser.CustomViewportWidth, 320, 3840), Math.Clamp(_settings.Browser.CustomViewportHeight, 240, 2160))
            };
            _webFrame.Width = w;
            _webFrame.Height = h;
            _webFrame.HorizontalAlignment = HorizontalAlignment.Center;
            _webFrame.VerticalAlignment = VerticalAlignment.Top;
            _webFrame.SetResourceReference(BorderBrushProperty, "Border");
            _webFrame.BorderThickness = new Thickness(1);
        }
    }

    void ToggleBookmark()
    {
        if (_active == null || string.IsNullOrWhiteSpace(_active.Url) || _active.Url == "about:blank") return;
        var existing = _settings.Browser.Bookmarks.FirstOrDefault(b => b.Url == _active.Url);
        if (existing != null) _settings.Browser.Bookmarks.Remove(existing);
        else _settings.Browser.Bookmarks.Add(new BookmarkItem { Title = _active.Title, Url = _active.Url });
        Storage.SaveSettings(_settings);
    }

    void ShowBookmarksAndHistory()
    {
        var cm = new ContextMenu();
        cm.Items.Add(new MenuItem { Header = "BOOKMARKS", IsEnabled = false });
        if (_settings.Browser.Bookmarks.Count == 0)
            cm.Items.Add(new MenuItem { Header = "(No bookmarks yet)", IsEnabled = false });
        foreach (var bm in _settings.Browser.Bookmarks)
        {
            var mi = new MenuItem { Header = string.IsNullOrWhiteSpace(bm.Title) ? bm.Url : bm.Title };
            var u = bm.Url;
            mi.Click += (_, _) => NavigateActive(u);
            cm.Items.Add(mi);
        }
        cm.Items.Add(new Separator());
        cm.Items.Add(new MenuItem { Header = "RECENT HISTORY", IsEnabled = false });
        foreach (var h in _settings.Browser.History.Take(10))
        {
            var mi = new MenuItem { Header = h };
            var u = h;
            mi.Click += (_, _) => NavigateActive(u);
            cm.Items.Add(mi);
        }
        cm.PlacementTarget = _urlBox;
        cm.Placement = PlacementMode.Bottom;
        cm.IsOpen = true;
    }

    void RefreshDevLog()
    {
        if (_active == null) return;
        _devLogBox.Text = _devModeConsole
            ? string.Join("\n", _active.ConsoleLogs)
            : string.Join("\n", _active.NetworkLogs);
        _devLogBox.ScrollToEnd();
    }

    public async Task ScanLocalServersAsync()
    {
        int[] ports = { 3000, 3001, 4173, 4200, 5000, 5173, 5174, 8000, 8080, 8081 };
        var open = new List<int>();
        foreach (var port in ports)
        {
            try
            {
                using var tcp = new TcpClient();
                using var cts = new CancellationTokenSource(120);
                await tcp.ConnectAsync("127.0.0.1", port, cts.Token);
                if (tcp.Connected) open.Add(port);
            }
            catch { }
        }
        await Dispatcher.InvokeAsync(() =>
        {
            _localServerBar.Children.Clear();
            if (open.Count == 0)
            {
                _localServerBar.Visibility = Visibility.Collapsed;
                return;
            }
            _localServerBar.Visibility = Visibility.Visible;
            var lbl = new TextBlock { Text = "Local servers:", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _localServerBar.Children.Add(lbl);
            foreach (var p in open)
            {
                var url = $"http://localhost:{p}";
                _localServerBar.Children.Add(SmallBtn($":{p}", $"Open {url}", () => NavigateActive(url)));
            }
        });
    }

    // ---- AI Agent Browser API ----
    public async Task<string> AgentNavigateAsync(string url)
    {
        var norm = NormalizeUrl(url);
        if (!IsUrlAllowed(norm, out var reason)) return "Blocked: " + reason;

        var tcs = new TaskCompletionSource<string>();
        await Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (_active == null) CreateTab(norm);
                for (int i = 0; i < 40 && !_active.Initialized; i++) await Task.Delay(100);
                if (!_active.Initialized) { tcs.TrySetResult("WebView2 failed to initialize."); return; }

                var navDone = new TaskCompletionSource<bool>();
                void Done(object s, CoreWebView2NavigationCompletedEventArgs e) => navDone.TrySetResult(e.IsSuccess);
                _active.View.CoreWebView2.NavigationCompleted += Done;
                try
                {
                    _active.View.CoreWebView2.Navigate(norm);
                    await Task.WhenAny(navDone.Task, Task.Delay(12000));
                }
                finally { _active.View.CoreWebView2.NavigationCompleted -= Done; }

                var title = _active.View.CoreWebView2.DocumentTitle;
                tcs.TrySetResult($"Navigated to {_active.View.CoreWebView2.Source} (title: \"{title}\")");
            }
            catch (Exception ex) { tcs.TrySetResult("Navigation error: " + ex.Message); }
        });
        return await tcs.Task;
    }

    public async Task<string> AgentInspectAsync(string selector)
    {
        return await EvalScriptAsync("""
            ((sel) => {
                const doc = document;
                const el = sel ? doc.querySelector(sel) : doc.body;
                if (!el) return JSON.stringify({ error: 'Element not found: ' + sel });
                const btns = Array.from(doc.querySelectorAll('button,a,input,select,textarea')).slice(0, 35).map(x => ({
                    tag: x.tagName.toLowerCase(),
                    id: x.id || '',
                    name: x.getAttribute('name') || '',
                    type: x.getAttribute('type') || '',
                    text: (x.innerText || x.value || x.placeholder || '').trim().slice(0, 60)
                }));
                return JSON.stringify({
                    url: location.href,
                    title: doc.title,
                    viewport: { w: window.innerWidth, h: window.innerHeight, scrollW: doc.documentElement.scrollWidth, scrollH: doc.documentElement.scrollHeight },
                    textPreview: (el.innerText || '').trim().slice(0, 3500),
                    interactiveElements: btns
                }, null, 2);
            })(
            """ + JsonSerializer.Serialize(selector ?? "") + ")");
    }

    public async Task<string> AgentClickAsync(string selector)
    {
        return await EvalScriptAsync("""
            ((sel) => {
                const el = document.querySelector(sel);
                if (!el) return 'Element not found: ' + sel;
                el.scrollIntoView({ block: 'center' });
                el.click();
                return 'Clicked ' + sel + ' (' + el.tagName.toLowerCase() + ')';
            })(
            """ + JsonSerializer.Serialize(selector ?? "") + ")");
    }

    public async Task<string> AgentTypeAsync(string selector, string text, bool submit)
    {
        return await EvalScriptAsync("""
            ((sel, val, sub) => {
                const el = document.querySelector(sel);
                if (!el) return 'Element not found: ' + sel;
                el.focus();
                el.value = val;
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
                if (sub && el.form) el.form.submit();
                return 'Typed into ' + sel;
            })(
            """ + $"{JsonSerializer.Serialize(selector ?? "")}, {JsonSerializer.Serialize(text ?? "")}, {(submit ? "true" : "false")})");
    }

    public async Task<string> AgentScreenshotAsync(string savePath)
    {
        var tcs = new TaskCompletionSource<string>();
        await Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (_active?.Initialized != true || _active.View.CoreWebView2 == null)
                {
                    tcs.TrySetResult("Browser tab not ready.");
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
                using var fs = File.Create(savePath);
                await _active.View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                tcs.TrySetResult($"Saved screenshot ({fs.Length:N0} bytes) to {savePath}");
            }
            catch (Exception ex) { tcs.TrySetResult("Screenshot failed: " + ex.Message); }
        });
        return await tcs.Task;
    }

    public string AgentConsoleAndNetwork(int limit = 40)
    {
        if (_active == null) return "(no active browser tab)";
        var c = string.Join("\n", _active.ConsoleLogs.TakeLast(limit));
        var n = string.Join("\n", _active.NetworkLogs.TakeLast(limit));
        return $"Console:\n{(c.Length > 0 ? c : "(none)")}\n\nNetwork:\n{(n.Length > 0 ? n : "(none)")}";
    }

    async Task<string> EvalScriptAsync(string js)
    {
        var tcs = new TaskCompletionSource<string>();
        await Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (_active?.Initialized != true || _active.View.CoreWebView2 == null)
                {
                    tcs.TrySetResult("Browser tab not initialized.");
                    return;
                }
                var raw = await _active.View.CoreWebView2.ExecuteScriptAsync(js);
                try { tcs.TrySetResult(JsonNode.Parse(raw)?.ToString() ?? raw); }
                catch { tcs.TrySetResult(raw); }
            }
            catch (Exception ex) { tcs.TrySetResult("Script error: " + ex.Message); }
        });
        return await tcs.Task;
    }

    public void DisposeAll()
    {
        foreach (var t in _tabs)
            try { t.View.Dispose(); } catch { }
    }
}
