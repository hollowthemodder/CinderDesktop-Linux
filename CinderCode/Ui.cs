using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AgentCode.Llm;
using AgentCode.Tools;

namespace AgentCode;

public static class Theme
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void DarkTitleBar(Window w, bool dark = true)
    {
        try
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            int on = dark ? 1 : 0;
            DwmSetWindowAttribute(h, 20, ref on, sizeof(int));          // dark/light title bar
            int round = 2;                                               // DWMWCP_ROUND
            DwmSetWindowAttribute(h, 33, ref round, sizeof(int));       // rounded corners (Windows 11)
            var t = ThemeManager.Current;
            var bc = (Color)ColorConverter.ConvertFromString(t.Border)!;
            int border = (bc.B << 16) | (bc.G << 8) | bc.R;
            DwmSetWindowAttribute(h, 34, ref border, sizeof(int));
        }
        catch { }
    }

    public static SolidColorBrush B(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    public static Brush Bg = B("#191919"), SideBg = B("#1E1E1E"), Card = B("#262626"), Hover = B("#2C2C2C"),
        Selected = B("#333333"), Border = B("#333333"), Text = B("#E6E6E6"), Muted = B("#8F8F8F"),
        Accent = B("#D97757"), Code = B("#141414"), EditorBg = B("#141414"), TerminalBg = B("#121212"),
        Green = B("#6FBF73"), Red = B("#E5706B"), DiffAdd = B("#1F3A27"), DiffDel = B("#47252A");
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static void RefreshBrushes(ThemePreset t)
    {
        Bg = B(t.Bg); SideBg = B(t.SideBg); Card = B(t.Card); Hover = B(t.Hover);
        Selected = B(t.Selected); Border = B(t.Border); Text = B(t.Text); Muted = B(t.Muted);
        Accent = B(t.Accent); Code = B(t.EditorBg); EditorBg = B(t.EditorBg); TerminalBg = B(t.TerminalBg);
        DiffAdd = t.IsLight ? B("#D4F4DC") : B("#1F3A27");
        DiffDel = t.IsLight ? B("#FADADD") : B("#47252A");
        Green = t.IsLight ? B("#2E8540") : B("#6FBF73");
        Red = t.IsLight ? B("#C42B1C") : B("#E5706B");
    }

    public static Color HoverColor()
    {
        try { return (Color)ColorConverter.ConvertFromString(ThemeManager.Current.Hover)!; }
        catch { return Color.FromRgb(0x2C, 0x2C, 0x2C); }
    }

    static string _cachedAvatarKey = "";
    static ImageSource _cachedAvatarImg;

    public static Grid BuildAvatar(AppSettings s, double size, double fontSize)
    {
        var g = new Grid { Width = size, Height = size };
        if (s != null && !string.IsNullOrWhiteSpace(s.ProfileAvatarPath) && File.Exists(s.ProfileAvatarPath))
        {
            try
            {
                var stamp = File.GetLastWriteTimeUtc(s.ProfileAvatarPath).Ticks;
                var key = $"{s.ProfileAvatarPath}|{stamp}|{(int)Math.Ceiling(size * 2)}";
                ImageSource img = _cachedAvatarKey == key ? _cachedAvatarImg : null;
                if (img == null)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bmp.UriSource = new Uri(s.ProfileAvatarPath, UriKind.Absolute);
                    bmp.DecodePixelWidth = (int)Math.Ceiling(size * 2);
                    bmp.EndInit();
                    bmp.Freeze();
                    img = bmp;
                    _cachedAvatarKey = key;
                    _cachedAvatarImg = img;
                }
                g.Children.Add(new Ellipse
                {
                    Fill = new ImageBrush(img) { Stretch = Stretch.UniformToFill }
                });
                return g;
            }
            catch { }
        }

        Brush fill;
        try { fill = B(string.IsNullOrWhiteSpace(s?.ProfileColor) ? "#B14F80" : s.ProfileColor); }
        catch { fill = B("#B14F80"); }

        var name = s?.DisplayName() ?? Environment.UserName;
        var initial = name.Length > 0 ? char.ToUpper(name[0]).ToString() : "C";
        g.Children.Add(new Ellipse { Fill = fill });
        g.Children.Add(new TextBlock
        {
            Text = initial, FontSize = fontSize, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return g;
    }
}

/// <summary>Rich selectable markdown renderer: headings, lists, tables, blockquotes, links, fenced code with copy, and think blocks.</summary>
public static class Md
{
    static readonly Regex InlineRegex = new(
        @"(`[^`\n]+`)" +
        @"|(\[[^\]\n]+\]\(https?://[^)\s]+\))" +
        @"|(\*\*\*[^*\n](?:[^*\n]|\*(?!\*\*))*?[^*\n]?\*\*\*)" +
        @"|(___[^_\n](?:[^_\n]|_(?!___))*?[^_\n]?___)" +
        @"|(\*\*[^*\n](?:[^*\n]|\*(?!\*))*?[^*\n]?\*\*)" +
        @"|(__[^_\n](?:[^_\n]|_(?!_))*?[^_\n]?__)" +
        @"|(~~[^~\n]+~~)" +
        @"|((?<![\w\\])\*[^*\s\n](?:[^*\n]*?[^*\s\n])?\*(?![\w*]))" +
        @"|((?<![\w\\])_[^_\s\n](?:[^_\n]*?[^_\s\n])?_(?![\w_]))",
        RegexOptions.Compiled);

    static readonly Regex ThinkRegex = new(@"<(?:think|thinking|thought|reasoning)>([\s\S]*?)(?:</(?:think|thinking|thought|reasoning)>|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex HeadingRegex = new(@"^\s{0,3}(#{1,6})\s+(.*?)(?:\s+#+)?$", RegexOptions.Compiled);
    static readonly Regex ListRegex = new(@"^(\s*)([-*+•]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
    static readonly Regex HrRegex = new(@"^\s{0,3}([-*_])\s*(\1\s*){2,}$", RegexOptions.Compiled);

    public static void ForwardMouseWheel(UIElement el)
    {
        el.PreviewMouseWheel += (s, e) =>
        {
            if (e.Handled) return;
            DependencyObject cur = (DependencyObject)s;
            while (cur != null && cur is not ScrollViewer)
                cur = VisualTreeHelper.GetParent(cur);
            // Skip the element's own internal ScrollViewer if it started inside one, find the ancestor ScrollViewer
            if (cur != null && ReferenceEquals(cur, s))
                cur = VisualTreeHelper.GetParent(cur);
            while (cur != null && cur is not ScrollViewer)
                cur = VisualTreeHelper.GetParent(cur);
            if (cur is ScrollViewer sv)
            {
                e.Handled = true;
                sv.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = s
                });
            }
        };
    }

    public static UIElement RenderForStreaming(string text, double fontSize = 14.5, bool expandThinking = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return new StackPanel();
        // Temporarily close an unclosed fenced code block so live streams format smoothly
        var normalized = text.Replace("\r\n", "\n");
        int fenceCount = Regex.Matches(normalized, @"^\s*```", RegexOptions.Multiline).Count;
        if (fenceCount % 2 == 1) normalized += "\n```";
        return Render(normalized, fontSize, expandThinking);
    }

    public static UIElement Render(string text, double fontSize = 14.5, bool expandThinking = false)
    {
        var outer = new StackPanel();
        if (string.IsNullOrWhiteSpace(text)) return outer;

        // Extract <think>...</think> reasoning sections into collapsible cards
        var extractedThoughts = new List<string>();
        var remaining = ThinkRegex.Replace(text, m =>
        {
            var thought = m.Groups[1].Value.Trim();
            if (thought.Length > 0) extractedThoughts.Add(thought);
            return "";
        }).Trim();

        bool autoExpand = expandThinking || remaining.Length == 0;
        foreach (var thought in extractedThoughts)
            outer.Children.Add(ThinkCard(thought, autoExpand));

        if (remaining.Length == 0) return outer;

        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = fontSize,
            Foreground = Theme.Text,
            TextAlignment = TextAlignment.Left
        };

        var lines = remaining.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();

        void FlushPara()
        {
            if (para.Count == 0) return;
            var p = MakeParagraph(string.Join(" ", para.Select(x => x.TrimEnd())), fontSize, FontWeights.Normal, new Thickness(0, 0, 0, 10));
            doc.Blocks.Add(p);
            para.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            // Fenced code block
            if (trimmed.StartsWith("```"))
            {
                FlushPara();
                var lang = trimmed[3..].Trim();
                var code = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```"))
                    code.Add(lines[i++]);
                doc.Blocks.Add(new BlockUIContainer(CodeBlock(string.Join("\n", code), lang))
                {
                    Margin = new Thickness(0, 4, 0, 12)
                });
                continue;
            }

            // Horizontal rule
            if (HrRegex.IsMatch(line))
            {
                FlushPara();
                doc.Blocks.Add(new BlockUIContainer(new Border
                {
                    Height = 1, Background = Theme.Border, Margin = new Thickness(0, 6, 0, 10)
                }) { Margin = new Thickness(0) });
                continue;
            }

            // Heading
            var h = HeadingRegex.Match(line);
            if (h.Success)
            {
                FlushPara();
                int lvl = h.Groups[1].Length;
                double size = lvl == 1 ? 19.5 : lvl == 2 ? 17 : lvl == 3 ? 15.5 : 14.5;
                var p = MakeParagraph(h.Groups[2].Value, size, FontWeights.SemiBold, new Thickness(0, 10, 0, 5));
                p.LineHeight = size * 1.35;
                doc.Blocks.Add(p);
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith(">"))
            {
                FlushPara();
                var qLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith(">"))
                {
                    var ql = lines[i].TrimStart()[1..];
                    qLines.Add(ql.StartsWith(" ") ? ql[1..] : ql);
                    i++;
                }
                i--;
                var qp = MakeParagraph(string.Join("\n", qLines), 14, FontWeights.Normal, new Thickness(0, 2, 0, 10));
                qp.BorderBrush = Theme.Accent;
                qp.BorderThickness = new Thickness(3, 0, 0, 0);
                qp.Padding = new Thickness(12, 4, 8, 4);
                qp.Background = Theme.B("#1E1E1E");
                qp.Foreground = Theme.B("#CCCCCC");
                doc.Blocks.Add(qp);
                continue;
            }

            // Markdown table (header | pipe | row + separator |---|)
            if (trimmed.StartsWith("|") && i + 1 < lines.Length && IsTableSep(lines[i + 1]))
            {
                FlushPara();
                var headerCells = SplitTableRow(line);
                i += 2; // skip header + separator
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith("|"))
                {
                    rows.Add(SplitTableRow(lines[i]));
                    i++;
                }
                i--;
                doc.Blocks.Add(BuildTable(headerCells, rows));
                continue;
            }

            // Bullet / numbered list
            var b = ListRegex.Match(line);
            if (b.Success)
            {
                FlushPara();
                bool ordered = char.IsDigit(b.Groups[2].Value[0]);
                var list = new System.Windows.Documents.List
                {
                    MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    MarkerOffset = 10,
                    Padding = new Thickness(22, 0, 0, 0),
                    Margin = new Thickness(0, 2, 0, 10)
                };
                while (i < lines.Length)
                {
                    var lm = ListRegex.Match(lines[i]);
                    if (!lm.Success) break;
                    bool curOrd = char.IsDigit(lm.Groups[2].Value[0]);
                    if (curOrd != ordered && lm.Groups[1].Length == b.Groups[1].Length) break;
                    var itemPara = MakeParagraph(lm.Groups[3].Value, fontSize, FontWeights.Normal, new Thickness(0, 1, 0, 3));
                    var li = new ListItem(itemPara)
                    {
                        Margin = new Thickness(lm.Groups[1].Length * 8, 0, 0, 0)
                    };
                    list.ListItems.Add(li);
                    i++;
                }
                i--;
                doc.Blocks.Add(list);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushPara();
                continue;
            }

            para.Add(line);
        }
        FlushPara();

        var rtb = new RichTextBox
        {
            Document = doc,
            IsReadOnly = true,
            IsUndoEnabled = false,
            IsDocumentEnabled = true,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
            FocusVisualStyle = null,
            SelectionBrush = Theme.Accent,
            Cursor = Cursors.IBeam
        };
        ForwardMouseWheel(rtb);
        outer.Children.Add(rtb);
        return outer;
    }

    static bool IsTableSep(string line)
    {
        var t = line.Trim();
        return t.StartsWith("|") && t.Contains('-') && Regex.IsMatch(t, @"^[\|\s:\-]+$");
    }

    static string[] SplitTableRow(string line)
    {
        var t = line.Trim();
        if (t.StartsWith("|")) t = t[1..];
        if (t.EndsWith("|")) t = t[..^1];
        return t.Split('|').Select(c => c.Trim()).ToArray();
    }

    static Table BuildTable(string[] headers, List<string[]> rows)
    {
        int cols = Math.Max(headers.Length, rows.Count > 0 ? rows.Max(r => r.Length) : 1);
        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = Theme.Border,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 4, 0, 12)
        };
        for (int c = 0; c < cols; c++)
            table.Columns.Add(new TableColumn());

        var rg = new TableRowGroup();
        var hr = new TableRow { Background = Theme.B("#242424") };
        for (int c = 0; c < cols; c++)
        {
            var txt = c < headers.Length ? headers[c] : "";
            var cell = new TableCell(MakeParagraph(txt, 13.5, FontWeights.SemiBold, new Thickness(0)))
            {
                BorderBrush = Theme.Border,
                BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, 1),
                Padding = new Thickness(10, 6, 10, 6)
            };
            hr.Cells.Add(cell);
        }
        rg.Rows.Add(hr);

        for (int r = 0; r < rows.Count; r++)
        {
            var tr = new TableRow { Background = r % 2 == 1 ? Theme.B("#1C1C1C") : Brushes.Transparent };
            for (int c = 0; c < cols; c++)
            {
                var txt = c < rows[r].Length ? rows[r][c] : "";
                var cell = new TableCell(MakeParagraph(txt, 13.5, FontWeights.Normal, new Thickness(0)))
                {
                    BorderBrush = Theme.Border,
                    BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                    Padding = new Thickness(10, 6, 10, 6)
                };
                tr.Cells.Add(cell);
            }
            rg.Rows.Add(tr);
        }
        table.RowGroups.Add(rg);
        return table;
    }

    static Paragraph MakeParagraph(string s, double size, FontWeight weight, Thickness margin)
    {
        var p = new Paragraph
        {
            FontSize = size,
            FontWeight = weight,
            Foreground = Theme.Text,
            Margin = margin,
            LineHeight = size * 1.5
        };
        AddInlines(p.Inlines, s, size);
        return p;
    }

    internal static void AddInlines(InlineCollection inlines, string s, double size, FontWeight? baseWeight = null, FontStyle? baseStyle = null)
    {
        int pos = 0;
        var w = baseWeight ?? FontWeights.Normal;
        var st = baseStyle ?? FontStyles.Normal;

        Run MakeRun(string txt, FontWeight? weight = null, FontStyle? style = null) => new(txt)
        {
            FontWeight = weight ?? w,
            FontStyle = style ?? st
        };

        foreach (Match m in InlineRegex.Matches(s))
        {
            if (m.Index > pos) inlines.Add(MakeRun(s[pos..m.Index]));
            var v = m.Value;
            if (v.StartsWith('`'))
            {
                inlines.Add(new Run(" " + v[1..^1] + " ")
                {
                    FontFamily = Theme.Mono,
                    FontSize = size - 1.5,
                    Background = Theme.B("#262626"),
                    Foreground = Theme.B("#F0B08F")
                });
            }
            else if (v.StartsWith('['))
            {
                var lm = Regex.Match(v, @"^\[([^\]]+)\]\(([^)]+)\)$");
                if (lm.Success && Uri.TryCreate(lm.Groups[2].Value, UriKind.Absolute, out var uri))
                {
                    var hl = new Hyperlink(MakeRun(lm.Groups[1].Value))
                    {
                        NavigateUri = uri,
                        Foreground = Theme.Accent,
                        TextDecorations = TextDecorations.Underline,
                        Cursor = Cursors.Hand
                    };
                    hl.RequestNavigate += (_, e) =>
                    {
                        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
                        e.Handled = true;
                    };
                    inlines.Add(hl);
                }
                else inlines.Add(MakeRun(v));
            }
            else if (v.StartsWith("***") || v.StartsWith("___"))
            {
                AddInlines(inlines, v[3..^3], size, FontWeights.Bold, FontStyles.Italic);
            }
            else if (v.StartsWith("**") || v.StartsWith("__"))
            {
                AddInlines(inlines, v[2..^2], size, FontWeights.Bold, st);
            }
            else if (v.StartsWith("~~"))
            {
                var r = MakeRun(v[2..^2]);
                r.TextDecorations = TextDecorations.Strikethrough;
                r.Foreground = Theme.Muted;
                inlines.Add(r);
            }
            else
            {
                AddInlines(inlines, v[1..^1], size, w, FontStyles.Italic);
            }
            pos = m.Index + m.Length;
        }
        if (pos < s.Length) inlines.Add(MakeRun(s[pos..]));
    }

    internal static (Border card, TextBox body) BuildThinkCardParts(string thought, bool expanded = false)
    {
        var body = new TextBox
        {
            Text = thought, IsReadOnly = true, IsUndoEnabled = false, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Foreground = Theme.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0),
            Margin = new Thickness(0, 6, 0, 0), Visibility = expanded ? Visibility.Visible : Visibility.Collapsed
        };
        ForwardMouseWheel(body);

        var arrow = new TextBlock { Text = expanded ? "▾" : "▸", Foreground = Theme.Muted, FontSize = 11, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "Thought process", Foreground = Theme.Muted, FontSize = 12.5, FontStyle = FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        header.Children.Add(arrow);
        header.Children.Add(title);
        header.MouseLeftButtonUp += (_, _) =>
        {
            bool show = body.Visibility != Visibility.Visible;
            body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            arrow.Text = show ? "▾" : "▸";
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        var card = new Border
        {
            Background = Theme.B("#1E1E1E"), BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 2, 0, 10),
            Child = stack
        };
        return (card, body);
    }

    static UIElement ThinkCard(string thought, bool expanded = false) => BuildThinkCardParts(thought, expanded).card;

    public static UIElement CodeBlock(string code, string lang = "")
    {
        var (card, _, _) = BuildCodeBlockParts(code, lang);
        return card;
    }

    internal static (Border card, TextBox tb, TextBlock langLabel) BuildCodeBlockParts(string code, string lang = "")
    {
        var tb = new TextBox
        {
            Text = code, IsReadOnly = true, IsUndoEnabled = false, FontFamily = Theme.Mono, FontSize = 12.5, Background = Theme.Code,
            Foreground = Theme.Text, BorderThickness = new Thickness(0), Padding = new Thickness(12, 10, 12, 10),
            TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        ForwardMouseWheel(tb);

        var copyBtn = new TextBlock
        {
            Text = "\uE8C8", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12.5, Foreground = Theme.Muted, Cursor = Cursors.Hand,
            Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Copy code"
        };
        copyBtn.MouseEnter += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Text; };
        copyBtn.MouseLeave += (_, _) => { if (copyBtn.Text == "\uE8C8") copyBtn.Foreground = Theme.Muted; };
        copyBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { Clipboard.SetText(tb.Text); } catch { }
            copyBtn.Text = "\uE73E";
            copyBtn.Foreground = Theme.Green;
            copyBtn.ToolTip = "Copied";
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { t.Stop(); copyBtn.Text = "\uE8C8"; copyBtn.Foreground = Theme.Muted; copyBtn.ToolTip = "Copy code"; };
            t.Start();
        };

        var langLabel = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang,
            FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Muted, VerticalAlignment = VerticalAlignment.Center
        };

        var header = new DockPanel { Margin = new Thickness(12, 6, 8, 6) };
        DockPanel.SetDock(copyBtn, Dock.Right);
        header.Children.Add(copyBtn);
        header.Children.Add(langLabel);

        var headerBorder = new Border
        {
            Background = Theme.B("#1B1B1B"),
            BorderBrush = Theme.B("#2A2A2A"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header
        };

        var stack = new StackPanel();
        stack.Children.Add(headerBorder);
        stack.Children.Add(tb);

        var card = new Border
        {
            Background = Theme.Code, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 4, 0, 10), Child = stack
        };
        return (card, tb, langLabel);
    }
}

