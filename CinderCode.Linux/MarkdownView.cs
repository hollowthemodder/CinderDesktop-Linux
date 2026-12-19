using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentCode;

/// <summary>Rich Avalonia markdown renderer: headings, bold/italic/strike, inline code, links, fenced code blocks with copy, lists, quotes, and think blocks.</summary>
public static class MarkdownView
{
    static readonly Regex ThinkRegex = new(@"<(?:think|thinking|thought|reasoning)>([\s\S]*?)(?:</(?:think|thinking|thought|reasoning)>|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex HeadingRegex = new(@"^\s{0,3}(#{1,6})\s+(.*?)(?:\s+#+)?$", RegexOptions.Compiled);
    static readonly Regex ListRegex = new(@"^(\s*)([-*+•]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
    static readonly Regex HrRegex = new(@"^\s{0,3}([-*_])\s*(\1\s*){2,}$", RegexOptions.Compiled);
    static readonly Regex InlineRegex = new(
        @"(`[^`\n]+`)" +
        @"|(\[[^\]\n]+\]\(https?://[^)\s]+\))" +
        @"|(\*\*\*[^*\n](?:[^*\n]|\*(?!\*\*))*?[^*\n]?\*\*\*)" +
        @"|(\*\*[^*\n](?:[^*\n]|\*(?!\*))*?[^*\n]?\*\*)" +
        @"|(__[^_\n](?:[^_\n]|_(?!_))*?[^_\n]?__)" +
        @"|(~~[^~\n]+~~)" +
        @"|((?<![\w\\])\*[^*\s\n](?:[^*\n]*?[^*\s\n])?\*(?![\w*]))" +
        @"|((?<![\w\\])_[^_\s\n](?:[^_\n]*?[^_\s\n])?_(?![\w_]))",
        RegexOptions.Compiled);

    public static void Render(StackPanel host, string rawText, double fontSize = 14.5, bool expandThinking = false)
    {
        if (string.IsNullOrEmpty(rawText)) return;

        int pos = 0;
        foreach (Match m in ThinkRegex.Matches(rawText))
        {
            if (m.Index > pos) RenderMarkdown(host, rawText[pos..m.Index], fontSize);
            var thought = m.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(thought))
                host.Children.Add(BuildThinkCardParts(thought, expandThinking).card);
            pos = m.Index + m.Length;
        }
        if (pos < rawText.Length) RenderMarkdown(host, rawText[pos..], fontSize);
    }

    public static (Border card, SelectableTextBlock body) BuildThinkCardParts(string thought, bool expanded)
    {
        bool open = expanded;
        var body = new SelectableTextBlock
        {
            Text = thought, TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
            LineHeight = 18, Margin = new Thickness(0, 6, 0, 0), IsVisible = open
        };
        CTheme.Bind(body, TextBlock.ForegroundProperty, "Muted");
        var arrow = new TextBlock { Text = open ? "▾" : "▸", FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
        CTheme.Bind(arrow, TextBlock.ForegroundProperty, "Muted");
        var title = new TextBlock { Text = "Thought process", FontSize = 12, FontWeight = FontWeight.Medium };
        CTheme.Bind(title, TextBlock.ForegroundProperty, "Muted");
        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Cursor = new Cursor(StandardCursorType.Hand) };
        hdr.Children.Add(arrow);
        hdr.Children.Add(title);

        var sp = new StackPanel();
        sp.Children.Add(hdr);
        sp.Children.Add(body);
        hdr.PointerPressed += (_, _) =>
        {
            open = !open;
            body.IsVisible = open;
            arrow.Text = open ? "▾" : "▸";
        };
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 6), Margin = new Thickness(0, 0, 0, 6),
            Child = sp
        };
        CTheme.Bind(card, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(card, Border.BorderBrushProperty, "Border");
        return (card, body);
    }

    static void RenderMarkdown(StackPanel host, string md, double fontSize)
    {
        var lines = md.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();
        int i = 0;

        void FlushPara()
        {
            if (para.Count == 0) return;
            var txt = string.Join(" ", para.Select(x => x.TrimEnd())).Trim();
            para.Clear();
            if (txt.Length > 0) host.Children.Add(BuildRichText(txt, fontSize, CTheme.Text));
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushPara();
                var lang = trimmed[3..].Trim();
                i++;
                var codeLines = new List<string>();
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                host.Children.Add(BuildCodeBlock(lang, string.Join("\n", codeLines)));
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushPara();
                i++;
                continue;
            }

            if (HrRegex.IsMatch(line))
            {
                FlushPara();
                var hr = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8), Opacity = 0.7 };
                CTheme.Bind(hr, Border.BackgroundProperty, "Border");
                host.Children.Add(hr);
                i++;
                continue;
            }

