using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgentCode;

public record PaletteCommand(string Name, string Category, string Shortcut, Action Run);

public class CommandPalette : Window
{
    readonly List<PaletteCommand> _commands;
    readonly TextBox _box = new() { FontSize = 14, Padding = new Thickness(12, 10, 12, 10), BorderThickness = new Thickness(0) };
    readonly ListBox _list = new() { MaxHeight = 320, Margin = new Thickness(6) };

    public CommandPalette(Window owner, List<PaletteCommand> commands)
    {
        _commands = commands;
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Width = 540;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black }
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");

        var stack = new StackPanel();
        _box.SetResourceReference(TextBox.BackgroundProperty, "EditorBg");
        _box.SetResourceReference(TextBox.ForegroundProperty, "Text");
        var sep = new Border { Height = 1 };
        sep.SetResourceReference(Border.BackgroundProperty, "Border");
        stack.Children.Add(_box);
        stack.Children.Add(sep);
        stack.Children.Add(_list);
        card.Child = stack;

        var host = new Border { Padding = new Thickness(18), Child = card };
        Content = host;

        _box.TextChanged += (_, _) => Filter();
        _box.PreviewKeyDown += OnKey;
        _list.MouseDoubleClick += (_, _) => ExecuteSelected();
        Deactivated += (_, _) => { try { Close(); } catch { } };
        Loaded += (_, _) => { Filter(); _box.Focus(); };
    }

    void Filter()
    {
        var q = _box.Text.Trim();
        var matches = _commands
            .Where(c => q.Length == 0 || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();

        _list.Items.Clear();
        foreach (var m in matches)
        {
            var dp = new DockPanel();
            if (!string.IsNullOrEmpty(m.Shortcut))
            {
                var sc = new TextBlock { Text = m.Shortcut, FontFamily = Theme.Mono, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
                sc.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                DockPanel.SetDock(sc, Dock.Right);
                dp.Children.Add(sc);
            }
            var cat = new TextBlock { Text = m.Category + "  ·  ", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            cat.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            dp.Children.Add(cat);
            dp.Children.Add(new TextBlock { Text = m.Name, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });

            _list.Items.Add(new ListBoxItem { Content = dp, Tag = m });
        }
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Down && _list.Items.Count > 0)
        {
            _list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
            _list.ScrollIntoView(_list.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && _list.Items.Count > 0)
        {
            _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
            _list.ScrollIntoView(_list.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ExecuteSelected();
        }
    }

    void ExecuteSelected()
    {
        if (_list.SelectedItem is ListBoxItem lbi && lbi.Tag is PaletteCommand cmd)
        {
            Close();
            cmd.Run();
        }
    }
}