/// <summary>Incremental zero-flicker Markdown stream renderer: freezes completed blocks and updates only the trailing paragraph or code block in place.</summary>
public sealed class MdStreamHost
{
    public StackPanel Root { get; } = new();
    readonly double _fontSize;
    readonly bool _expandThinking;

    Border _thinkCard;
    TextBox _thinkBody;
    readonly StackPanel _committedPanel = new();
    int _committedCount;

    // Persistent tail controls (reused in place without allocating new trees)
    readonly Border _tailHost = new();
    RichTextBox _tailRtb;
    Paragraph _tailPara;
    Border _tailCodeCard;
    TextBox _tailCodeTb;
    TextBlock _tailCodeLang;
    string _tailMode = ""; // "para" | "code" | "misc"
    string _lastTailRaw = "";
    DateTime _lastMiscRenderUtc;

    public MdStreamHost(double fontSize = 14.5, bool expandThinking = false)
    {
        _fontSize = fontSize;
        _expandThinking = expandThinking;
        Root.Children.Add(_committedPanel);
        Root.Children.Add(_tailHost);
    }

    public void Clear()
    {
        _committedPanel.Children.Clear();
        _tailHost.Child = null;
        Root.Children.Clear();
        _thinkCard = null;
        _thinkBody = null;
        _tailRtb = null;
        _tailPara = null;
        _tailCodeCard = null;
        _tailCodeTb = null;
        _tailCodeLang = null;
        _committedCount = 0;
        _tailMode = "";
        _lastTailRaw = "";
    }

