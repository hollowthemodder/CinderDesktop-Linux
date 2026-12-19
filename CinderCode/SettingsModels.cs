using System.Text.Json.Serialization;

namespace AgentCode;

public enum PermissionAction { Allow, Ask, Deny }
public enum StartupBehavior { Empty, RestoreLastWorkspace, OpenDefaultWorkspace }
public enum SidebarSide { Left, Right }
public enum PanelDockSide { Bottom, Right }
public enum SplitOrientation { Vertical, Horizontal }

public class ModelTuning
{
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public int? MaxOutputTokens { get; set; }
    public int? ContextWindowOverride { get; set; }
    public string ReasoningEffort { get; set; } = "";
    public int? ThinkingBudget { get; set; }
    public List<string> StopSequences { get; set; } = new();
    public string FallbackModel { get; set; } = "";
}

public class AgentSettings
{
    public int MaxIterations { get; set; } = 40;
    public int MaxToolCallsPerTurn { get; set; } = 100;
    public int MaxConversationContextTokens { get; set; } = 128_000;
    public bool AutoContinueOnLimit { get; set; } = true;
    public bool AutoRetryTransient { get; set; } = true;
    public bool ParallelReadOnlyTools { get; set; } = true;
    public bool EnableThinking { get; set; } = true;
    public int AgentTimeoutSeconds { get; set; } = 300;
    public string GlobalInstructions { get; set; } = "";
    public string CustomInstructions { get; set; } = "";
    public bool LoadAgentsMd { get; set; } = true;
    public bool AutoSummarizeContext { get; set; } = true;
    public bool AutoCompressContext { get; set; } = true;
    public int CompressThresholdPercent { get; set; } = 80;
    public List<string> CustomContextFiles { get; set; } = new();
    public List<string> IgnorePatterns { get; set; } = new() { "node_modules", ".git", "bin", "obj", "dist", ".vs" };
}

public class PermissionSettings
{
    public bool ReadOnlyMode { get; set; }
    public bool RestrictToWorkspace { get; set; }
    public bool AskOutsideWorkspace { get; set; }
    public bool DangerousCommandProtection { get; set; } = true;
    public List<string> TrustedDirectories { get; set; } = new();

    public PermissionAction FileRead { get; set; } = PermissionAction.Allow;
    public PermissionAction FileCreate { get; set; } = PermissionAction.Ask;
    public PermissionAction FileModify { get; set; } = PermissionAction.Ask;
    public PermissionAction FileDelete { get; set; } = PermissionAction.Ask;
    public PermissionAction TerminalExec { get; set; } = PermissionAction.Ask;
    public PermissionAction BrowserAccess { get; set; } = PermissionAction.Allow;
    public PermissionAction BrowserExternalNav { get; set; } = PermissionAction.Ask;
    public PermissionAction BrowserLocalhost { get; set; } = PermissionAction.Allow;
    public PermissionAction NetworkAccess { get; set; } = PermissionAction.Allow;
    public PermissionAction GitOps { get; set; } = PermissionAction.Ask;
    public PermissionAction ExternalScripts { get; set; } = PermissionAction.Ask;
    public PermissionAction McpTools { get; set; } = PermissionAction.Ask;
    public PermissionAction CustomTools { get; set; } = PermissionAction.Ask;
}

public class TerminalSettings
{
    public string DefaultShell { get; set; } = "Auto"; // Auto | PowerShell | CMD | Bash | Zsh
    public string DefaultWorkingDir { get; set; } = "";
    public string FontFamily { get; set; } = "Cascadia Mono, Consolas";
    public double FontSize { get; set; } = 13.0;
    public string FontWeight { get; set; } = "Normal"; // Normal | Medium | SemiBold
    public string CursorStyle { get; set; } = "Block"; // Block | Bar | Underline
    public bool CursorBlinking { get; set; } = true;
    public double BackgroundOpacity { get; set; } = 1.0;
    public int ScrollbackLines { get; set; } = 2000;
    public Dictionary<string, string> EnvironmentVars { get; set; } = new();
    public int CommandTimeoutSeconds { get; set; } = 120;
    public bool PersistAcrossSessions { get; set; } = true;
    public bool ClearOnNewSession { get; set; }
    public bool PreserveHistory { get; set; } = true;
    public PanelDockSide PanelPosition { get; set; } = PanelDockSide.Bottom;
    public double PanelHeight { get; set; } = 240;
    public bool AllowAgentTerminal { get; set; } = true;
}

