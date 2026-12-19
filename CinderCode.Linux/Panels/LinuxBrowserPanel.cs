using System.Diagnostics;
using System.Net.Http;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AgentCode.Panels;

public sealed class LinuxBrowserTab
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..6];
    public string Title { get; set; } = "New Tab";
    public string Url { get; set; } = "";
    public string Html { get; set; } = "";
    public string Status { get; set; } = "Ready";
    public List<string> History { get; } = new();
    public int HistIdx { get; set; } = -1;
}

/// <summary>Built-in Linux HTTP/DOM Inspector & Localhost previewer (Avalonia doesn't bundle Chromium; launches external browser when requested).</summary>
public sealed class LinuxBrowserPanel : Border, IBrowserHost
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly AppSettings _settings;
    readonly StackPanel _tabStrip = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    readonly TextBox _urlBox = new() { FontSize = 12.5, Watermark = "http://localhost:3000 or https://…" };
    readonly StackPanel _localServers = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    readonly TextBlock _pageTitle = new() { FontSize = 14, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _statusText = new() { FontSize = 11.5, Foreground = CTheme.Muted };
    readonly TextBox _bodyView = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = CTheme.Mono, FontSize = 12, BorderThickness = new Thickness(0) };
    readonly Border _devDrawer;
    readonly TextBox _devLog = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = CTheme.Mono, FontSize = 11, BorderThickness = new Thickness(0), Height = 110 };
    readonly List<LinuxBrowserTab> _tabs = new();
    readonly List<string> _console = new();
    LinuxBrowserTab _active;
    CancellationTokenSource _navCts;

    public event Action CloseRequested;
    public event Action FullscreenToggled;

    public LinuxBrowserPanel(AppSettings settings)
    {
        _settings = settings;
        CTheme.Bind(this, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(this, Border.BorderBrushProperty, "Border");
        BorderThickness = new Thickness(1, 0, 0, 0);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto"), Margin = new Thickness(8) };

        // Tab strip
        var tabRow = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var newTabBtn = Btn("+ Tab", () => CreateTab(null));
        DockPanel.SetDock(newTabBtn, Dock.Right);
        tabRow.Children.Add(newTabBtn);
        tabRow.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = _tabStrip });
        Grid.SetRow(tabRow, 0); root.Children.Add(tabRow);

        // Navigation bar
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto,Auto,Auto,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        bar.Children.Add(Btn("←", () => { if (_active != null && _active.HistIdx > 0) _ = NavigateAsync(_active.History[--_active.HistIdx], push: false); }));
        var fwd = Btn("→", () => { if (_active != null && _active.HistIdx + 1 < _active.History.Count) _ = NavigateAsync(_active.History[++_active.HistIdx], push: false); });
        Grid.SetColumn(fwd, 1); bar.Children.Add(fwd);
        var rel = Btn("↻", () => _ = NavigateAsync(_urlBox.Text, push: false));
        Grid.SetColumn(rel, 2); bar.Children.Add(rel);
        var stop = Btn("■", () => { try { _navCts?.Cancel(); } catch { } _statusText.Text = "Stopped"; });
        Grid.SetColumn(stop, 3); bar.Children.Add(stop);
        var home = Btn("⌂", () => { if (!string.IsNullOrWhiteSpace(_settings.Browser.Homepage)) _ = NavigateAsync(_settings.Browser.Homepage); });
        Grid.SetColumn(home, 4); bar.Children.Add(home);

        _urlBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = NavigateAsync(_urlBox.Text); };
        Grid.SetColumn(_urlBox, 5); bar.Children.Add(_urlBox);

        var star = Btn("★", ToggleBookmark);
        Grid.SetColumn(star, 6); bar.Children.Add(star);
        var devBtn = Btn("Console", () => _devDrawer.IsVisible = !_devDrawer.IsVisible);
        Grid.SetColumn(devBtn, 7); bar.Children.Add(devBtn);
        var ext = Btn("Open External", () => OpenExternal(_urlBox.Text));
        Grid.SetColumn(ext, 8); bar.Children.Add(ext);
        var fs = Btn("⛶", () => FullscreenToggled?.Invoke());
        Grid.SetColumn(fs, 9); bar.Children.Add(fs);
        Grid.SetRow(bar, 1); root.Children.Add(bar);

        // Localhost / close row
        var devRow = new DockPanel();
        var cls = Btn("✕", () => CloseRequested?.Invoke());
        DockPanel.SetDock(cls, Dock.Right);
        devRow.Children.Add(cls);
        var scanBtn = Btn("Detect Localhost", DetectLocalServers);
        DockPanel.SetDock(scanBtn, Dock.Left);
        devRow.Children.Add(scanBtn);
        devRow.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _localServers, Margin = new Thickness(6, 0, 6, 0)
        });
        Grid.SetRow(devRow, 2); root.Children.Add(devRow);

        var meta = new StackPanel { Spacing = 2, Margin = new Thickness(2, 4) };
        meta.Children.Add(_pageTitle);
        meta.Children.Add(_statusText);
        Grid.SetRow(meta, 3); root.Children.Add(meta);

        CTheme.Bind(_bodyView, TextBox.BackgroundProperty, "EditorBg");
        var bodyWrap = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = _bodyView };
        CTheme.Bind(bodyWrap, Border.BorderBrushProperty, "Border");
        Grid.SetRow(bodyWrap, 4); root.Children.Add(bodyWrap);

        CTheme.Bind(_devLog, TextBox.BackgroundProperty, "TerminalBg");
        _devDrawer = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 6, 0, 0),
            IsVisible = false, Child = _devLog
        };
        CTheme.Bind(_devDrawer, Border.BorderBrushProperty, "Border");
        Grid.SetRow(_devDrawer, 5); root.Children.Add(_devDrawer);

        CreateTab(_settings.Browser.Homepage);
        if (_settings.Browser.AutoDetectLocalhost) DetectLocalServers();
        Child = root;
    }

    public void CreateTab(string initialUrl)
    {
        var tab = new LinuxBrowserTab();
        _tabs.Add(tab);
        SwitchTab(tab);
        if (!string.IsNullOrWhiteSpace(initialUrl) && !initialUrl.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            _ = NavigateAsync(initialUrl);
        else
        {
            _pageTitle.Text = "Linux Web & DOM Inspector";
            _statusText.Text = "Enter a URL or click Detect Localhost. External rendering opens via xdg-open.";
            _bodyView.Text = "";
        }
    }

    void SwitchTab(LinuxBrowserTab tab)
    {
        _active = tab;
        _urlBox.Text = tab.Url;
        _pageTitle.Text = tab.Title;
        _statusText.Text = tab.Status;
        RenderBody(tab.Html);
        RebuildTabs();
    }

    void RebuildTabs()
    {
        _tabStrip.Children.Clear();
        foreach (var t in _tabs.ToList())
        {
            var tab = t;
            bool cur = tab == _active;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            sp.Children.Add(new TextBlock { Text = tab.Title, FontSize = 11, MaxWidth = 110, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (_tabs.Count > 1)
            {
                var x = new Button { Content = "✕", FontSize = 9.5, Padding = new Thickness(3, 0), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
                x.Click += (_, e) =>
                {
                    e.Handled = true;
                    _tabs.Remove(tab);
                    if (_active == tab) SwitchTab(_tabs.Last());
                    else RebuildTabs();
                };
                sp.Children.Add(x);
            }
            var b = new Button { Content = sp, Padding = new Thickness(8, 2), Background = cur ? CTheme.Selected : Brushes.Transparent };
            b.Click += (_, _) => SwitchTab(tab);
            _tabStrip.Children.Add(b);
        }
    }

    static Button Btn(string t, Action click)
    {
        var b = new Button { Content = t, FontSize = 11.5, Padding = new Thickness(8, 3) };
        b.Click += (_, _) => click();
        return b;
    }

    void ToggleBookmark()
    {
        var u = (_urlBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(u)) return;
        _settings.Browser.Bookmarks ??= new List<BookmarkItem>();
        var existing = _settings.Browser.Bookmarks.FirstOrDefault(b => string.Equals(b.Url, u, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            _settings.Browser.Bookmarks.Remove(existing);
            _statusText.Text = "Bookmark removed";
        }
        else
        {
            _settings.Browser.Bookmarks.Add(new BookmarkItem { Url = u, Title = _active?.Title ?? u });
            _statusText.Text = "Bookmarked " + u;
        }
        Storage.SaveSettings(_settings);
    }

    bool IsUrlAllowed(string url, out string reason)
    {
        reason = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) { reason = "Invalid URL"; return false; }
        if (_settings.Browser.BlockLocalFiles && uri.Scheme.Equals("file", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Blocked by setting: BlockLocalFiles is enabled.";
            return false;
        }
        bool isLocal = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1" || uri.Host == "::1";
        if (!_settings.Browser.AllowLocalhost && isLocal)
        {
            reason = "Blocked by setting: AllowLocalhost is disabled.";
            return false;
        }
        if (_settings.Browser.RestrictedDomains != null)
        {
            foreach (var d in _settings.Browser.RestrictedDomains)
            {
                if (!string.IsNullOrWhiteSpace(d) && uri.Host.Contains(d.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    reason = $"Blocked domain: {uri.Host}";
                    return false;
                }
            }
        }
        return true;
    }

    void DetectLocalServers()
    {
        _localServers.Children.Clear();
        try
        {
            var ports = new SortedSet<int>();
            foreach (var file in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
            {
                if (!File.Exists(file)) continue;
                foreach (var line in File.ReadLines(file).Skip(1))
                {
                    var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 4 || parts[3] != "0A") continue;
                    var hexPort = parts[1].Split(':').LastOrDefault();
                    if (int.TryParse(hexPort, System.Globalization.NumberStyles.HexNumber, null, out int p) && p is >= 1024 and <= 65000)
                        ports.Add(p);
                }
            }
            foreach (var p in ports.Take(8))
            {
                var url = $"http://localhost:{p}";
                _localServers.Children.Add(Btn($":{p}", () => _ = NavigateAsync(url)));
            }
            if (ports.Count == 0)
                _localServers.Children.Add(new TextBlock { Text = "No local dev ports listening", FontSize = 11.5, Foreground = CTheme.Muted, VerticalAlignment = VerticalAlignment.Center });
        }
        catch { }
    }

    void RenderBody(string html)
    {
        if (string.IsNullOrEmpty(html)) { _bodyView.Text = ""; return; }
        var stripped = Regex.Replace(html, @"<(script|style)[^>]*>[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
        var text = System.Net.WebUtility.HtmlDecode(Regex.Replace(stripped, @"<[^>]+>", " "));
        text = Regex.Replace(text, @"[ \t]{2,}", " ").Trim();
        _bodyView.Text = $"=== TEXT PREVIEW ===\n{(text.Length > 4000 ? text[..4000] + "\n…" : text)}\n\n=== HTML SOURCE (HEAD) ===\n{(html.Length > 4000 ? html[..4000] : html)}";
    }

    async Task NavigateAsync(string rawUrl, bool push = true)
    {
        var url = (rawUrl ?? "").Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!url.Contains("://")) url = url.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ? "http://" + url : "https://" + url;

        if (!IsUrlAllowed(url, out var blockReason))
        {
            _statusText.Text = blockReason;
            _console.Add($"[BLOCKED] {url}: {blockReason}");
            _devLog.Text = string.Join("\n", _console.TakeLast(50));
            return;
        }

        _urlBox.Text = url;
        var tab = _active;
        if (tab != null)
        {
            tab.Url = url;
            if (push)
            {
                if (tab.HistIdx + 1 < tab.History.Count) tab.History.RemoveRange(tab.HistIdx + 1, tab.History.Count - tab.HistIdx - 1);
                tab.History.Add(url);
                tab.HistIdx = tab.History.Count - 1;
            }
        }

        _settings.Browser.History ??= new List<string>();
        if (!_settings.Browser.History.Contains(url)) { _settings.Browser.History.Add(url); if (_settings.Browser.History.Count > 100) _settings.Browser.History.RemoveAt(0); }

        try { _navCts?.Cancel(); } catch { }
        _navCts = new CancellationTokenSource();
        _statusText.Text = $"Fetching {url}…";
        try
        {
            var res = await Http.GetAsync(url, _navCts.Token);
            var html = await res.Content.ReadAsStringAsync(_navCts.Token);
            var tm = Regex.Match(html, @"<title[^>]*>([\s\S]*?)</title>", RegexOptions.IgnoreCase);
            var title = tm.Success ? System.Net.WebUtility.HtmlDecode(tm.Groups[1].Value.Trim()) : url;
            var st = $"{(int)res.StatusCode} {res.ReasonPhrase} · {html.Length:N0} bytes · {res.Content.Headers.ContentType}";
            if (tab != null) { tab.Html = html; tab.Title = title; tab.Status = st; }
            _pageTitle.Text = title;
            _statusText.Text = st;
            RenderBody(html);
            RebuildTabs();
            _console.Add($"[HTTP {(int)res.StatusCode}] {url}");
        }
        catch (OperationCanceledException) { _statusText.Text = "Cancelled"; }
        catch (Exception ex)
        {
            _statusText.Text = "Error: " + ex.Message;
            _console.Add($"[ERR] {url}: {ex.Message}");
        }
        _devLog.Text = string.Join("\n", _console.TakeLast(50));
    }

    static void OpenExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo("xdg-open", url.Trim()) { UseShellExecute = false }); }
        catch { }
    }

    public async Task<string> AgentNavigateAsync(string url)
    {
        await Dispatcher.UIThread.InvokeAsync(async () => await NavigateAsync(url));
        return _statusText.Text ?? "Navigated";
    }

    public Task<string> AgentInspectAsync(string selector)
    {
        var html = _active?.Html ?? "";
        if (string.IsNullOrEmpty(html)) return Task.FromResult("No page loaded.");
        if (!string.IsNullOrWhiteSpace(selector))
        {
            var tag = selector.Trim().TrimStart('.', '#');
            var matches = Regex.Matches(html, $@"<[^>]*{Regex.Escape(tag)}[^>]*>[\s\S]*?</[^>]+>", RegexOptions.IgnoreCase)
                .Cast<Match>().Take(12).Select(m => m.Value.Length > 400 ? m.Value[..400] + "…" : m.Value).ToList();
            if (matches.Count > 0) return Task.FromResult(string.Join("\n---\n", matches));
        }
        var links = Regex.Matches(html, @"<(?:a|button|input)[^>]*>", RegexOptions.IgnoreCase)
            .Cast<Match>().Take(30).Select(m => m.Value).ToList();
        var summary = $"URL: {_active?.Url}\nTitle: {_active?.Title}\nInteractive elements ({links.Count}):\n{string.Join("\n", links)}\n\nHTML:\n{(html.Length > 4000 ? html[..4000] : html)}";
        return Task.FromResult(summary);
    }

    public Task<string> AgentClickAsync(string selector) => Task.FromResult("Headless DOM click requires Chromium/Playwright on Linux; HTTP DOM inspect is active.");
    public Task<string> AgentTypeAsync(string selector, string text, bool submit) => Task.FromResult("Headless DOM input requires Chromium/Playwright on Linux; HTTP DOM inspect is active.");
    public Task<string> AgentScreenshotAsync(string savePath) => Task.FromResult("Live visual screenshot capture requires WebView/Chromium; HTML source preview is loaded.");
    public string AgentConsoleAndNetwork(int limit = 40) => _console.Count == 0 ? "(no browser events yet)" : string.Join("\n", _console.TakeLast(limit));
    public void DisposeAll() { try { _navCts?.Cancel(); _navCts?.Dispose(); } catch { } }
}