    static string StripPartialTrailingThinkTag(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        int lt = s.LastIndexOf('<');
        if (lt < 0 || s.IndexOf('>', lt) >= 0) return s;
        var frag = s[lt..].ToLowerInvariant();
        string[] tags = { "<think>", "<thinking>", "<thought>", "<reasoning>", "</think>", "</thinking>", "</thought>", "</reasoning>" };
        foreach (var t in tags)
            if (t.StartsWith(frag, StringComparison.Ordinal))
                return s[..lt];
        return s;
    }

    public void Update(string rawText)
    {
        if (string.IsNullOrEmpty(rawText)) return;
        rawText = StripPartialTrailingThinkTag(rawText);
        if (string.IsNullOrEmpty(rawText)) return;

        // 1. Extract leading/completed thinking blocks cleanly into persistent ThinkCard
        var thoughtSb = new System.Text.StringBuilder();
        var body = Regex.Replace(rawText, @"<(?:think|thinking|thought|reasoning)>([\s\S]*?)(?:</(?:think|thinking|thought|reasoning)>|$)", m =>
        {
            var t = m.Groups[1].Value.Trim();
            if (t.Length > 0)
            {
                if (thoughtSb.Length > 0) thoughtSb.Append("\n\n");
                thoughtSb.Append(t);
            }
            return "";
        }, RegexOptions.IgnoreCase).TrimStart('\r', '\n');

        if (thoughtSb.Length > 0)
        {
            if (_thinkCard == null)
            {
                (_thinkCard, _thinkBody) = Md.BuildThinkCardParts(thoughtSb.ToString(), _expandThinking);
                Root.Children.Insert(0, _thinkCard);
            }
            else if (_thinkBody.Text != thoughtSb.ToString())
            {
                _thinkBody.Text = thoughtSb.ToString();
            }
        }

        if (string.IsNullOrWhiteSpace(body)) return;

        // 2. Split body into top-level blocks; freeze completed blocks above the active tail
        var blocks = SplitTopBlocks(body);
        if (blocks.Count == 0) return;

        while (_committedCount < blocks.Count - 1)
        {
            var blk = blocks[_committedCount];
            _committedPanel.Children.Add(RenderCommittedBlock(blk));
            _committedCount++;
            _lastTailRaw = "";
        }

        // 3. Update ONLY the trailing active block in place
        var tail = blocks[^1];
        if (tail == _lastTailRaw) return;
        _lastTailRaw = tail;

        var trimmed = tail.TrimStart();
        if (trimmed.StartsWith("```"))
        {
            int nl = tail.IndexOf('\n');
            var firstLine = (nl < 0 ? tail : tail[..nl]).Trim();
            var lang = firstLine.Length > 3 ? firstLine[3..].Trim() : "";
            var code = nl < 0 ? "" : tail[(nl + 1)..];
            // Strip closing fence if already arrived
            var codeLines = code.Split('\n').ToList();
            if (codeLines.Count > 0 && codeLines[^1].TrimStart().StartsWith("```"))
                codeLines.RemoveAt(codeLines.Count - 1);
            var cleanCode = string.Join("\n", codeLines);

            if (_tailMode != "code")
            {
                if (_tailCodeCard == null)
                    (_tailCodeCard, _tailCodeTb, _tailCodeLang) = Md.BuildCodeBlockParts(cleanCode, lang);
                _tailHost.Child = _tailCodeCard;
                _tailMode = "code";
            }
            _tailCodeLang.Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang;
            _tailCodeTb.Text = cleanCode;
        }
        else if (!trimmed.StartsWith("|") && !trimmed.StartsWith(">") &&
                 !Regex.IsMatch(tail, @"^\s*([-*+•]|\d+[.)])\s+"))
        {
            // Fast in-place Paragraph inline update (handles plain text, bold/italic/code, and headings!)
            double size = _fontSize;
            FontWeight weight = FontWeights.Normal;
            string content = tail.TrimEnd();
            Thickness margin = new(0, 0, 0, 8);

            var hm = Regex.Match(content, @"^\s{0,3}(#{1,6})\s+(.*?)(?:\s+#+)?$");
            if (hm.Success)
            {
                int lvl = hm.Groups[1].Length;
                size = lvl == 1 ? 19.5 : lvl == 2 ? 17 : lvl == 3 ? 15.5 : 14.5;
                weight = FontWeights.SemiBold;
                content = hm.Groups[2].Value;
                margin = new Thickness(0, 8, 0, 4);
            }
            else
            {
                content = string.Join(" ", content.Split('\n').Select(x => x.TrimEnd()));
            }

            if (_tailMode != "para")
            {
                if (_tailRtb == null)
                {
                    _tailPara = new Paragraph { Foreground = Theme.Text };
                    var doc = new FlowDocument(_tailPara) { PagePadding = new Thickness(0), FontFamily = new FontFamily("Segoe UI"), Foreground = Theme.Text, TextAlignment = TextAlignment.Left };
                    _tailRtb = new RichTextBox
                    {
                        Document = doc, IsReadOnly = true, IsUndoEnabled = false, IsDocumentEnabled = true,
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                        Margin = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false,
                        FocusVisualStyle = null, SelectionBrush = Theme.Accent, Cursor = Cursors.IBeam
                    };
                    Md.ForwardMouseWheel(_tailRtb);
                }
                _tailHost.Child = _tailRtb;
                _tailMode = "para";
            }

            _tailPara.FontSize = size;
            _tailPara.FontWeight = weight;
            _tailPara.Margin = margin;
            _tailPara.LineHeight = size * 1.48;
            _tailPara.Inlines.Clear();
            Md.AddInlines(_tailPara.Inlines, content, size, weight);
        }
        else
        {
            // Lists, blockquotes, tables in active tail: throttle FlowDocument rebuilds to avoid WPF memory churn
            var now = DateTime.UtcNow;
            if (_tailMode == "misc" && (now - _lastMiscRenderUtc).TotalMilliseconds < 110) return;
            _lastMiscRenderUtc = now;
            _tailMode = "misc";
            _tailHost.Child = Md.RenderForStreaming(tail, _fontSize, _expandThinking);
        }
    }