            var hm = HeadingRegex.Match(line);
            if (hm.Success)
            {
                FlushPara();
                int lvl = hm.Groups[1].Value.Length;
                double sz = lvl switch { 1 => fontSize + 6, 2 => fontSize + 4, 3 => fontSize + 2, _ => fontSize + 0.5 };
                var tb = BuildRichText(hm.Groups[2].Value, sz, CTheme.Text, boldDefault: true);
                tb.Margin = new Thickness(0, lvl <= 2 ? 8 : 5, 0, 3);
                host.Children.Add(tb);
                i++;
                continue;
            }

            if (trimmed.StartsWith(">"))
            {
                FlushPara();
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith(">"))
                {
                    var ql = lines[i].TrimStart();
                    quoteLines.Add(ql.Length > 1 && ql[1] == ' ' ? ql[2..] : ql[1..]);
                    i++;
                }
                var qb = new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 4, 4, 4),
                    Margin = new Thickness(0, 4, 0, 4),
                    Child = BuildRichText(string.Join("\n", quoteLines), fontSize - 0.5, CTheme.Muted)
                };
                CTheme.Bind(qb, Border.BorderBrushProperty, "Accent");
                host.Children.Add(qb);
                continue;
            }

            if (trimmed.StartsWith("|") && i + 1 < lines.Length && IsTableSep(lines[i + 1]))
            {
                FlushPara();
                var headerCells = SplitTableRow(line);
                i += 2;
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith("|"))
                {
                    rows.Add(SplitTableRow(lines[i]));
                    i++;
                }
                host.Children.Add(BuildTable(headerCells, rows, fontSize));
                continue;
            }

            var lm = ListRegex.Match(line);
            if (lm.Success)
            {
                FlushPara();
                int indent = Math.Min(3, lm.Groups[1].Value.Length / 2);
                string marker = lm.Groups[2].Value;
                bool ordered = char.IsDigit(marker[0]);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(indent * 16 + 4, 1, 0, 2) };
                var bullet = new TextBlock
                {
                    Text = ordered ? marker + " " : "• ",
                    FontSize = fontSize, FontWeight = FontWeight.SemiBold, Foreground = CTheme.Accent,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                CTheme.Bind(bullet, TextBlock.ForegroundProperty, "Accent");
                var body = BuildRichText(lm.Groups[3].Value, fontSize, CTheme.Text);
                Grid.SetColumn(body, 1);
                row.Children.Add(bullet);
                row.Children.Add(body);
                host.Children.Add(row);
                i++;
                continue;
            }

            para.Add(line);
            i++;
        }
        FlushPara();
    }

    public static SelectableTextBlock BuildRichText(string text, double fontSize, IBrush defaultFg, bool boldDefault = false)
    {
        var tb = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = fontSize,
            FontWeight = boldDefault ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = defaultFg,
            LineHeight = fontSize * 1.45
        };
        if (ReferenceEquals(defaultFg, CTheme.Text))
            CTheme.Bind(tb, TextBlock.ForegroundProperty, "Text");
        else if (ReferenceEquals(defaultFg, CTheme.Muted))
            CTheme.Bind(tb, TextBlock.ForegroundProperty, "Muted");
        PopulateInlines(tb, text, fontSize);
        return tb;
    }

    public static void PopulateInlines(SelectableTextBlock tb, string text, double fontSize)
    {
        tb.Inlines?.Clear();
        int pos = 0;
        foreach (Match m in InlineRegex.Matches(text))
        {
            if (m.Index > pos) tb.Inlines?.Add(new Run(text[pos..m.Index]));
            string tok = m.Value;

            if (tok.StartsWith("`"))
            {
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1), Margin = new Thickness(1, 0),
                    Child = new TextBlock { Text = tok[1..^1], FontFamily = CTheme.Mono, FontSize = Math.Max(11, fontSize - 1.5), Foreground = CTheme.Accent }
                };
                CTheme.Bind(chip, Border.BackgroundProperty, "Card");
                tb.Inlines?.Add(new InlineUIContainer(chip));
            }
            else if (tok.StartsWith("["))
            {
                int sep = tok.IndexOf("](", StringComparison.Ordinal);
                var label = sep > 1 ? tok[1..sep] : tok;
                var url = sep > 1 ? tok[(sep + 2)..^1] : "";
                var linkRun = new Run(label) { Foreground = CTheme.Accent, FontWeight = FontWeight.Medium };
                if (Uri.TryCreate(url, UriKind.Absolute, out _))
                {
                    var btn = new Button
                    {
                        Content = label, Padding = new Thickness(2, 0), BorderThickness = new Thickness(0),
                        Background = Brushes.Transparent, Foreground = CTheme.Accent,
                        FontSize = fontSize, Cursor = new Cursor(StandardCursorType.Hand)
                    };
                    ToolTip.SetTip(btn, url);
                    btn.Click += (_, _) => OpenUrl(url);
                    tb.Inlines?.Add(new InlineUIContainer(btn));
                }
                else tb.Inlines?.Add(linkRun);
            }
            else if (tok.StartsWith("***") || tok.StartsWith("___"))
                tb.Inlines?.Add(new Run(tok[3..^3]) { FontWeight = FontWeight.Bold, FontStyle = FontStyle.Italic });
            else if (tok.StartsWith("**") || tok.StartsWith("__"))
                tb.Inlines?.Add(new Run(tok[2..^2]) { FontWeight = FontWeight.Bold });
            else if (tok.StartsWith("~~"))
                tb.Inlines?.Add(new Run(tok[2..^2]) { TextDecorations = TextDecorations.Strikethrough });
            else if ((tok.StartsWith("*") && tok.EndsWith("*")) || (tok.StartsWith("_") && tok.EndsWith("_")))
                tb.Inlines?.Add(new Run(tok[1..^1]) { FontStyle = FontStyle.Italic });
            else
                tb.Inlines?.Add(new Run(tok));

            pos = m.Index + m.Length;
        }
        if (pos < text.Length) tb.Inlines?.Add(new Run(text[pos..]));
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

    static Control BuildTable(string[] headers, List<string[]> rows, double fontSize)
    {
        int cols = Math.Max(headers.Length, rows.Count > 0 ? rows.Max(r => r.Length) : 1);
        var grid = new Grid();
        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        for (int r = 0; r <= rows.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (int c = 0; c < cols; c++)
        {
            var txt = c < headers.Length ? headers[c] : "";
            var cell = new Border
            {
                Padding = new Thickness(10, 6),
                BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, 1),
                Child = BuildRichText(txt, Math.Max(12, fontSize - 1), CTheme.Text, boldDefault: true)
            };
            CTheme.Bind(cell, Border.BackgroundProperty, "SideBg");
            CTheme.Bind(cell, Border.BorderBrushProperty, "Border");
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (int r = 0; r < rows.Count; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                var txt = c < rows[r].Length ? rows[r][c] : "";
                var cell = new Border
                {
                    Padding = new Thickness(10, 6),
                    BorderThickness = new Thickness(0, 0, c < cols - 1 ? 1 : 0, r < rows.Count - 1 ? 1 : 0),
                    Child = BuildRichText(txt, Math.Max(12, fontSize - 1), CTheme.Text)
                };
                if (r % 2 == 1)
                    CTheme.Bind(cell, Border.BackgroundProperty, "Card");
                CTheme.Bind(cell, Border.BorderBrushProperty, "Border");
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var outer = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            ClipToBounds = true, Margin = new Thickness(0, 4, 0, 10), Child = grid
        };
        CTheme.Bind(outer, Border.BorderBrushProperty, "Border");
        return outer;
    }

    public static (Border card, SelectableTextBlock codeTb, TextBlock langTb) BuildCodeBlockParts(string code, string lang)
    {
        var copyContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { Icons.Muted(Icons.Copy, 12), new TextBlock { Text = "Copy", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center } } };
        var copyBtn = new Button { Content = copyContent, Padding = new Thickness(8, 3), BorderThickness = new Thickness(0) };
        var codeView = new SelectableTextBlock
        {
            Text = code, FontFamily = CTheme.Mono, FontSize = 12.5,
            Padding = new Thickness(12, 8), Foreground = CTheme.Text
        };
        CTheme.Bind(codeView, TextBlock.ForegroundProperty, "Text");

        copyBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(copyBtn)?.Clipboard is { } cb)
            {
                await cb.SetTextAsync(codeView.Text ?? "");
                copyBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { Icons.Accent(Icons.Check, 12), new TextBlock { Text = "Copied", FontSize = 11.5, Foreground = CTheme.Accent, VerticalAlignment = VerticalAlignment.Center } } };
                await Task.Delay(1200);
                copyBtn.Content = copyContent;
            }
        };

        var langTb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang,
            FontFamily = CTheme.Mono, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center
        };
        CTheme.Bind(langTb, TextBlock.ForegroundProperty, "Muted");

        var hdr = new DockPanel { Margin = new Thickness(10, 5) };
        DockPanel.SetDock(copyBtn, Dock.Right);
        hdr.Children.Add(copyBtn);
        hdr.Children.Add(langTb);

        var hdrWrap = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = hdr };
        CTheme.Bind(hdrWrap, Border.BackgroundProperty, "SideBg");
        CTheme.Bind(hdrWrap, Border.BorderBrushProperty, "Border");

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = codeView
        };

        var sp = new StackPanel();
        sp.Children.Add(hdrWrap);
        sp.Children.Add(scroll);

        var outer = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            ClipToBounds = true, Margin = new Thickness(0, 4, 0, 6), Child = sp
        };
        CTheme.Bind(outer, Border.BackgroundProperty, "EditorBg");
        CTheme.Bind(outer, Border.BorderBrushProperty, "Border");
        return (outer, codeView, langTb);
    }

    static Border BuildCodeBlock(string lang, string code) => BuildCodeBlockParts(code, lang).card;

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false }); }
        catch { }
    }
}

