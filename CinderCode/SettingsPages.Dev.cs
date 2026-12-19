using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentCode.Llm;
using AgentCode.Panels;
using Microsoft.Win32;

namespace AgentCode;

public partial class SettingsWindow
{
    // =========================================================================
    // 7. TERMINAL
    // =========================================================================
    FrameworkElement BuildTerminalPage()
    {
        var sp = _ui.CreatePage("terminal", "Terminal", "Shell detection, appearance, environment variables, and agent terminal access.", () =>
        {
            _work.Terminal = new TerminalSettings();
            RebuildAllPages();
            SelectSection("terminal");
            MarkDirty();
        });

        var t = _work.Terminal;
        var shells = TerminalPanel.DetectShells();
        var shellWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        foreach (var sh in shells)
        {
            var pill = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 6, 4) };
            pill.SetResourceReference(Border.BackgroundProperty, "Card");
            pill.SetResourceReference(Border.BorderBrushProperty, "Border");
            pill.Child = new TextBlock
            {
                Text = $"{sh.Name}: {(sh.Available ? "Detected" : "Not found")}",
                FontSize = 12,
                Foreground = sh.Available ? Theme.Green : Theme.Muted
            };
            shellWrap.Children.Add(pill);
        }

        sp.Children.Add(_ui.Group("Detected Shells", "Available shells detected on this system.", shellWrap));
        sp.Children.Add(_ui.Group("Shell & Behavior", null,
            _ui.DropdownRow("terminal", "Terminal", "Default shell", "Shell opened for new terminal tabs.",
                new[] { "Auto", "PowerShell", "CMD", "Bash", "Zsh" }, t.DefaultShell, v => t.DefaultShell = v),
            _ui.PathRow("terminal", "Terminal", "Default working directory", "Leave blank to use active workspace.",
                t.DefaultWorkingDir, v => t.DefaultWorkingDir = v),
            _ui.SliderRow("terminal", "Terminal", "Command execution timeout", "Max seconds before agent commands time out.",
                10, 600, 10, t.CommandTimeoutSeconds, v => $"{(int)v}s", v => t.CommandTimeoutSeconds = (int)v),
            _ui.ToggleRow("terminal", "Terminal", "Allow AI agent terminal tools", "Let the agent create sessions, run commands, read output, and stop processes.",
                t.AllowAgentTerminal, v => t.AllowAgentTerminal = v),
            _ui.ToggleRow("terminal", "Terminal", "Persist terminal sessions", "Keep open shell tabs running across chat turns.",
                t.PersistAcrossSessions, v => t.PersistAcrossSessions = v),
            _ui.ToggleRow("terminal", "Terminal", "Clear terminal on new session", "Clear active terminal output when starting a new chat.",
                t.ClearOnNewSession, v => t.ClearOnNewSession = v),
            _ui.ToggleRow("terminal", "Terminal", "Preserve command history", "Retain Up/Down arrow command history.",
                t.PreserveHistory, v => t.PreserveHistory = v)
        ));

        var envBox = new TextBox
        {
            AcceptsReturn = true, Height = 72, FontFamily = Theme.Mono, FontSize = 12,
            Text = string.Join(Environment.NewLine, t.EnvironmentVars.Select(kv => $"{kv.Key}={kv.Value}"))
        };
        envBox.TextChanged += (_, _) =>
        {
            t.EnvironmentVars.Clear();
            foreach (var line in envBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) t.EnvironmentVars[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
            MarkDirty();
        };

        sp.Children.Add(_ui.Group("Appearance & Layout", null,
            _ui.DropdownRow("terminal", "Terminal", "Terminal panel position", "Dock terminal at the bottom or right.",
                new[] { "Bottom", "Right" }, t.PanelPosition.ToString(),
                v => { if (Enum.TryParse<PanelDockSide>(v, out var d)) t.PanelPosition = d; }),
            _ui.SliderRow("terminal", "Terminal", "Default panel height / width", "Size in pixels when docked.",
                140, 520, 20, t.PanelHeight, v => $"{(int)v}px", v => t.PanelHeight = v),
            _ui.TextRow("terminal", "Terminal", "Terminal font family", "Monospace font for terminal text.",
                t.FontFamily, v => t.FontFamily = v),
            _ui.SliderRow("terminal", "Terminal", "Terminal font size", "Font size in points.",
                10, 22, 0.5, t.FontSize, v => $"{v:0.#}px", v => t.FontSize = v),
            _ui.DropdownRow("terminal", "Terminal", "Terminal font weight", "Font thickness.",
                new[] { "Normal", "Medium", "SemiBold" }, t.FontWeight, v => t.FontWeight = v),
            _ui.DropdownRow("terminal", "Terminal", "Cursor style", "Input cursor shape.",
                new[] { "Block", "Bar", "Underline" }, t.CursorStyle, v => t.CursorStyle = v),
            _ui.ToggleRow("terminal", "Terminal", "Cursor blinking", "Pulse the terminal cursor.",
                t.CursorBlinking, v => t.CursorBlinking = v),
            _ui.SliderRow("terminal", "Terminal", "Background opacity", "Transparency of the terminal panel.",
                0.5, 1.0, 0.05, t.BackgroundOpacity, v => $"{(int)(v * 100)}%", v => t.BackgroundOpacity = v),
            _ui.SliderRow("terminal", "Terminal", "Scrollback buffer", "Max lines retained per tab.",
                200, 10000, 200, t.ScrollbackLines, v => $"{(int)v}", v => t.ScrollbackLines = (int)v),
            Labeled("Terminal environment variables (KEY=VALUE)", envBox)
        ));

        return sp;
    }

    // =========================================================================
    // 8. BROWSER
    // =========================================================================
    FrameworkElement BuildBrowserPage()
    {
        var sp = _ui.CreatePage("browser", "Browser", "Built-in Chromium WebView2 browser, responsive viewports, localhost detection, and security.", () =>
        {
            _work.Browser = new BrowserSettings();
            RebuildAllPages();
            SelectSection("browser");
            MarkDirty();
        });

        var b = _work.Browser;
        sp.Children.Add(_ui.Group("General & Viewports", null,
            _ui.TextRow("browser", "Browser", "Homepage URL", "Opened automatically in new browser tabs.",
                b.Homepage, v => b.Homepage = v.Trim()),
            _ui.SliderRow("browser", "Browser", "Default zoom", "Initial zoom level for browser tabs.",
                0.5, 2.0, 0.1, b.DefaultZoom, v => $"{(int)(v * 100)}%", v => b.DefaultZoom = v),
            _ui.DropdownRow("browser", "Browser", "Default viewport", "Responsive testing preset.",
                new[] { "Desktop", "Tablet", "Mobile", "Custom" }, b.DefaultViewport, v => b.DefaultViewport = v),
            _ui.TextRow("browser", "Browser", "Custom viewport width", "Used when viewport is set to Custom.",
                b.CustomViewportWidth.ToString(), v => { if (int.TryParse(v, out int n)) b.CustomViewportWidth = Math.Clamp(n, 320, 3840); }, width: 100),
            _ui.TextRow("browser", "Browser", "Custom viewport height", "Used when viewport is set to Custom.",
                b.CustomViewportHeight.ToString(), v => { if (int.TryParse(v, out int n)) b.CustomViewportHeight = Math.Clamp(n, 240, 2160); }, width: 100),
            _ui.ToggleRow("browser", "Browser", "Auto-detect local development servers", "Scan common localhost dev ports (3000, 5173, 8080, etc.) for 1-click preview.",
                b.AutoDetectLocalhost, v => b.AutoDetectLocalhost = v)
        ));

        var clearHistBtn = new Button { Content = "Clear browsing history", HorizontalAlignment = HorizontalAlignment.Left };
        clearHistBtn.Click += (_, _) => { b.History.Clear(); MarkDirty(); ShowToast("Browser history cleared."); };

        sp.Children.Add(_ui.Group("Security & AI Browser Integration", null,
            _ui.ToggleRow("browser", "Browser", "Allow AI browser access", "Expose browser_navigate, inspect, click, type, screenshot, and console tools.",
                b.AllowAgentBrowser, v => b.AllowAgentBrowser = v),
            _ui.ToggleRow("browser", "Browser", "Confirm before navigating to external websites", "Require approval when the agent navigates outside localhost.",
                b.ConfirmExternalNavigation, v => b.ConfirmExternalNavigation = v),
            _ui.ToggleRow("browser", "Browser", "Allow localhost websites", "Permit previewing local dev servers.",
                b.AllowLocalhost, v => b.AllowLocalhost = v),
            _ui.ToggleRow("browser", "Browser", "Block file:// local file access", "Prevent pages from navigating to local filesystem URLs.",
                b.BlockLocalFiles, v => b.BlockLocalFiles = v),
            _ui.ToggleRow("browser", "Browser", "Isolate browser sessions", "Use a separate temporary WebView2 profile folder per app run.",
                b.IsolateSessions, v => b.IsolateSessions = v),
            _ui.ListEditorRow("browser", "Browser", "Restricted domains / URL patterns", "URLs matching these substrings are blocked.",
                b.RestrictedDomains, "e.g. internal-admin.corp"),
            clearHistBtn
        ));

        return sp;
    }

    // =========================================================================
    // 9. EDITOR
    // =========================================================================
    FrameworkElement BuildEditorPage()
    {
        var sp = _ui.CreatePage("editor", "Editor", "Code viewer/editor typography, formatting, saving, and diff preferences.", () =>
        {
            _work.Editor = new EditorSettings();
            RebuildAllPages();
            SelectSection("editor");
            MarkDirty();
        });

        var ed = _work.Editor;
        sp.Children.Add(_ui.Group("Typography & Display", null,
            _ui.DropdownRow("editor", "Editor", "Default programming language", "Default syntax language hint.",
                new[] { "csharp", "typescript", "javascript", "python", "json", "powershell", "html", "css", "markdown" }, ed.DefaultLanguage, v => ed.DefaultLanguage = v),
            _ui.TextRow("editor", "Editor", "Editor font family", "Monospace font for code editor.",
                ed.FontFamily, v => ed.FontFamily = v),
            _ui.SliderRow("editor", "Editor", "Editor font size", "Code font size in points.",
                10, 24, 0.5, ed.FontSize, v => $"{v:0.#}px", v => ed.FontSize = v),
            _ui.DropdownRow("editor", "Editor", "Font weight", "Font weight in editor.",
                new[] { "Normal", "Medium", "SemiBold" }, ed.FontWeight, v => ed.FontWeight = v),
            _ui.SliderRow("editor", "Editor", "Line height", "Line spacing multiplier.",
                1.1, 2.2, 0.05, ed.LineHeight, v => $"{v:0.00}", v => ed.LineHeight = v),
            _ui.ToggleRow("editor", "Editor", "Word wrapping", "Wrap long lines inside the editor viewport.", ed.WordWrap, v => ed.WordWrap = v),
            _ui.ToggleRow("editor", "Editor", "Line numbers", "Show line number gutter.", ed.ShowLineNumbers, v => ed.ShowLineNumbers = v),
            _ui.ToggleRow("editor", "Editor", "Minimap", "Show miniature code overview on the right.", ed.ShowMinimap, v => ed.ShowMinimap = v),
            _ui.ToggleRow("editor", "Editor", "Bracket pair colorization", "Highlight matching brackets near caret.", ed.BracketPairColorization, v => ed.BracketPairColorization = v),
            _ui.ToggleRow("editor", "Editor", "Syntax highlighting", "Colorize code tokens in Syntax preview.", ed.SyntaxHighlighting, v => ed.SyntaxHighlighting = v)
        ));

        sp.Children.Add(_ui.Group("Formatting, Files & Layout", null,
            _ui.SliderRow("editor", "Editor", "Tab size", "Spaces per indentation level.",
                2, 8, 1, ed.TabSize, v => $"{(int)v}", v => ed.TabSize = (int)v),
            _ui.ToggleRow("editor", "Editor", "Insert spaces for Tab", "When off, inserts literal Tab characters.", ed.InsertSpaces, v => ed.InsertSpaces = v),
            _ui.ToggleRow("editor", "Editor", "Automatic saving", "Auto-save modified files after short idle.", ed.AutoSave, v => ed.AutoSave = v),
            _ui.ToggleRow("editor", "Editor", "Format on save", "Trim trailing whitespace and normalize indentation when saving.", ed.FormatOnSave, v => ed.FormatOnSave = v),
            _ui.ToggleRow("editor", "Editor", "Automatic formatting", "Apply formatting rules automatically on save.", ed.AutoFormat, v => ed.AutoFormat = v),
            _ui.DropdownRow("editor", "Editor", "File encoding", "Encoding used when saving files from the editor.",
                new[] { "utf-8", "utf-8-bom", "ascii" }, ed.FileEncoding, v => ed.FileEncoding = v),
            _ui.ToggleRow("editor", "Editor", "Diff preview", "Enable inline diff preview mode in editor.", ed.DiffPreview, v => ed.DiffPreview = v),
            _ui.ToggleRow("editor", "Editor", "File modification confirmation", "Prompt before manually saving unsaved changes.", ed.ConfirmFileModifications, v => ed.ConfirmFileModifications = v),
            _ui.DropdownRow("editor", "Editor", "Default editor layout", "Single pane or split comparison pane.",
                new[] { "Single", "Split" }, ed.DefaultLayout, v => ed.DefaultLayout = v),
            _ui.DropdownRow("editor", "Editor", "Split editor orientation", "Side-by-side (Vertical) or stacked (Horizontal).",
                new[] { "Vertical", "Horizontal" }, ed.SplitOrientation.ToString(),
                v => { if (Enum.TryParse<SplitOrientation>(v, out var so)) ed.SplitOrientation = so; }),
            _ui.SliderRow("editor", "Editor", "Max file size for indexing (KB)", "Skip files larger than this in quick search.",
                64, 10240, 64, ed.MaxIndexFileSizeKb, v => $"{(int)v} KB", v => ed.MaxIndexFileSizeKb = (int)v),
            _ui.ListEditorRow("editor", "Editor", "Excluded directories", "Folders skipped during quick file search.", ed.ExcludedDirectories, "e.g. build")
        ));

        return sp;
    }

    // =========================================================================
    // 10. GIT
    // =========================================================================
    FrameworkElement BuildGitPage()
    {
        var sp = _ui.CreatePage("git", "Git", "Repository detection, branch badges, commit confirmation, checkpoints, and sensitive file protection.", () =>
        {
            _work.Git = new GitSettings();
            RebuildAllPages();
            SelectSection("git");
            MarkDirty();
        });

        var g = _work.Git;
        sp.Children.Add(_ui.Group("Repository & Workflow", null,
            _ui.ToggleRow("git", "Git", "Automatically detect Git repositories", "Scan active workspace for .git repositories.",
                g.AutoDetectRepos, v => g.AutoDetectRepos = v),
            _ui.ToggleRow("git", "Git", "Show current branch", "Display active branch chip in the main window.",
                g.ShowCurrentBranch, v => g.ShowCurrentBranch = v),
            _ui.ToggleRow("git", "Git", "Confirm before committing", "Prompt before creating commits from the Git panel.",
                g.ConfirmCommits, v => g.ConfirmCommits = v),
            _ui.ToggleRow("git", "Git", "Automatic change summaries", "Allow AI commit summary generation in Git panel.",
                g.AutoChangeSummaries, v => g.AutoChangeSummaries = v),
            _ui.ToggleRow("git", "Git", "Allow agent branch creation", "Permit the agent to create branches with git_branch.",
                g.AllowAgentBranchCreate, v => g.AllowAgentBranchCreate = v),
            _ui.ToggleRow("git", "Git", "Allow agent commits", "Permit the agent to run git_commit (blocked when off).",
                g.AllowAgentCommit, v => g.AllowAgentCommit = v),
            _ui.ToggleRow("git", "Git", "Automatic change checkpoints", "Create stash checkpoints before automated runs when dirty.",
                g.AutoCheckpoints, v => g.AutoCheckpoints = v),
            _ui.ListEditorRow("git", "Git", "Excluded sensitive files", "Warn or block commits touching these patterns.",
                g.ExcludedSensitiveFiles, "e.g. *.key")
        ));

        return sp;
    }

    // =========================================================================
    // 11. APPEARANCE
    // =========================================================================
    FrameworkElement BuildAppearancePage()
    {
        var sp = _ui.CreatePage("appearance", "Appearance", "Built-in themes, custom colors, typography, density, and live instant preview.", () =>
        {
            _work.Appearance = new AppearanceSettings();
            _work.ChatFontSize = 14.5;
            _work.ShowModelBadge = true;
            _work.ExpandThinking = false;
            ThemeManager.Apply(_work);
            RebuildAllPages();
            SelectSection("appearance");
            MarkDirty();
        });

        var ap = _work.Appearance;
        void ApplyLive()
        {
            ThemeManager.Apply(_work);
            UpdateNavHighlights();
            MarkDirty();
        }

        // Theme selector + color swatches
        var impThemeBtn = new Button { Content = "Import theme JSON…", Padding = new Thickness(12, 5, 12, 5), FontSize = 12, Margin = new Thickness(0, 0, 8, 0) };
        var expThemeBtn = new Button { Content = "Export theme JSON…", Padding = new Thickness(12, 5, 12, 5), FontSize = 12 };
        impThemeBtn.Click += (_, _) =>
        {
            var d = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (d.ShowDialog(this) != true) return;
            try
            {
                ap.CustomTheme = JsonSerializer.Deserialize<ThemePreset>(File.ReadAllText(d.FileName)) ?? throw new Exception("Invalid theme");
                ap.ThemeName = "Custom";
                ApplyLive();
                RebuildAllPages();
                SelectSection("appearance");
                ShowToast("Imported custom theme.");
            }
            catch (Exception ex) { ShowToast("Theme import failed: " + ex.Message, true); }
        };
        expThemeBtn.Click += (_, _) =>
        {
            var d = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = $"{ThemeManager.Current.Name.ToLowerInvariant()}-theme.json" };
            if (d.ShowDialog(this) != true) return;
            File.WriteAllText(d.FileName, JsonSerializer.Serialize(ThemeManager.Current, new JsonSerializerOptions { WriteIndented = true }));
            ShowToast("Exported theme to " + Path.GetFileName(d.FileName));
        };
        var themeIoRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        themeIoRow.Children.Add(impThemeBtn);
        themeIoRow.Children.Add(expThemeBtn);

        sp.Children.Add(_ui.Group("Theme & Colors", "All theme changes apply immediately across every window and panel.",
            _ui.DropdownRow("appearance", "Appearance", "Color theme", "Built-in themes plus System and Custom.",
                ThemeManager.AllThemeNames(), ap.ThemeName, v => { ap.ThemeName = v; ApplyLive(); }),
            _ui.TextRow("appearance", "Appearance", "Custom accent color (hex)", "Overrides theme accent (e.g. #D97757, #58A6FF). Leave blank for theme default.",
                ap.AccentColor, v => { ap.AccentColor = v.Trim(); ApplyLive(); }, width: 140),
            _ui.TextRow("appearance", "Appearance", "Custom UI background (hex)", "Overrides main background (e.g. #191919). Leave blank for default.",
                ap.CustomUiBg, v => { ap.CustomUiBg = v.Trim(); ApplyLive(); }, width: 140),
            _ui.TextRow("appearance", "Appearance", "Custom editor background (hex)", "Overrides code/editor background (e.g. #141414).",
                ap.CustomEditorBg, v => { ap.CustomEditorBg = v.Trim(); ApplyLive(); }, width: 140),
            themeIoRow
        ));

        sp.Children.Add(_ui.Group("Layout, Typography & Effects", null,
            _ui.DropdownRow("appearance", "Appearance", "Sidebar position", "Place session sidebar on Left or Right.",
                new[] { "Left", "Right" }, ap.SidebarPosition.ToString(),
                v => { if (Enum.TryParse<SidebarSide>(v, out var side)) { ap.SidebarPosition = side; ApplyLive(); } }),
            _ui.TextRow("appearance", "Appearance", "UI font family", "Font family for menus and labels.",
                ap.UiFontFamily, v => { ap.UiFontFamily = v; ApplyLive(); }),
            _ui.SliderRow("appearance", "Appearance", "UI font size", "Global UI font size.",
                11, 18, 0.5, ap.UiFontSize, v => $"{v:0.#}px", v => { ap.UiFontSize = v; ApplyLive(); }),
            _ui.SliderRow("appearance", "Appearance", "Chat message font size", "Font size in chat transcript.",
                12, 20, 0.5, _work.ChatFontSize, v => $"{v:0.#}px", v => _work.ChatFontSize = v),
            _ui.SliderRow("appearance", "Appearance", "Line height", "Text line spacing multiplier.",
                1.2, 2.0, 0.05, ap.LineHeight, v => $"{v:0.00}", v => { ap.LineHeight = v; ApplyLive(); }),
            _ui.ToggleRow("appearance", "Appearance", "Squared corners", "Use crisp squared corners instead of rounded corners.",
                ap.SquaredCorners, v => { ap.SquaredCorners = v; ApplyLive(); }),
            _ui.ToggleRow("appearance", "Appearance", "Compact mode", "Tighter padding and denser layout (off = Comfortable mode).",
                ap.CompactMode, v => { ap.CompactMode = v; ApplyLive(); }),
            _ui.SliderRow("appearance", "Appearance", "Window opacity", "Transparency effect for application windows.",
                0.75, 1.0, 0.05, ap.WindowOpacity, v => $"{(int)(v * 100)}%", v => { ap.WindowOpacity = v; ApplyLive(); }),
            _ui.ToggleRow("appearance", "Appearance", "Enable animations", "Smooth transitions, hover fades, and pop-ins.",
                ap.EnableAnimations, v => { ap.EnableAnimations = v; ApplyLive(); }),
            _ui.ToggleRow("appearance", "Appearance", "Show model badge on assistant replies", "Display active model name next to Cinder header.",
                _work.ShowModelBadge, v => _work.ShowModelBadge = v),
            _ui.ToggleRow("appearance", "Appearance", "Expand Thought process blocks automatically", "Show reasoning blocks expanded by default.",
                _work.ExpandThinking, v => _work.ExpandThinking = v)
        ));

        return sp;
    }

    // =========================================================================
    // 12. KEYBOARD SHORTCUTS
    // =========================================================================
    FrameworkElement BuildShortcutsPage()
    {
        var sp = _ui.CreatePage("shortcuts", "Keyboard Shortcuts", "Click any shortcut to rebind it. Conflicting bindings are flagged automatically.", () =>
        {
            _work.Shortcuts = DefaultShortcuts.Create();
            RebuildAllPages();
            SelectSection("shortcuts");
            MarkDirty();
        });

        var listStack = new StackPanel();
        void RefreshRows()
        {
            listStack.Children.Clear();
            var counts = _work.Shortcuts.Where(s => !string.IsNullOrWhiteSpace(s.Gesture))
                .GroupBy(s => s.Gesture, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            foreach (var b in _work.Shortcuts)
            {
                var binding = b;
                bool conflict = !string.IsNullOrWhiteSpace(b.Gesture) && counts.TryGetValue(b.Gesture, out int c) && c > 1;
                var dp = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };

                var keyBtn = new Button
                {
                    Content = string.IsNullOrWhiteSpace(binding.Gesture) ? "(Unbound)" : binding.Gesture,
                    FontFamily = Theme.Mono, FontSize = 12, MinWidth = 150,
                    BorderBrush = conflict ? Theme.Red : Theme.Border
                };
                keyBtn.ToolTip = conflict ? "Conflict: another action uses this shortcut!" : "Click then press new key combination (Esc to cancel, Backspace to clear)";
                keyBtn.Click += (_, _) =>
                {
                    keyBtn.Content = "Press keys…";
                    keyBtn.Focus();
                    KeyEventHandler handler = null;
                    handler = (_, ke) =>
                    {
                        var k = ke.Key == Key.System ? ke.SystemKey : ke.Key;
                        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
                            return;
                        ke.Handled = true;
                        keyBtn.PreviewKeyDown -= handler;
                        if (k == Key.Escape) { RefreshRows(); return; }
                        if (k == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
                        {
                            binding.Gesture = "";
                        }
                        else
                        {
                            var mods = new List<string>();
                            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods.Add("Ctrl");
                            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods.Add("Shift");
                            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods.Add("Alt");
                            mods.Add(k.ToString());
                            binding.Gesture = string.Join("+", mods);
                        }
                        MarkDirty();
                        RefreshRows();
                    };
                    keyBtn.PreviewKeyDown += handler;
                };

                DockPanel.SetDock(keyBtn, Dock.Right);
                dp.Children.Add(keyBtn);

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(new TextBlock { Text = binding.Label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                if (conflict)
                    left.Children.Add(new TextBlock { Text = "  ⚠ Conflict", FontSize = 11.5, Foreground = Theme.Red, VerticalAlignment = VerticalAlignment.Center });
                dp.Children.Add(left);
                listStack.Children.Add(dp);
                _ui.SearchIndex.Add(new SettingSearchItem("shortcuts", "Keyboard Shortcuts", binding.Label, binding.Gesture, dp));
            }
        }
        RefreshRows();
        sp.Children.Add(_ui.Group("Keybindings", "Changes take effect immediately after saving or auto-saving.", listStack));
        return sp;
    }

    // =========================================================================
    // 12B. ADDONS & SKILLS (Pi-style packages, skills, prompts & extensions)
    // =========================================================================
    FrameworkElement BuildAddonsPage()
    {
        var sp = _ui.CreatePage("addons", "Addons & Skills", "Install Pi-style packages, SKILL.md skills, prompt templates, and extension tools from Git, npm, URLs, or local folders.", () =>
        {
            _work.Addons.Clear();
            _work.ScanExternalSkillDirs = true;
            AgentCode.Addons.AddonManager.Invalidate();
            RebuildAllPages();
            SelectSection("addons");
            MarkDirty();
        });

        // Install box
        var installRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var installBtn = new Button { Content = "Install", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0) };
        var browseBtn = new Button { Content = "Folder…", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(6, 0, 0, 0) };
        var reloadBtn = new Button { Content = "Reload All", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(6, 0, 0, 0) };
        DockPanel.SetDock(reloadBtn, Dock.Right);
        DockPanel.SetDock(browseBtn, Dock.Right);
        DockPanel.SetDock(installBtn, Dock.Right);
        installRow.Children.Add(reloadBtn);
        installRow.Children.Add(browseBtn);
        installRow.Children.Add(installBtn);

        var srcBox = new TextBox { FontFamily = Theme.Mono, FontSize = 12, ToolTip = "owner/repo, git:url, npm:package, SKILL.md URL, or local directory" };
        installRow.Children.Add(srcBox);

        var pkgHost = new StackPanel();
        var capHost = new StackPanel();

        void RebuildLists()
        {
            pkgHost.Children.Clear();
            if (_work.Addons.Count == 0)
                pkgHost.Children.Add(new TextBlock { Text = "No installed packages yet. Use /install <source> in chat or paste a repo/npm source above.", Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 6) });

            foreach (var ad in _work.Addons.ToList())
            {
                var a = ad;
                var sum = AgentCode.Addons.AddonManager.InspectAddon(a);
                var card = new StackPanel();
                var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

                var rmBtn = new Button { Content = "Remove", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5 };
                rmBtn.Click += async (_, _) =>
                {
                    try
                    {
                        AgentCode.Addons.AddonManager.Remove(_work, a);
                        await McpManager.SyncServersAsync(_work);
                        if (_isClosed) return;
                        RebuildLists();
                        MarkDirty();
                        ShowToast($"Removed '{a.Name}'.");
                    }
                    catch (Exception ex) { App.LogCrash("AddonRemove", ex); if (!_isClosed) ShowToast(ex.Message, true); }
                };
                var updBtn = new Button { Content = "Update", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
                updBtn.Click += async (_, _) =>
                {
                    updBtn.IsEnabled = false;
                    try
                    {
                        var (ok, msg) = await AgentCode.Addons.AddonManager.UpdateAsync(_work, a);
                        if (_isClosed) return;
                        RebuildLists();
                        ShowToast(msg, !ok);
                    }
                    catch (Exception ex) { App.LogCrash("AddonUpdate", ex); if (!_isClosed) ShowToast(ex.Message, true); }
                    finally { if (!_isClosed) updBtn.IsEnabled = true; }
                };
                var openBtn = new Button { Content = "Open", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
                openBtn.Click += (_, _) => { try { if (Directory.Exists(a.InstallPath)) Process.Start("explorer.exe", a.InstallPath); } catch { } };
                var toggle = SettingsPageBuilder.MakeToggleSwitch(a.Enabled, true, async v =>
                {
                    a.Enabled = v;
                    AgentCode.Addons.AddonManager.Invalidate();
                    await McpManager.SyncServersAsync(_work);
                    RebuildLists();
                    MarkDirty();
                });
                toggle.Margin = new Thickness(0, 0, 8, 0);

                DockPanel.SetDock(rmBtn, Dock.Right);
                DockPanel.SetDock(updBtn, Dock.Right);
                DockPanel.SetDock(openBtn, Dock.Right);
                DockPanel.SetDock(toggle, Dock.Right);
                top.Children.Add(rmBtn); top.Children.Add(updBtn); top.Children.Add(openBtn); top.Children.Add(toggle);

                var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftTitle.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
                var typeBadge = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = $"{a.SourceType}{(string.IsNullOrEmpty(a.Version) ? "" : " v" + a.Version)}", FontSize = 10.5, Foreground = Theme.Muted }
                };
                typeBadge.SetResourceReference(Border.BackgroundProperty, "Bg");
                typeBadge.SetResourceReference(Border.BorderBrushProperty, "Border");
                leftTitle.Children.Add(typeBadge);

                var sumBadge = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = sum.FormatBadge(), FontSize = 10.5, Foreground = Theme.Accent }
                };
                sumBadge.SetResourceReference(Border.BackgroundProperty, "Bg");
                sumBadge.SetResourceReference(Border.BorderBrushProperty, "Border");
                leftTitle.Children.Add(sumBadge);
                top.Children.Add(leftTitle);
                card.Children.Add(top);

                card.Children.Add(new TextBlock { Text = a.Source, FontFamily = Theme.Mono, FontSize = 11, Foreground = Theme.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
                if (!string.IsNullOrWhiteSpace(a.Description))
                    card.Children.Add(new TextBlock { Text = a.Description, FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

                var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Child = card };
                b.SetResourceReference(Border.BackgroundProperty, "Card");
                b.SetResourceReference(Border.BorderBrushProperty, "Border");
                pkgHost.Children.Add(b);
            }

            // Loaded capabilities browser
            capHost.Children.Clear();
            var ws = GetActiveSession?.Invoke()?.Folder ?? "";
            var cat = AgentCode.Addons.AddonManager.LoadCatalog(_work, ws, true);

            void AddSectionHeader(string txt) =>
                capHost.Children.Add(new TextBlock { Text = txt, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.Muted, Margin = new Thickness(0, capHost.Children.Count == 0 ? 0 : 10, 0, 4) });

            AddSectionHeader($"Skills ({cat.Skills.Count}) — invoked by the agent or via /skill:<name>");
            if (cat.Skills.Count == 0)
                capHost.Children.Add(new TextBlock { Text = "No skills discovered.", Foreground = Theme.Muted, FontSize = 12 });
            foreach (var sk in cat.Skills)
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 4) };
                var copyBtn = new Button { Content = $"/skill:{sk.Name}", FontFamily = Theme.Mono, FontSize = 11, Padding = new Thickness(7, 2, 7, 2) };
                copyBtn.Click += (_, _) => { Clipboard.SetText($"/skill:{sk.Name}"); ShowToast($"Copied /skill:{sk.Name}"); };
                DockPanel.SetDock(copyBtn, Dock.Right);
                row.Children.Add(copyBtn);
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = $"{sk.Name}  ({sk.SourceLabel})", FontSize = 12.5, FontWeight = FontWeights.Medium });
                if (!string.IsNullOrWhiteSpace(sk.Description))
                    info.Children.Add(new TextBlock { Text = sk.Description, FontSize = 11.5, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap });
                row.Children.Add(info);
                capHost.Children.Add(row);
            }

            AddSectionHeader($"Prompt Templates ({cat.Prompts.Count}) — run in chat with /<name>");
            if (cat.Prompts.Count == 0)
                capHost.Children.Add(new TextBlock { Text = "No prompt templates discovered.", Foreground = Theme.Muted, FontSize = 12 });
            foreach (var pt in cat.Prompts)
                capHost.Children.Add(new TextBlock { Text = $"/{pt.Name} ({pt.SourceLabel}) — {pt.Description}", FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 2) });

            AddSectionHeader($"Extension Tools ({cat.Tools.Count}) & Addon MCP Servers ({cat.McpServers.Count})");
            if (cat.Tools.Count == 0 && cat.McpServers.Count == 0)
                capHost.Children.Add(new TextBlock { Text = "No declarative extension tools or addon MCP servers loaded.", Foreground = Theme.Muted, FontSize = 12 });
            foreach (var t in cat.Tools)
                capHost.Children.Add(new TextBlock { Text = $"• {t.Name} ({t.SourceLabel}) — {t.Description}", FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 2) });
            foreach (var m in cat.McpServers)
                capHost.Children.Add(new TextBlock { Text = $"• MCP '{m.Name}': {m.Command} {m.Args} ({m.Status})", FontSize = 12, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 2) });
        }

        installBtn.Click += async (_, _) =>
        {
            var src = srcBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(src)) { ShowToast("Enter a git repo, npm:package, URL, or folder path.", true); return; }
            installBtn.IsEnabled = false;
            installBtn.Content = "Installing…";
            try
            {
                var (ok, msg, _) = await AgentCode.Addons.AddonManager.InstallAsync(_work, src);
                if (_isClosed) return;
                if (ok) { srcBox.Clear(); MarkDirty(); }
                RebuildLists();
                ShowToast(msg, !ok);
            }
            catch (Exception ex) { App.LogCrash("AddonInstall", ex); if (!_isClosed) ShowToast(ex.Message, true); }
            finally
            {
                if (!_isClosed)
                {
                    installBtn.IsEnabled = true;
                    installBtn.Content = "Install";
                }
            }
        };
        browseBtn.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Select Local Addon or Skill Folder" };
            if (dlg.ShowDialog() == true) srcBox.Text = dlg.FolderName;
        };
        reloadBtn.Click += async (_, _) =>
        {
            try
            {
                AgentCode.Addons.AddonManager.Invalidate();
                await McpManager.SyncServersAsync(_work);
                if (_isClosed) return;
                RebuildLists();
                ShowToast("Reloaded all addons, skills, prompts, and MCP servers.");
            }
            catch (Exception ex) { App.LogCrash("AddonReload", ex); if (!_isClosed) ShowToast(ex.Message, true); }
        };

        var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        void QuickBtn(string label, string value)
        {
            var b = new Button { Content = label, FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => srcBox.Text = value;
            quickRow.Children.Add(b);
        }
        QuickBtn("Preset: Ponytail", "DietrichGebert/ponytail");
        QuickBtn("Preset: REA (npm)", "npm:rea-agents");
        var openPkgs = new Button { Content = "Open packages folder", FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3) };
        openPkgs.Click += (_, _) => { try { Process.Start("explorer.exe", AgentCode.Addons.AddonManager.PackagesDir); } catch { } };
        quickRow.Children.Add(openPkgs);

        RebuildLists();

        sp.Children.Add(_ui.Group("Install Addon Package", "Supports owner/repo, git:url, npm:pkg, SKILL.md / manifest URLs, or local folders (also via /install in chat).",
            installRow,
            quickRow,
            _ui.ToggleRow("addons", "Addons & Skills", "Scan ~/.agents, ~/.claude & ~/.pi skill directories", "Also auto-load global skills and prompts installed by Pi, Claude Code, or other tools.",
                _work.ScanExternalSkillDirs, async v =>
                {
                    try
                    {
                        _work.ScanExternalSkillDirs = v;
                        AgentCode.Addons.AddonManager.Invalidate();
                        await McpManager.SyncServersAsync(_work);
                        if (_isClosed) return;
                        RebuildLists();
                        MarkDirty();
                    }
                    catch (Exception ex) { App.LogCrash("ScanExternalSkillDirs", ex); }
                })
        ));

        sp.Children.Add(_ui.Group("Installed Packages", "Packages stored in %AppData%\\CinderCode\\packages.", pkgHost));
        sp.Children.Add(_ui.Group("Discovered Skills, Prompts & Extensions", $"Project paths checked: .cindercode/, .pi/, .claude/ · Global: {AgentCode.Addons.AddonManager.GlobalSkillsDir}", capHost));

        return sp;
    }

    // =========================================================================
    // 13. MCP & INTEGRATIONS
    // =========================================================================
    FrameworkElement BuildMcpPage()
    {
        var sp = _ui.CreatePage("mcp", "MCP & Integrations", "Manage Model Context Protocol (stdio) servers and lifecycle hooks.", () =>
        {
            _work.McpServers.Clear();
            _work.Hooks.Clear();
            RebuildAllPages();
            SelectSection("mcp");
            MarkDirty();
        });

        // MCP Servers list
        var mcpHost = new StackPanel();
        void RebuildMcp()
        {
            mcpHost.Children.Clear();
            if (_work.McpServers.Count == 0)
                mcpHost.Children.Add(new TextBlock { Text = "No MCP servers configured.", Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) });

            foreach (var srv in _work.McpServers.ToList())
            {
                var s = srv;
                var card = new StackPanel();
                var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var rmBtn = new Button { Content = "Remove", Padding = new Thickness(8, 3, 8, 3), FontSize = 11.5 };
                rmBtn.Click += (_, _) => { _work.McpServers.Remove(s); RebuildMcp(); MarkDirty(); };
                var enToggle = SettingsPageBuilder.MakeToggleSwitch(s.Enabled, true, v => { s.Enabled = v; MarkDirty(); });
                enToggle.Margin = new Thickness(0, 0, 8, 0);
                var stText = new TextBlock { Text = $"{s.Status} ({s.ToolCount} tools)", FontSize = 11.5, Foreground = s.Status == "Connected" ? Theme.Green : Theme.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(rmBtn, Dock.Right);
                DockPanel.SetDock(enToggle, Dock.Right);
                DockPanel.SetDock(stText, Dock.Right);
                top.Children.Add(rmBtn); top.Children.Add(enToggle); top.Children.Add(stText);

                var nameTb = new TextBox { Text = s.Name, Width = 160, FontSize = 12.5 };
                nameTb.TextChanged += (_, _) => { s.Name = nameTb.Text.Trim(); MarkDirty(); };
                top.Children.Add(nameTb);
                card.Children.Add(top);

                var cmdGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                cmdGrid.ColumnDefinitions.Add(new ColumnDefinition()); cmdGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) }); cmdGrid.ColumnDefinitions.Add(new ColumnDefinition());
                var cmdTb = new TextBox { Text = s.Command, FontFamily = Theme.Mono, FontSize = 12, ToolTip = "Executable command (e.g. npx, uvx, python)" };
                var argTb = new TextBox { Text = s.Args, FontFamily = Theme.Mono, FontSize = 12, ToolTip = "Arguments (e.g. -y @modelcontextprotocol/server-filesystem .)" };
                cmdTb.TextChanged += (_, _) => { s.Command = cmdTb.Text.Trim(); MarkDirty(); };
                argTb.TextChanged += (_, _) => { s.Args = argTb.Text; MarkDirty(); };
                Grid.SetColumn(cmdTb, 0); Grid.SetColumn(argTb, 2);
                cmdGrid.Children.Add(cmdTb); cmdGrid.Children.Add(argTb);
                card.Children.Add(cmdGrid);

                var permRow = new StackPanel { Orientation = Orientation.Horizontal };
                permRow.Children.Add(new TextBlock { Text = "Permission: ", Foreground = Theme.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                var pDrop = new ComboBox { Width = 100, FontSize = 12 };
                foreach (var ch in new[] { "Allow", "Ask", "Deny" }) pDrop.Items.Add(ch);
                pDrop.SelectedItem = s.Permission.ToString();
                pDrop.SelectionChanged += (_, _) => { if (pDrop.SelectedItem is string v && Enum.TryParse<PermissionAction>(v, out var pa)) { s.Permission = pa; MarkDirty(); } };
                permRow.Children.Add(pDrop);

                var connBtn = new Button { Content = "Connect / Refresh", Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0) };
                connBtn.Click += async (_, _) =>
                {
                    stText.Text = "Connecting…";
                    try
                    {
                        await McpManager.SyncServersAsync(_work);
                        if (_isClosed) return;
                        RebuildMcp();
                    }
                    catch (Exception ex) { App.LogCrash("McpConnect", ex); if (!_isClosed) stText.Text = "Error: " + ex.Message; }
                };
                permRow.Children.Add(connBtn);
                card.Children.Add(permRow);

                var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Child = card };
                b.SetResourceReference(Border.BackgroundProperty, "Card");
                b.SetResourceReference(Border.BorderBrushProperty, "Border");
                mcpHost.Children.Add(b);
            }
        }
        RebuildMcp();

        var addMcpBtn = new Button { Content = "＋ Add MCP server", HorizontalAlignment = HorizontalAlignment.Left };
        addMcpBtn.Click += (_, _) => { _work.McpServers.Add(new McpServerConfig()); RebuildMcp(); MarkDirty(); };
        var mcpWrap = new StackPanel(); mcpWrap.Children.Add(mcpHost); mcpWrap.Children.Add(addMcpBtn);
        sp.Children.Add(_ui.Group("MCP Servers (stdio JSON-RPC)", "Connect external MCP tool servers.", mcpWrap));

        // Hooks
        var hooksHost = new StackPanel();
        void RebuildHooks()
        {
            hooksHost.Children.Clear();
            if (_work.Hooks.Count == 0)
                hooksHost.Children.Add(new TextBlock { Text = "No lifecycle hooks configured.", Foreground = Theme.Muted, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) });

            foreach (var hk in _work.Hooks.ToList())
            {
                var h = hk;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(95) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var evBox = new ComboBox { FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
                foreach (var ev in new[] { "BeforeTask", "AfterTask", "BeforeTool", "AfterTool" }) evBox.Items.Add(ev);
                evBox.SelectedItem = h.Event;
                evBox.SelectionChanged += (_, _) => { if (evBox.SelectedItem is string s) { h.Event = s; MarkDirty(); } };

                var patTb = new TextBox { Text = h.ToolPattern, FontFamily = Theme.Mono, FontSize = 12, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Tool name or *" };
                patTb.TextChanged += (_, _) => { h.ToolPattern = patTb.Text.Trim(); MarkDirty(); };

                var cmdTb = new TextBox { Text = h.Command, FontFamily = Theme.Mono, FontSize = 12, Margin = new Thickness(0, 0, 6, 0), ToolTip = "PowerShell hook command" };
                cmdTb.TextChanged += (_, _) => { h.Command = cmdTb.Text; MarkDirty(); };

                var right = new StackPanel { Orientation = Orientation.Horizontal };
                right.Children.Add(SettingsPageBuilder.MakeToggleSwitch(h.Enabled, true, v => { h.Enabled = v; MarkDirty(); }));
                var rm = new Button { Content = "✕", Padding = new Thickness(7, 3, 7, 3), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
                rm.Click += (_, _) => { _work.Hooks.Remove(h); RebuildHooks(); MarkDirty(); };
                right.Children.Add(rm);

                Grid.SetColumn(evBox, 0); Grid.SetColumn(patTb, 1); Grid.SetColumn(cmdTb, 2); Grid.SetColumn(right, 3);
                row.Children.Add(evBox); row.Children.Add(patTb); row.Children.Add(cmdTb); row.Children.Add(right);
                hooksHost.Children.Add(row);
            }
        }
        RebuildHooks();

        var addHookBtn = new Button { Content = "＋ Add hook", HorizontalAlignment = HorizontalAlignment.Left };
        addHookBtn.Click += (_, _) => { _work.Hooks.Add(new HookConfig()); RebuildHooks(); MarkDirty(); };
        var hookWrap = new StackPanel(); hookWrap.Children.Add(hooksHost); hookWrap.Children.Add(addHookBtn);
        sp.Children.Add(_ui.Group("Custom Lifecycle Hooks", "Run shell commands before/after tasks and tools (exit non-zero on BeforeTool to block).", hookWrap));

        return sp;
    }

    // =========================================================================
    // 14. USAGE & STATISTICS
    // =========================================================================
    FrameworkElement BuildUsagePage()
    {
        var sp = _ui.CreatePage("usage", "Usage & Statistics", "API request counts, token usage, latency, and estimated vs provider-reported costs.");
        var recs = UsageLedger.Records.ToList();

        int total = recs.Count;
        int ok = recs.Count(r => r.Success);
        int fail = total - ok;
        long inTok = recs.Sum(r => (long)r.InputTokens);
        long outTok = recs.Sum(r => (long)r.OutputTokens);
        double estCost = recs.Sum(r => r.EstimatedCostUsd);
        double? repCost = recs.Any(r => r.ProviderReportedCostUsd.HasValue) ? recs.Sum(r => r.ProviderReportedCostUsd ?? 0) : null;
        double avgMs = total > 0 ? recs.Average(r => r.LatencyMs) : 0;

        var summaryGrid = new Grid();
        for (int i = 0; i < 4; i++) summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());

        void AddKpi(int col, string label, string val, string sub)
        {
            var st = new StackPanel();
            st.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = Theme.Muted });
            st.Children.Add(new TextBlock { Text = val, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 2) });
            st.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = Theme.Muted });
            var c = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(col == 0 ? 0 : 6, 0, 0, 0), Child = st };
            c.SetResourceReference(Border.BackgroundProperty, "Card");
            c.SetResourceReference(Border.BorderBrushProperty, "Border");
            Grid.SetColumn(c, col);
            summaryGrid.Children.Add(c);
        }
        AddKpi(0, "Total Requests", total.ToString("N0"), $"{ok} ok · {fail} failed");
        AddKpi(1, "Total Tokens", ModelLimits.FormatTokens(inTok + outTok), $"{ModelLimits.FormatTokens(inTok)} in / {ModelLimits.FormatTokens(outTok)} out");
        AddKpi(2, "Avg Latency", $"{avgMs:0} ms", "Across recorded calls");
        AddKpi(3, repCost.HasValue ? "Reported + Est. Cost" : "Estimated Cost", $"${(repCost ?? estCost):0.0000}", repCost.HasValue ? "Includes provider-reported cost" : "Estimated from local rate table");

        sp.Children.Add(_ui.Group("Overview", null, summaryGrid));

        FrameworkElement Breakdown(string title, Func<RequestRecord, string> keyFn)
        {
            var stack = new StackPanel();
            var groups = recs.GroupBy(keyFn).OrderByDescending(g => g.Sum(x => x.InputTokens + x.OutputTokens)).Take(12).ToList();
            if (groups.Count == 0) stack.Children.Add(new TextBlock { Text = "No data yet.", Foreground = Theme.Muted, FontSize = 12 });
            foreach (var g in groups)
            {
                var dp = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var tok = g.Sum(x => (long)x.InputTokens + x.OutputTokens);
                var cost = g.Sum(x => x.ProviderReportedCostUsd ?? x.EstimatedCostUsd);
                bool hasRep = g.Any(x => x.ProviderReportedCostUsd.HasValue);
                var right = new TextBlock
                {
                    Text = $"{g.Count()} req · {ModelLimits.FormatTokens(tok)} tok · ${(cost):0.0000} ({(hasRep ? "reported" : "est.")})",
                    FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Muted
                };
                DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(right);
                dp.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(g.Key) ? "(none)" : g.Key, FontSize = 12.5 });
                stack.Children.Add(dp);
            }
            return _ui.Group(title, null, stack);
        }

        sp.Children.Add(Breakdown("By Provider", r => r.Provider));
        sp.Children.Add(Breakdown("By Model", r => r.Model));
        sp.Children.Add(Breakdown("By Project", r => r.Project));

        var histBox = new TextBox
        {
            IsReadOnly = true, Height = 150, FontFamily = Theme.Mono, FontSize = 11.5,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = recs.Count == 0 ? "No requests recorded yet." : string.Join("\n", recs.AsEnumerable().Reverse().Take(50).Select(r =>
                $"{r.Timestamp.ToLocalTime():MM-dd HH:mm:ss} | {(r.Success ? "OK  " : "ERR ")} | {r.Provider}/{r.Model} | {r.InputTokens}+{r.OutputTokens} tok | {r.LatencyMs}ms | ~${r.EstimatedCostUsd:0.0000} | {r.Error}"))
        };
        var clearBtn = new Button { Content = "Clear usage stats", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        clearBtn.Click += (_, _) => { UsageLedger.ClearAll(); SelectSection("usage"); ShowToast("Cleared usage history."); };
        var histWrap = new StackPanel(); histWrap.Children.Add(histBox); histWrap.Children.Add(clearBtn);
        sp.Children.Add(_ui.Group("Recent Request History", null, histWrap));

        return sp;
    }

    // =========================================================================
    // 15. REQUEST INSPECTOR & CONTEXT DEBUGGER
    // =========================================================================
    FrameworkElement BuildInspectorPage()
    {
        var sp = _ui.CreatePage("inspector", "Request Inspector", "Inspect redacted API payloads, responses, timing, system prompts, context debugger, and agent logs.");
        var entries = UsageLedger.InspectorEntries.ToList();

        var exportBtn = new Button { Content = "Export debug bundle (JSON)…", Margin = new Thickness(0, 0, 8, 0) };
        exportBtn.Click += (_, _) =>
        {
            var d = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "cindercode-debug.json" };
            if (d.ShowDialog(this) != true) return;
            File.WriteAllText(d.FileName, UsageLedger.ExportDebugBundle(_work));
            ShowToast("Exported redacted debug bundle.");
        };

        var reqCombo = new ComboBox { Width = 420 };
        foreach (var e in entries)
            reqCombo.Items.Add($"{e.Timestamp:HH:mm:ss} · {e.Provider}/{e.Model} · HTTP {e.StatusCode} ({e.LatencyMs}ms)");
        if (entries.Count > 0) reqCombo.SelectedIndex = 0;

        var hdrBox = new TextBox { IsReadOnly = true, Height = 68, FontFamily = Theme.Mono, FontSize = 11.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var reqBox = new TextBox { IsReadOnly = true, Height = 130, FontFamily = Theme.Mono, FontSize = 11.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
        var respBox = new TextBox { IsReadOnly = true, Height = 130, FontFamily = Theme.Mono, FontSize = 11.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap };
        var errBox = new TextBox { IsReadOnly = true, Height = 56, FontFamily = Theme.Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };

        void LoadEntry()
        {
            int idx = reqCombo.SelectedIndex;
            if (idx < 0 || idx >= entries.Count) return;
            var e = entries[idx];
            hdrBox.Text = $"URL: {e.Url}\nTokens: {e.InputTokens} in / {e.OutputTokens} out · {e.LatencyMs} ms\n" + e.RequestHeaders;
            reqBox.Text = e.RequestJson;
            respBox.Text = e.ResponseJson;
            errBox.Text = string.IsNullOrEmpty(e.Error) ? "(no error)" : e.Error;
        }
        reqCombo.SelectionChanged += (_, _) => LoadEntry();
        LoadEntry();

        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        topRow.Children.Add(exportBtn);
        topRow.Children.Add(reqCombo);

        sp.Children.Add(_ui.Group("API Request & Response Viewer", "API keys and auth headers are always redacted.",
            topRow,
            Labeled("Redacted Headers & Timing", hdrBox),
            Labeled("Raw Request JSON", reqBox),
            Labeled("Raw Response JSON", respBox),
            Labeled("Error Details", errBox)
        ));

        var sysPrompt = Agent.BuildSystemPrompt(_work, GetActiveSession?.Invoke());
        var sysBox = new TextBox { IsReadOnly = true, Height = 150, FontFamily = Theme.Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = sysPrompt };
        sp.Children.Add(_ui.Group("Context & Prompt Debugger", "Exact system prompt, AGENTS.md, and pinned context sent to the model.", sysBox));

        var logBox = new TextBox { IsReadOnly = true, Height = 120, FontFamily = Theme.Mono, FontSize = 11.5, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = string.Join("\n", UsageLedger.AgentLogs) };
        sp.Children.Add(_ui.Group("Agent Execution Logs", null, logBox));

        return sp;
    }

    // =========================================================================
    // 16. ADVANCED
    // =========================================================================
    FrameworkElement BuildAdvancedPage()
    {
        var sp = _ui.CreatePage("advanced", "Advanced", "Data locations, diagnostics, and backup controls.");

        var openAppData = new Button { Content = "Open CinderCode data folder", Margin = new Thickness(0, 0, 8, 0) };
        openAppData.Click += (_, _) => { try { Directory.CreateDirectory(Storage.Dir); Process.Start("explorer.exe", Storage.Dir); } catch { } };
        var openSess = new Button { Content = "Open sessions folder" };
        openSess.Click += (_, _) => { try { Process.Start("explorer.exe", Storage.SessionsPath); } catch { } };

        var folderRow = new StackPanel { Orientation = Orientation.Horizontal };
        folderRow.Children.Add(openAppData);
        folderRow.Children.Add(openSess);

        sp.Children.Add(_ui.Group("Storage & Diagnostics", $"Config path: {Storage.Dir}",
            folderRow,
            new TextBlock { Text = $"Runtime: {Environment.Version} · OS: {Environment.OSVersion}", Foreground = Theme.Muted, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) }
        ));

        return sp;
    }
}