    UIElement RenderCommittedBlock(string blk) => Md.RenderForStreaming(blk, _fontSize, _expandThinking);

    static List<string> SplitTopBlocks(string body)
    {
        var blocks = new List<string>();
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var cur = new List<string>();

        void Flush()
        {
            if (cur.Count == 0) return;
            blocks.Add(string.Join("\n", cur));
            cur.Clear();
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var t = line.TrimStart();

            if (t.StartsWith("```"))
            {
                Flush();
                var codeBlk = new List<string> { line };
                i++;
                while (i < lines.Length)
                {
                    codeBlk.Add(lines[i]);
                    if (lines[i].TrimStart().StartsWith("```")) break;
                    i++;
                }
                blocks.Add(string.Join("\n", codeBlk));
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                continue;
            }

            if (Regex.IsMatch(line, @"^\s{0,3}#{1,6}\s+") || Regex.IsMatch(line, @"^\s{0,3}([-*_])\s*(\1\s*){2,}$"))
            {
                Flush();
                blocks.Add(line);
                continue;
            }

            if (t.StartsWith(">") || t.StartsWith("|") || Regex.IsMatch(line, @"^\s*([-*+•]|\d+[.)])\s+"))
            {
                // Flush if previous block was plain prose so list/quote starts cleanly
                if (cur.Count > 0 && !cur[0].TrimStart().StartsWith(">") && !cur[0].TrimStart().StartsWith("|") &&
                    !Regex.IsMatch(cur[0], @"^\s*([-*+•]|\d+[.)])\s+"))
                    Flush();
                cur.Add(line);
                continue;
            }

            // Plain prose following a list/quote/table starts a new block
            if (cur.Count > 0 && (cur[0].TrimStart().StartsWith(">") || cur[0].TrimStart().StartsWith("|") ||
                Regex.IsMatch(cur[0], @"^\s*([-*+•]|\d+[.)])\s+")))
                Flush();

            cur.Add(line);
        }
        Flush();
        return blocks;
    }
}