/// <summary>Incremental zero-flicker Markdown stream renderer for Linux: freezes completed blocks and updates only the active tail in place.</summary>
public sealed class MdStreamHost
{
    public StackPanel Root { get; } = new();
    readonly double _fontSize;
    readonly bool _expandThinking;

    Border _thinkCard;
    SelectableTextBlock _thinkBody;
    readonly StackPanel _committedPanel = new() { Spacing = 4 };
    int _committedCount;

    readonly Border _tailHost = new();
    SelectableTextBlock _tailPara;
    Border _tailCodeCard;
    SelectableTextBlock _tailCodeTb;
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
                (_thinkCard, _thinkBody) = MarkdownView.BuildThinkCardParts(thoughtSb.ToString(), _expandThinking);
                Root.Children.Insert(0, _thinkCard);
            }
            else if (_thinkBody.Text != thoughtSb.ToString())
            {
                _thinkBody.Text = thoughtSb.ToString();
            }
        }

        if (string.IsNullOrWhiteSpace(body)) return;

        var blocks = SplitTopBlocks(body);
        if (blocks.Count == 0) return;

        while (_committedCount < blocks.Count - 1)
        {
            var sp = new StackPanel { Spacing = 4 };
            MarkdownView.Render(sp, blocks[_committedCount], _fontSize, _expandThinking);
            _committedPanel.Children.Add(sp);
            _committedCount++;
            _lastTailRaw = "";
        }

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
            var codeLines = code.Split('\n').ToList();
            if (codeLines.Count > 0 && codeLines[^1].TrimStart().StartsWith("```"))
                codeLines.RemoveAt(codeLines.Count - 1);
            var cleanCode = string.Join("\n", codeLines);

            if (_tailMode != "code")
            {
                if (_tailCodeCard == null)
                    (_tailCodeCard, _tailCodeTb, _tailCodeLang) = MarkdownView.BuildCodeBlockParts(cleanCode, lang);
                _tailHost.Child = _tailCodeCard;
                _tailMode = "code";
            }
            _tailCodeLang.Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang;
            _tailCodeTb.Text = cleanCode;
        }
        else if (!trimmed.StartsWith("|") && !trimmed.StartsWith(">") &&
                 !Regex.IsMatch(tail, @"^\s*([-*+•]|\d+[.)])\s+"))
        {
            double size = _fontSize;
            FontWeight weight = FontWeight.Normal;
            string content = tail.TrimEnd();
            Thickness margin = new(0, 0, 0, 4);

            var hm = Regex.Match(content, @"^\s{0,3}(#{1,6})\s+(.*?)(?:\s+#+)?$");
            if (hm.Success)
            {
                int lvl = hm.Groups[1].Length;
                size = lvl == 1 ? _fontSize + 6 : lvl == 2 ? _fontSize + 4 : lvl == 3 ? _fontSize + 2 : _fontSize + 0.5;
                weight = FontWeight.SemiBold;
                content = hm.Groups[2].Value;
                margin = new Thickness(0, 6, 0, 3);
            }
            else
            {
                content = string.Join(" ", content.Split('\n').Select(x => x.TrimEnd()));
            }

            if (_tailMode != "para")
            {
                _tailPara ??= new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
                CTheme.Bind(_tailPara, TextBlock.ForegroundProperty, "Text");
                _tailHost.Child = _tailPara;
                _tailMode = "para";
            }

            _tailPara.FontSize = size;
            _tailPara.FontWeight = weight;
            _tailPara.LineHeight = size * 1.45;
            _tailPara.Margin = margin;
            MarkdownView.PopulateInlines(_tailPara, content, size);
        }
        else
        {
            var now = DateTime.UtcNow;
            if (_tailMode == "misc" && (now - _lastMiscRenderUtc).TotalMilliseconds < 120)
                return;
            _lastMiscRenderUtc = now;
            var sp = new StackPanel { Spacing = 4 };
            MarkdownView.Render(sp, tail, _fontSize, _expandThinking);
            _tailHost.Child = sp;
            _tailMode = "misc";
        }
    }

    static List<string> SplitTopBlocks(string body)
    {
        var blocks = new List<string>();
        var lines = body.Replace("\r\n", "\n").Split('\n');
        var cur = new System.Text.StringBuilder();
        bool inCode = false;

        void Flush()
        {
            var s = cur.ToString().TrimEnd('\n');
            if (!string.IsNullOrWhiteSpace(s)) blocks.Add(s);
            cur.Clear();
        }

        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    if (cur.Length > 0) Flush();
                    inCode = true;
                    cur.Append(line).Append('\n');
                }
                else
                {
                    cur.Append(line).Append('\n');
                    inCode = false;
                    Flush();
                }
                continue;
            }

            if (!inCode && string.IsNullOrWhiteSpace(line))
            {
                if (cur.Length > 0) Flush();
                continue;
            }
            cur.Append(line).Append('\n');
        }
        if (cur.Length > 0)
        {
            var s = cur.ToString().TrimEnd('\n');
            if (!string.IsNullOrWhiteSpace(s)) blocks.Add(s);
        }
        return blocks;
    }
}
