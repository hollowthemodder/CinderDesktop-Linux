using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AgentCode.Llm;

namespace AgentCode;

/// <summary>Account / user menu popover opened from the bottom-left sidebar profile button.</summary>
public class UserMenuPopup
{
    readonly Popup _popup;
    readonly StackPanel _root = new();
    readonly FontFamily _icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    bool _showHelp;

    public UserMenuPopup(
        FrameworkElement anchor,
        AppSettings settings,
        Session session,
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
            double frac = Math.Clamp((double)used / limit, 0, 1);
            string pctStr = used == 0 ? "0%" : (frac >= 0.01 ? $"{frac * 100:0}%" : "<1%");

            // Header (clickable -> opens Profile / General settings)
            var hdrGrid = new Grid { Cursor = Cursors.Hand };
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition());
            hdrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = Theme.BuildAvatar(settings, 32, 13.5);
            avatar.Margin = new Thickness(0, 0, 10, 0);
            hdrGrid.Children.Add(avatar);

            var hdrInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            hdrInfo.Children.Add(new TextBlock
            {
                Text = settings.DisplayName(), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            hdrInfo.Children.Add(new TextBlock
            {
                Text = $"{p.Name} · {p.Model}", FontSize = 11.5, Foreground = Theme.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0)
            });
            Grid.SetColumn(hdrInfo, 1);
            hdrGrid.Children.Add(hdrInfo);

            var editLbl = new TextBlock { Text = "Edit", FontSize = 11.5, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(editLbl, 2);
            hdrGrid.Children.Add(editLbl);

            var hdrBtn = new Border { Child = hdrGrid, Padding = new Thickness(8, 7, 8, 7), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4) };
            Anim.Hover(hdrBtn, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
            hdrBtn.MouseLeftButtonUp += (_, _) => { Close(); openSettings(); };
            _root.Children.Add(hdrBtn);

            // Settings
            _root.Children.Add(Row("", "Settings", "Ctrl+,", () => { Close(); openSettings(); }));

            // Usage row with live mini ring + %
            _root.Children.Add(UsageRow(frac, pctStr, () => { Close(); openUsage(); }));

            // Effort cycle row
            var supported = ModelLimits.SupportedEfforts(p, p.Model);
            _root.Children.Add(Row("", "Effort", effLabel, () =>
            {
                if (supported.Count == 0) return;
                int idx = supported.FindIndex(o => o.Id == eff);
                var next = supported[(idx + 1) % supported.Count];
                setEffort(next.Id);
                Build();
            }, enabled: supported.Count > 0));

            // Auto-accept edits toggle
            _root.Children.Add(Row("", "Auto-accept edits", settings.AutoAcceptEdits ? "On" : "Off", () =>
            {
                toggleAutoAccept();
                Build();
            }, accentRight: settings.AutoAcceptEdits));

            _root.Children.Add(Sep());

            // Sessions & Help
            _root.Children.Add(Row("", "Sessions folder", null, () => { Close(); openSessionsFolder(); }));
            _root.Children.Add(Row("", "Help & shortcuts", _showHelp ? "▾" : "›", () =>
            {
                _showHelp = !_showHelp;
                Build();
            }));

            if (_showHelp)
            {
                var help = new StackPanel { Margin = new Thickness(12, 4, 12, 6) };
                void KeyRow(string k, string desc)
                {
                    var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var kt = new TextBlock { Text = k, FontFamily = Theme.Mono, FontSize = 11, Foreground = Theme.B("#CCCCCC") };
                    DockPanel.SetDock(kt, Dock.Right);
                    dp.Children.Add(kt);
                    dp.Children.Add(new TextBlock { Text = desc, FontSize = 11.5, Foreground = Theme.Muted });
                    help.Children.Add(dp);
                }
                KeyRow("Enter", "Send message");
                KeyRow("Shift+Enter", "New line");
                KeyRow("Esc", "Stop response");
                KeyRow("Ctrl+,", "Open settings");
                KeyRow("Ctrl+N", "New session");
                _root.Children.Add(new Border
                {
                    Background = Theme.B("#1C1C1C"), BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Margin = new Thickness(6, 2, 6, 4), Child = help
                });
            }

            _root.Children.Add(Sep());

            // New session & Quit
            _root.Children.Add(Row("", "New session", "Ctrl+N", () => { Close(); newSession(); }));
            _root.Children.Add(Row("", "Quit Cinder Code", null, () => { Close(); quit(); }));
        }

        Build();

        var card = new Border
        {
            Width = 268, Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(5), Child = _root, Focusable = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
        };
        TextElement.SetForeground(card, Theme.Text);
        TextElement.SetFontFamily(card, new FontFamily("Segoe UI"));
        card.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };

        var host = new Border { Padding = new Thickness(16, 16, 16, 6), Background = null, Child = card };
        _popup = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None, Child = host, HorizontalOffset = -16, VerticalOffset = 2
        };
        _popup.Opened += (_, _) => { Anim.PopIn(card); card.Focus(); };
        _popup.IsOpen = true;
    }

    void Close() => _popup.IsOpen = false;

    static Border Sep() => new() { Height = 1, Background = Theme.Border, Margin = new Thickness(6, 4, 6, 4) };

    UIElement Row(string glyph, string text, string rightText, Action click, bool enabled = true, bool accentRight = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var ico = new TextBlock
        {
            Text = glyph, FontFamily = _icons, FontSize = 13.5,
            Foreground = enabled ? Theme.Muted : Theme.B("#555555"),
            VerticalAlignment = VerticalAlignment.Center
        };
        g.Children.Add(ico);

        var lbl = new TextBlock
        {
            Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center,
            Foreground = enabled ? Theme.Text : Theme.Muted
        };
        Grid.SetColumn(lbl, 1);
        g.Children.Add(lbl);

        if (!string.IsNullOrEmpty(rightText))
        {
            var rt = new TextBlock
            {
                Text = rightText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = accentRight ? Theme.Accent : Theme.Muted,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(rt, 2);
            g.Children.Add(rt);
        }

        var b = new Border
        {
            Child = g, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8),
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow
        };
        if (enabled)
        {
            Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
            b.MouseLeftButtonUp += (_, _) => click();
        }
        return b;
    }

    UIElement UsageRow(double frac, string pctText, Action click)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        const double unit = 18.85; // pi * 12 / 2
        var ring = new Grid { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = Theme.B("#3E3E3E"), StrokeThickness = 2 });
        if (frac > 0)
        {
            var arc = new Ellipse
            {
                Width = 14, Height = 14,
                Stroke = frac >= 0.90 ? Theme.Red : frac >= 0.75 ? Theme.B("#E5A93B") : Theme.B("#5B9BD5"),
                StrokeThickness = 2, StrokeDashCap = PenLineCap.Round,
                StrokeDashArray = new DoubleCollection { Math.Max(frac, 0.08) * unit, unit * 2 },
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(-90)
            };
            ring.Children.Add(arc);
        }
        g.Children.Add(ring);

        var lbl = new TextBlock { Text = "Usage", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(lbl, 1);
        g.Children.Add(lbl);

        var rt = new TextBlock { Text = pctText, FontSize = 12, Foreground = Theme.Muted, FontFamily = Theme.Mono, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rt, 2);
        g.Children.Add(rt);

        var b = new Border { Child = g, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        Anim.Hover(b, Color.FromRgb(0x33, 0x33, 0x33), Colors.Transparent);
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }
}