/// <summary>A collapsible card showing one tool call, its arguments, an optional approval prompt, and its output.</summary>
public class ToolCard
{
    public Border Root { get; }
    public ToolCall Call { get; }
    readonly TextBlock _dot, _summary;
    readonly StackPanel _body = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel _outputHost = new();
    Border _approvalRow;

    public static string DisplayName(string tool) => tool switch
    {
        "read_file" => "Read", "write_file" => "Write", "edit_file" => "Update", "delete_file" => "Delete",
        "list_dir" => "List", "glob" => "Glob", "grep" => "Search", "run_command" => "PowerShell",
        "terminal_create" => "Terminal New", "terminal_exec" => "Terminal", "terminal_read" => "Terminal Read",
        "terminal_list" => "Terminals", "terminal_stop" => "Terminal Stop",
        "browser_navigate" => "Browser Go", "browser_inspect" => "Browser Inspect", "browser_click" => "Browser Click",
        "browser_type" => "Browser Type", "browser_screenshot" => "Screenshot", "browser_console" => "Console",
        "git_status" => "Git Status", "git_diff" => "Git Diff", "git_branch" => "Git Branch", "git_commit" => "Git Commit",
        "rename_project_folder" => "Rename Folder",
        "load_skill" => "Load Skill",
        "manage_addons" => "Addons",
        _ when tool.StartsWith("ext__", StringComparison.Ordinal) => "Extension · " + tool[5..],
        _ when tool.StartsWith("mcp__", StringComparison.Ordinal) => "MCP · " + tool.Split("__").LastOrDefault(),
        _ => tool
    };