public class BrowserSettings
{
    public string Homepage { get; set; } = "about:blank";
    public double DefaultZoom { get; set; } = 1.0;
    public string DefaultViewport { get; set; } = "Desktop"; // Desktop | Tablet | Mobile | Custom
    public int CustomViewportWidth { get; set; } = 1280;
    public int CustomViewportHeight { get; set; } = 800;
    public bool AutoDetectLocalhost { get; set; } = true;
    public bool AllowAgentBrowser { get; set; } = true;
    public bool ConfirmExternalNavigation { get; set; } = true;
    public bool AllowLocalhost { get; set; } = true;
    public bool BlockLocalFiles { get; set; } = true;
    public bool IsolateSessions { get; set; } = true;
    public List<string> RestrictedDomains { get; set; } = new() { "chrome://settings", "edge://settings" };
    public List<BookmarkItem> Bookmarks { get; set; } = new();
    public List<string> History { get; set; } = new();
}

public class BookmarkItem
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

public class EditorSettings
{
    public string DefaultLanguage { get; set; } = "csharp";
    public string FontFamily { get; set; } = "Cascadia Mono, Consolas";
    public double FontSize { get; set; } = 13.5;
    public string FontWeight { get; set; } = "Normal";
    public double LineHeight { get; set; } = 1.45;
    public int TabSize { get; set; } = 4;
    public bool InsertSpaces { get; set; } = true;
    public bool WordWrap { get; set; }
    public bool ShowLineNumbers { get; set; } = true;
    public bool ShowMinimap { get; set; } = true;
    public bool AutoFormat { get; set; }
    public bool AutoSave { get; set; }
    public bool FormatOnSave { get; set; }
    public bool BracketPairColorization { get; set; } = true;
    public bool SyntaxHighlighting { get; set; } = true;
    public string FileEncoding { get; set; } = "utf-8"; // utf-8 | utf-8-bom | ascii
    public bool DiffPreview { get; set; } = true;
    public bool ConfirmFileModifications { get; set; }
    public List<string> ExcludedDirectories { get; set; } = new() { "node_modules", ".git", "bin", "obj", ".vs" };
    public int MaxIndexFileSizeKb { get; set; } = 1024;
    public string DefaultLayout { get; set; } = "Single"; // Single | Split
    public SplitOrientation SplitOrientation { get; set; } = SplitOrientation.Vertical;
}

public class GitSettings
{
    public bool AutoDetectRepos { get; set; } = true;
    public bool ShowCurrentBranch { get; set; } = true;
    public bool ConfirmCommits { get; set; } = true;
    public bool AutoChangeSummaries { get; set; } = true;
    public bool AllowAgentBranchCreate { get; set; } = true;
    public bool AllowAgentCommit { get; set; }
    public bool AutoCheckpoints { get; set; }
    public List<string> ExcludedSensitiveFiles { get; set; } = new() { ".env", ".env.local", "*.pem", "*.key", "*.pfx", "secrets.json" };
}

public class ThemePreset
{
    public string Name { get; set; } = "Dark";
    public bool IsLight { get; set; }
    public string Bg { get; set; } = "#191919";
    public string SideBg { get; set; } = "#1E1E1E";
    public string Card { get; set; } = "#262626";
    public string Hover { get; set; } = "#2C2C2C";
    public string Selected { get; set; } = "#333333";
    public string Border { get; set; } = "#333333";
    public string Text { get; set; } = "#E6E6E6";
    public string Muted { get; set; } = "#8F8F8F";
    public string Accent { get; set; } = "#D97757";
    public string AccentHover { get; set; } = "#E58A6B";
    public string EditorBg { get; set; } = "#141414";
    public string TerminalBg { get; set; } = "#121212";
}

