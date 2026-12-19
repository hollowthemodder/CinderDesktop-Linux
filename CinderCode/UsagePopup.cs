using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AgentCode.Llm;

namespace AgentCode;

/// <summary>Animated popup showing context window fill, session token usage, and API rate-limit / quota info.</summary>
public class UsagePopup
{
    readonly Popup _popup;
    readonly StackPanel _root = new() { Margin = new Thickness(12, 10, 12, 12) };
    readonly StackPanel _quotaHost = new();
    readonly ProviderProfile _provider;
    readonly Session _session;
    readonly AppSettings _settings;
    readonly Func<Task> _onCompact;
    CancellationTokenSource _cts;

    public bool IsOpen => _popup?.IsOpen == true;

    public UsagePopup(FrameworkElement anchor, ProviderProfile provider, Session session, AppSettings settings = null, Func<Task> onCompact = null)
    {
        _provider = provider;
        _session = session;
        _settings = settings;
        _onCompact = onCompact;

        var card = new Border
        {
            Width = 340, Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = _root, Focusable = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
        };
        TextElement.SetForeground(card, Theme.Text);
        TextElement.SetFontFamily(card, new FontFamily("Segoe UI"));
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { _popup.IsOpen = false; e.Handled = true; } };

        Rebuild();

        var host = new Border { Padding = new Thickness(16, 16, 16, 6), Child = card };
        _popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None, Child = host
        };

        void OnLedgerUpdated() => card.Dispatcher.BeginInvoke(() => { if (_popup.IsOpen) Rebuild(); });
        _popup.Opened += (_, _) =>
        {
            UsageLedger.Updated += OnLedgerUpdated;
            Anim.PopIn(card);
            card.Focus();
            _ = LoadLiveQuotaAsync();
        };
        _popup.Closed += (_, _) =>
        {
            UsageLedger.Updated -= OnLedgerUpdated;
            _cts?.Cancel();
        };

        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _popup.HorizontalOffset = anchor.ActualWidth - host.DesiredSize.Width + 16;
        _popup.VerticalOffset = 2;
        _popup.IsOpen = true;
    }

    public void Refresh()
    {
        if (_popup.IsOpen) _root.Dispatcher.BeginInvoke(Rebuild);
    }

    void Rebuild()
    {
        _root.Children.Clear();
        var provider = _settings?.Active() ?? _provider;
        var session = _session;

        // Header
        var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var modelPill = new Border
        {
            Background = Theme.B("#1E1E1E"), BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 2, 8, 3), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = provider.Model, FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Muted, MaxWidth = 175, TextTrimming = TextTrimming.CharacterEllipsis }
        };
        DockPanel.SetDock(modelPill, Dock.Right);
        hdr.Children.Add(modelPill);
        hdr.Children.Add(new TextBlock { Text = "Model usage", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _root.Children.Add(hdr);

        // Context window section
        int limit = _settings?.GetModelTuning(provider.Model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(provider, provider.Model);
        long ctxUsed = EstimateContextTokens(session);
        bool live = session.LastContextTokens > 0;
        double frac = Math.Clamp((double)ctxUsed / limit, 0, 1);
        Brush barColor = frac >= 0.90 ? Theme.Red : frac >= 0.75 ? Theme.B("#E5A93B") : Theme.Accent;

        var ctxHeader = new DockPanel { Margin = new Thickness(0, 2, 0, 5) };
        var pctText = new TextBlock
        {
            Text = $"{ModelLimits.FormatTokens(ctxUsed)} / {ModelLimits.FormatTokens(limit)} ({frac * 100:0.#}%)",
            FontFamily = Theme.Mono, FontSize = 12, Foreground = Theme.Text
        };
        DockPanel.SetDock(pctText, Dock.Right);
        ctxHeader.Children.Add(pctText);
        ctxHeader.Children.Add(new TextBlock { Text = "Context window", FontSize = 12.5, Foreground = Theme.Muted });
        _root.Children.Add(ctxHeader);

        _root.Children.Add(ProgressBar(frac, barColor));

        var subRow = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
        if (_onCompact != null && session.Messages.Count >= 3)
        {
            var compactLink = new TextBlock
            {
                Text = "Compact now", FontSize = 11.5, Foreground = Theme.Accent, Cursor = Cursors.Hand,
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            compactLink.MouseLeftButtonUp += async (_, _) =>
            {
                try
                {
                    compactLink.Text = "Compacting…";
                    compactLink.IsEnabled = false;
                    await _onCompact();
                }
                catch { }
                finally { if (_popup.IsOpen) Rebuild(); }
            };
            DockPanel.SetDock(compactLink, Dock.Right);
            subRow.Children.Add(compactLink);
        }
        subRow.Children.Add(new TextBlock
        {
            Text = live ? "Measured from last API / compact" : (ctxUsed == 0 ? "Empty session" : "Estimated (~4 chars/token)"),
            FontSize = 11.5, Foreground = Theme.B("#6E6E6E"), VerticalAlignment = VerticalAlignment.Center
        });
        _root.Children.Add(subRow);

        _root.Children.Add(Sep());

        // Session tokens
        _root.Children.Add(new TextBlock { Text = "Session totals", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, Margin = new Thickness(0, 6, 0, 6) });
        long total = session.TotalInputTokens + session.TotalOutputTokens;
        if (session.ApiCalls > 0 || total > 0)
        {
            _root.Children.Add(StatRow("Input tokens", session.TotalInputTokens.ToString("N0")));
            _root.Children.Add(StatRow("Output tokens", session.TotalOutputTokens.ToString("N0")));
            if (session.TotalCachedTokens > 0)
                _root.Children.Add(StatRow("Cached tokens", session.TotalCachedTokens.ToString("N0")));
            _root.Children.Add(StatRow("Total tokens", $"{total:N0} ({session.ApiCalls} {(session.ApiCalls == 1 ? "call" : "calls")})", bold: true));
        }
        else
        {
            _root.Children.Add(new TextBlock { Text = "No API calls recorded in this session yet.", FontSize = 12, Foreground = Theme.B("#757575"), Margin = new Thickness(0, 0, 0, 4) });
        }

        // Rate limits & account quota
        _root.Children.Add(Sep());
        _root.Children.Add(new TextBlock { Text = "Provider quota & rate limits", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, Margin = new Thickness(0, 6, 0, 6) });
        PopulateQuota(session);
        _root.Children.Add(_quotaHost);
    }

    public static long EstimateContextTokens(Session session)
    {
        if (session == null) return 0;
        if (session.LastContextTokens > 0) return session.LastContextTokens;
        long chars = session.Messages.Sum(m => (long)m.Text.Length + m.Calls.Sum(c => c.ArgsJson.Length));
        return chars == 0 ? 0 : Math.Max(1, chars / 4);
    }

    void PopulateQuota(Session session, AccountQuotaInfo account = null, string statusNote = null)
    {
        _quotaHost.Children.Clear();
        var rl = session.LastRateLimits;
        bool hasAny = false;

        if (rl?.RateLimitRequestsRemaining != null)
        {
            hasAny = true;
            var lim = rl.RateLimitRequestsLimit?.ToString("N0") ?? "?";
            _quotaHost.Children.Add(StatRow("Requests left", $"{rl.RateLimitRequestsRemaining:N0} / {lim}"));
        }
        if (rl?.RateLimitTokensRemaining != null)
        {
            hasAny = true;
            var rem = ModelLimits.FormatTokens(rl.RateLimitTokensRemaining.Value);
            var lim = rl.RateLimitTokensLimit.HasValue ? ModelLimits.FormatTokens(rl.RateLimitTokensLimit.Value) : "?";
            _quotaHost.Children.Add(StatRow("Tokens/min left", $"{rem} / {lim}"));
        }
        if (account != null)
        {
            hasAny = true;
            _quotaHost.Children.Add(StatRow(account.Label, account.PrimaryText, bold: true));
            if (account.UsedFraction.HasValue)
            {
                var pBar = ProgressBar(account.UsedFraction.Value, Theme.Accent);
                pBar.Margin = new Thickness(0, 3, 0, 5);
                _quotaHost.Children.Add(pBar);
            }
            if (!string.IsNullOrEmpty(account.SecondaryText))
                _quotaHost.Children.Add(new TextBlock { Text = account.SecondaryText, FontSize = 11.5, Foreground = Theme.Muted, Margin = new Thickness(0, 0, 0, 2) });
        }
        if (!hasAny)
        {
            _quotaHost.Children.Add(new TextBlock
            {
                Text = statusNote ?? "This provider doesn't expose account quota headers via API.",
                FontSize = 12, Foreground = Theme.B("#757575"), TextWrapping = TextWrapping.Wrap
            });
        }
    }

    async Task LoadLiveQuotaAsync()
    {
        var baseUrl = (_provider.BaseUrl ?? "").ToLowerInvariant();
        if (!baseUrl.Contains("openrouter.ai") && !baseUrl.Contains("api.deepseek.com")) return;
        try
        {
            _cts = new CancellationTokenSource();
            var info = await ModelLimits.FetchAccountQuotaAsync(_provider, _cts.Token);
            if (info != null && _popup.IsOpen)
                PopulateQuota(_session, info);
        }
        catch { }
    }

    static Border ProgressBar(double frac, Brush fill)
    {
        var track = new Border { Height = 6, Background = Theme.B("#171717"), CornerRadius = new CornerRadius(3), ClipToBounds = true };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.0001), GridUnitType.Star) });
        if (frac > 0)
        {
            var bar = new Border { Background = fill, CornerRadius = new CornerRadius(3) };
            Grid.SetColumn(bar, 0);
            grid.Children.Add(bar);
        }
        track.Child = grid;
        return track;
    }

    static Border Sep() => new() { Height = 1, Background = Theme.Border, Margin = new Thickness(0, 4, 0, 2) };

    static DockPanel StatRow(string label, string value, bool bold = false)
    {
        var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        var val = new TextBlock
        {
            Text = value, FontFamily = Theme.Mono, FontSize = 12,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = bold ? Theme.Text : Theme.B("#CCCCCC")
        };
        DockPanel.SetDock(val, Dock.Right);
        dp.Children.Add(val);
        dp.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Foreground = Theme.Muted });
        return dp;
    }
}