    public ToolCard(ToolCall call)
    {
        Call = call;
        _dot = new TextBlock { Text = "●", Foreground = Theme.Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var name = new TextBlock { Text = DisplayName(call.Name), FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        _summary = new TextBlock
        {
            Text = ToolRunner.Summarize(call.Name, call.ArgsJson).ReplaceLineEndings(" "), Foreground = Theme.Muted, FontFamily = Theme.Mono,
            FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var header = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        DockPanel.SetDock(_dot, Dock.Left); DockPanel.SetDock(name, Dock.Left);
        header.Children.Add(_dot); header.Children.Add(name); header.Children.Add(_summary);
        header.MouseLeftButtonUp += (_, _) => _body.Visibility = _body.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        _body.Children.Add(BuildArgsView());
        _body.Children.Add(_outputHost);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_body);
        Root = new Border
        {
            Background = Theme.Card, BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 4, 0, 6), Child = stack
        };
    }

    public void SetRunning() { _dot.Foreground = Theme.Accent; Anim.Pulse(_dot); }

    public void SetDone(string output, bool error, bool denied)
    {
        Anim.StopPulse(_dot);
        _dot.Foreground = denied ? Theme.Muted : error ? Theme.Red : Theme.Green;
        _outputHost.Children.Clear();
        if (string.IsNullOrWhiteSpace(output)) return;
        var shown = output.Length > 6000 ? output[..6000] + "\n… (truncated in view)" : output;
        var tb = new TextBox
        {
            Text = shown, IsReadOnly = true, FontFamily = Theme.Mono, FontSize = 12, Background = Theme.Code,
            Foreground = error ? Theme.Red : Theme.Text, BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 8, 10, 8), TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 260
        };
        _outputHost.Children.Add(new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 8, 0, 0), Child = tb, Background = Theme.Code });
    }

    UIElement BuildArgsView()
    {
        JsonNode a;
        try { a = JsonNode.Parse(Call.ArgsJson) ?? new JsonObject(); } catch { a = new JsonObject(); }
        var host = new StackPanel();
        switch (Call.Name)
        {
            case "edit_file":
                host.Children.Add(Diff(a["old_string"]?.ToString() ?? "", a["new_string"]?.ToString() ?? ""));
                break;
            case "write_file":
                {
                    var c = a["content"]?.ToString() ?? "";
                    var lines = c.Replace("\r\n", "\n").Split('\n');
                    var shown = string.Join("\n", lines.Take(40)) + (lines.Length > 40 ? $"\n… +{lines.Length - 40} more lines" : "");
                    host.Children.Add(Diff("", shown));
                    break;
                }
            case "run_command":
                host.Children.Add(new TextBlock { Text = "$ " + a["command"], FontFamily = Theme.Mono, FontSize = 12.5, Foreground = Theme.Text, TextWrapping = TextWrapping.Wrap });
                break;
        }
        return host;
    }

    static UIElement Diff(string oldS, string newS)
    {
        var sp = new StackPanel();
        void AddLines(string s, string prefix, Brush bg)
        {
            if (s.Length == 0) return;
            foreach (var l in s.Replace("\r\n", "\n").Split('\n'))
                sp.Children.Add(new TextBlock { Text = prefix + l, FontFamily = Theme.Mono, FontSize = 12, Background = bg, Padding = new Thickness(8, 1, 8, 1), Foreground = Theme.Text });
        }
        AddLines(oldS, "- ", Theme.DiffDel);
        AddLines(newS, "+ ", Theme.DiffAdd);
        return new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = sp, MaxHeight = 300 };
    }

    public Task<ApprovalResult> AskAsync(bool outside)
    {
        var tcs = new TaskCompletionSource<ApprovalResult>();
        _body.Visibility = Visibility.Visible;
        _dot.Foreground = Theme.Accent;

        var label = new TextBlock
        {
            Text = outside ? "This touches a path outside the project folder. Allow?" : "Allow this action?",
            Foreground = outside ? Theme.Red : Theme.Muted, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0)
        };
        Button Mk(string t, ApprovalResult r, bool primary = false)
        {
            var b = new Button { Content = t, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), FontSize = 12.5 };
            if (primary) b.Style = (Style)Application.Current.FindResource("PrimaryButton");
            b.Click += (_, _) => { _body.Children.Remove(_approvalRow); tcs.TrySetResult(r); };
            return b;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(Mk("Allow", ApprovalResult.Allow, true));
        row.Children.Add(Mk(Call.Name == "run_command" ? "Always allow commands" : "Auto-accept edits", ApprovalResult.AllowAlways));
        row.Children.Add(Mk("Deny", ApprovalResult.Deny));
        _approvalRow = new Border { Margin = new Thickness(0, 10, 0, 0), Child = row };
        _body.Children.Insert(0, _approvalRow);
        return tcs.Task;
    }
}