public class AppearanceSettings
{
    public string ThemeName { get; set; } = "Dark"; // Dark | Light | System | Dracula | Nord | Catppuccin | GitHub | One Dark | Tokyo Night | Custom
    public string AccentColor { get; set; } = "";
    public string CustomUiBg { get; set; } = "";
    public string CustomEditorBg { get; set; } = "";
    public SidebarSide SidebarPosition { get; set; } = SidebarSide.Left;
    public string UiFontFamily { get; set; } = "Segoe UI";
    public double UiFontSize { get; set; } = 14.0;
    public double LineHeight { get; set; } = 1.5;
    public bool SquaredCorners { get; set; }
    public bool CompactMode { get; set; }
    public double WindowOpacity { get; set; } = 1.0;
    public bool EnableAnimations { get; set; } = true;
    public ThemePreset CustomTheme { get; set; } = new() { Name = "Custom" };
}

public class McpServerConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "mcp-server";
    public string Command { get; set; } = "";
    public string Args { get; set; } = "";
    public Dictionary<string, string> Env { get; set; } = new();
    public bool Enabled { get; set; } = true;
    public PermissionAction Permission { get; set; } = PermissionAction.Ask;
    [JsonIgnore] public string Status { get; set; } = "Disconnected";
    [JsonIgnore] public int ToolCount { get; set; }
}

public class HookConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Event { get; set; } = "BeforeTool"; // BeforeTask | AfterTask | BeforeTool | AfterTool
    public string ToolPattern { get; set; } = "*";
    public string Command { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public class InstalledAddon
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourceType { get; set; } = "git"; // git | npm | local | url
    public string InstallPath { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTime InstalledAt { get; set; } = DateTime.Now;
}

public class ShortcutBinding
{
    public string ActionId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Gesture { get; set; } = "";
}

public static class DefaultShortcuts
{
    public static List<ShortcutBinding> Create() => new()
    {
        new() { ActionId = "open_settings",    Label = "Open settings",         Gesture = "Ctrl+OemComma" },
        new() { ActionId = "command_palette",  Label = "Command palette",       Gesture = "Ctrl+Shift+P" },
        new() { ActionId = "new_conversation", Label = "New conversation",      Gesture = "Ctrl+N" },
        new() { ActionId = "toggle_sidebar",   Label = "Toggle sidebar",        Gesture = "Ctrl+B" },
        new() { ActionId = "toggle_terminal",  Label = "Toggle terminal",       Gesture = "Ctrl+Oem3" },
        new() { ActionId = "new_terminal",     Label = "New terminal tab",      Gesture = "Ctrl+Shift+Oem3" },
        new() { ActionId = "toggle_browser",   Label = "Toggle browser",        Gesture = "Ctrl+Shift+B" },
        new() { ActionId = "new_browser_tab",  Label = "New browser tab",       Gesture = "Ctrl+T" },
        new() { ActionId = "toggle_editor",    Label = "Toggle editor",         Gesture = "Ctrl+E" },
        new() { ActionId = "save_file",        Label = "Save active file",      Gesture = "Ctrl+S" },
        new() { ActionId = "search_files",     Label = "Search files",          Gesture = "Ctrl+P" },
        new() { ActionId = "switch_model",     Label = "Switch model",          Gesture = "Ctrl+M" },
        new() { ActionId = "switch_provider",  Label = "Switch provider",       Gesture = "Ctrl+Shift+M" },
        new() { ActionId = "toggle_git",       Label = "Toggle Git panel",      Gesture = "Ctrl+Shift+G" },
        new() { ActionId = "next_panel",       Label = "Cycle focus panel",     Gesture = "Ctrl+Tab" },
    };
}
