using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace AgentCode;

public record SettingSearchItem(string SectionKey, string SectionTitle, string Name, string Description, FrameworkElement Target);

public class SettingsPageBuilder
{
    public List<SettingSearchItem> SearchIndex { get; } = new();
    public Action OnDirty { get; set; }
    public Func<Window> OwnerWindow { get; set; }

    public StackPanel CreatePage(string key, string title, string subtitle, Action onResetSection = null)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };
        var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        if (onResetSection != null)
        {
            var rst = new Button { Content = "Reset section", FontSize = 12, Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Top };
            rst.Click += (_, _) => onResetSection();
            DockPanel.SetDock(rst, Dock.Right);
            hdr.Children.Add(rst);
        }
        var tStack = new StackPanel();
        tStack.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var sub = new TextBlock { Text = subtitle, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            tStack.Children.Add(sub);
        }
        hdr.Children.Add(tStack);
        sp.Children.Add(hdr);
        return sp;
    }

    public Border Group(string title, string desc, params UIElement[] rows)
    {
        var inner = new StackPanel();
        if (!string.IsNullOrWhiteSpace(title))
        {
            var t = new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, string.IsNullOrWhiteSpace(desc) ? 8 : 2) };
            inner.Children.Add(t);
        }
        if (!string.IsNullOrWhiteSpace(desc))
        {
            var d = new TextBlock { Text = desc, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            inner.Children.Add(d);
        }
        for (int i = 0; i < rows.Length; i++)
        {
            inner.Children.Add(rows[i]);
            if (i < rows.Length - 1)
            {
                var sep = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Opacity = 0.5 };
                sep.SetResourceReference(Border.BackgroundProperty, "Border");
                inner.Children.Add(sep);
            }
        }
        var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Child = inner };
        card.SetResourceReference(Border.BackgroundProperty, "SideBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.CornerRadiusProperty, "CardCornerRadius");
        return card;
    }

    public Border CollapsibleGroup(string title, string desc, bool expanded, params UIElement[] rows)
    {
        var content = new StackPanel { Visibility = expanded ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        for (int i = 0; i < rows.Length; i++)
        {
            content.Children.Add(rows[i]);
            if (i < rows.Length - 1)
            {
                var sep = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Opacity = 0.5 };
                sep.SetResourceReference(Border.BackgroundProperty, "Border");
                content.Children.Add(sep);
            }
        }

        var arrow = new TextBlock { Text = expanded ? "▾" : "▸", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        arrow.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        hdr.Children.Add(arrow);
        hdr.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            var d = new TextBlock { Text = "  ·  " + desc, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            d.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            hdr.Children.Add(d);
        }
        hdr.MouseLeftButtonUp += (_, _) =>
        {
            bool show = content.Visibility != Visibility.Visible;
            content.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            arrow.Text = show ? "▾" : "▸";
        };

        var outer = new StackPanel();
        outer.Children.Add(hdr);
        outer.Children.Add(content);

        var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Child = outer };
        card.SetResourceReference(Border.BackgroundProperty, "SideBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.CornerRadiusProperty, "CardCornerRadius");
        return card;
    }

    FrameworkElement LabelBlock(string sectionKey, string sectionTitle, string title, string desc, string tooltip = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(desc))
        {
            var d = new TextBlock { Text = desc, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            sp.Children.Add(d);
        }
        if (!string.IsNullOrWhiteSpace(tooltip)) sp.ToolTip = tooltip;
        return sp;
    }

    Grid RowContainer(string sectionKey, string sectionTitle, string title, string desc, UIElement control, string tooltip = null)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lbl = LabelBlock(sectionKey, sectionTitle, title, desc, tooltip);
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(control, 1);
        g.Children.Add(lbl);
        g.Children.Add(control);
        SearchIndex.Add(new SettingSearchItem(sectionKey, sectionTitle, title, desc ?? "", g));
        return g;
    }

    public FrameworkElement ToggleRow(string secKey, string secTitle, string title, string desc, bool value, Action<bool> onChange, bool enabled = true, string tooltip = null)
    {
        var pill = MakeToggleSwitch(value, enabled, v => { onChange(v); OnDirty?.Invoke(); });
        return RowContainer(secKey, secTitle, title, desc, pill, tooltip);
    }

    public static ToggleButton MakeToggleSwitch(bool initial, bool enabled, Action<bool> onChanged)
    {
        var tb = new ToggleButton { IsChecked = initial, IsEnabled = enabled, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        var tpl = new ControlTemplate(typeof(ToggleButton));
        var track = new FrameworkElementFactory(typeof(Border), "track");
        track.SetValue(Border.WidthProperty, 40.0);
        track.SetValue(Border.HeightProperty, 22.0);
        track.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        track.SetValue(Border.BackgroundProperty, new DynamicResourceExtension("Border"));
        var thumb = new FrameworkElementFactory(typeof(Border), "thumb");
        thumb.SetValue(Border.WidthProperty, 16.0);
        thumb.SetValue(Border.HeightProperty, 16.0);
        thumb.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        thumb.SetValue(Border.BackgroundProperty, Brushes.White);
        thumb.SetValue(Border.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        thumb.SetValue(Border.MarginProperty, new Thickness(3, 0, 3, 0));
        track.AppendChild(thumb);
        tpl.VisualTree = track;

        var checkedTrig = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        checkedTrig.Setters.Add(new Setter { TargetName = "track", Property = Border.BackgroundProperty, Value = new DynamicResourceExtension("Accent") });
        checkedTrig.Setters.Add(new Setter { TargetName = "thumb", Property = FrameworkElement.HorizontalAlignmentProperty, Value = HorizontalAlignment.Right });
        tpl.Triggers.Add(checkedTrig);
        var disTrig = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disTrig.Setters.Add(new Setter { Property = UIElement.OpacityProperty, Value = 0.45 });
        tpl.Triggers.Add(disTrig);

        tb.Template = tpl;
        tb.Checked += (_, _) => onChanged(true);
        tb.Unchecked += (_, _) => onChanged(false);
        return tb;
    }

    public FrameworkElement DropdownRow(string secKey, string secTitle, string title, string desc, IEnumerable<string> options, string selected, Action<string> onChange, bool enabled = true, double width = 180)
    {
        var cb = new ComboBox { Width = width, IsEnabled = enabled, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        foreach (var o in options) cb.Items.Add(o);
        cb.SelectedItem = selected;
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        cb.SelectionChanged += (_, _) =>
        {
            if (cb.SelectedItem is string s) { onChange(s); OnDirty?.Invoke(); }
        };
        return RowContainer(secKey, secTitle, title, desc, cb);
    }

    public FrameworkElement SliderRow(string secKey, string secTitle, string title, string desc, double min, double max, double step, double value, Func<double, string> fmt, Action<double> onChange, bool enabled = true)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var valTxt = new TextBlock { Text = fmt(value), FontFamily = Theme.Mono, FontSize = 12, Width = 60, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        valTxt.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var sl = new Slider { Width = 145, Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true, Value = Math.Clamp(value, min, max), IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center };
        sl.ValueChanged += (_, _) =>
        {
            valTxt.Text = fmt(sl.Value);
            onChange(sl.Value);
            OnDirty?.Invoke();
        };
        panel.Children.Add(sl);
        panel.Children.Add(valTxt);
        return RowContainer(secKey, secTitle, title, desc, panel);
    }

    public FrameworkElement TextRow(string secKey, string secTitle, string title, string desc, string value, Action<string> onChange, double width = 220, bool multiline = false, bool enabled = true)
    {
        var tb = new TextBox
        {
            Text = value ?? "", Width = width, IsEnabled = enabled, FontSize = 13,
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 90 : double.NaN, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };
        tb.TextChanged += (_, _) => { onChange(tb.Text); OnDirty?.Invoke(); };
        return RowContainer(secKey, secTitle, title, desc, tb);
    }

    public FrameworkElement PathRow(string secKey, string secTitle, string title, string desc, string value, Action<string> onChange, bool folder = true)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var tb = new TextBox { Text = value ?? "", Width = 200, FontSize = 12.5 };
        tb.TextChanged += (_, _) => { onChange(tb.Text.Trim()); OnDirty?.Invoke(); };
        var btn = new Button { Content = "Browse…", Padding = new Thickness(10, 5, 10, 5), FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
        btn.Click += (_, _) =>
        {
            if (folder)
            {
                var d = new OpenFolderDialog();
                if (Directory.Exists(tb.Text)) d.InitialDirectory = tb.Text;
                if (d.ShowDialog(OwnerWindow?.Invoke()) == true) tb.Text = d.FolderName;
            }
            else
            {
                var d = new OpenFileDialog();
                if (d.ShowDialog(OwnerWindow?.Invoke()) == true) tb.Text = d.FileName;
            }
        };
        p.Children.Add(tb);
        p.Children.Add(btn);
        return RowContainer(secKey, secTitle, title, desc, p);
    }

    public FrameworkElement ListEditorRow(string secKey, string secTitle, string title, string desc, List<string> items, string placeholder)
    {
        var host = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        var lbl = LabelBlock(secKey, secTitle, title, desc);
        lbl.Margin = new Thickness(0, 0, 0, 6);
        host.Children.Add(lbl);

        var listPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        void Rebuild()
        {
            listPanel.Children.Clear();
            foreach (var it in items.ToList())
            {
                var itemVal = it;
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = itemVal, FontFamily = Theme.Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var x = new TextBlock { Text = "✕", FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
                x.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                x.MouseLeftButtonUp += (_, _) => { items.Remove(itemVal); OnDirty?.Invoke(); Rebuild(); };
                sp.Children.Add(x);

                var chip = new Border { Child = sp, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 7, 3), Margin = new Thickness(0, 0, 6, 6) };
                chip.SetResourceReference(Border.BackgroundProperty, "Card");
                chip.SetResourceReference(Border.BorderBrushProperty, "Border");
                listPanel.Children.Add(chip);
            }
        }
        Rebuild();
        host.Children.Add(listPanel);

        var addRow = new StackPanel { Orientation = Orientation.Horizontal };
        var box = new TextBox { Width = 240, FontFamily = Theme.Mono, FontSize = 12.5, ToolTip = placeholder };
        var addBtn = new Button { Content = "Add", Padding = new Thickness(12, 5, 12, 5), FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
        void Add()
        {
            var v = box.Text.Trim();
            if (v.Length == 0 || items.Contains(v)) return;
            items.Add(v);
            box.Clear();
            OnDirty?.Invoke();
            Rebuild();
        }
        addBtn.Click += (_, _) => Add();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Add(); e.Handled = true; } };
        addRow.Children.Add(box);
        addRow.Children.Add(addBtn);
        host.Children.Add(addRow);

        SearchIndex.Add(new SettingSearchItem(secKey, secTitle, title, desc ?? "", host));
        return host;
    }
}
