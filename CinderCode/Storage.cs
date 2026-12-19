using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentCode.Llm;
#if WINDOWS
using Microsoft.Win32;
#endif

namespace AgentCode;

public class AppSettings
{
    public List<ProviderProfile> Providers { get; set; } = ProviderPresets.Defaults();
    public string ActiveProvider { get; set; } = "Google Gemini";
    public string Effort { get; set; } = "high";
    public bool AutoAcceptEdits { get; set; }
    public bool AutoApproveCommands { get; set; }
    public int MaxSteps { get; set; } = 40;
    public string CustomInstructions { get; set; } = "";
    public string DefaultFolder { get; set; } = "";
    public string DefaultProjectDir { get; set; } = "";
    public double ChatFontSize { get; set; } = 14.5;
    public bool ExpandThinking { get; set; }
    public bool ShowModelBadge { get; set; } = true;
    public bool SendOnEnter { get; set; } = true;
    public string LastFolder { get; set; } = "";
    public string ActiveSessionId { get; set; } = "";
    public string ActiveMode { get; set; } = "code"; // "chat" | "code"
    public string ProfileName { get; set; } = "";
    public string ProfileAvatarPath { get; set; } = "";
    public string ProfileColor { get; set; } = "#B14F80";
    public int SchemaVersion { get; set; }

    // General
    public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.RestoreLastWorkspace;
    public bool LaunchAtStartup { get; set; }
    public string Language { get; set; } = "en-US";
    public bool AutoCheckUpdates { get; set; } = true;
    public string UpdateChannel { get; set; } = "Stable";
    public bool ConfirmExitWithActiveTasks { get; set; } = true;
    public bool RestoreWorkspaceOnStartup { get; set; } = true;
    public bool AutoSaveSettings { get; set; } = true;

    // Models
    public string DefaultFallbackModel { get; set; } = "";
    public Dictionary<string, ModelTuning> ModelConfigs { get; set; } = new();
    public Dictionary<string, string> ModelAliases { get; set; } = new();

    // Rich subsystem settings
    public AgentSettings Agent { get; set; } = new();
    public PermissionSettings Permissions { get; set; } = new();
    public TerminalSettings Terminal { get; set; } = new();
    public BrowserSettings Browser { get; set; } = new();
    public EditorSettings Editor { get; set; } = new();
    public GitSettings Git { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public List<McpServerConfig> McpServers { get; set; } = new();
    public List<HookConfig> Hooks { get; set; } = new();
    public List<InstalledAddon> Addons { get; set; } = new();
    public bool ScanExternalSkillDirs { get; set; } = true;
    public List<ShortcutBinding> Shortcuts { get; set; } = DefaultShortcuts.Create();

    public string DisplayName() => !string.IsNullOrWhiteSpace(ProfileName) ? ProfileName.Trim() : Environment.UserName;

    public ProviderProfile Active() =>
        Providers.FirstOrDefault(p => p.Name == ActiveProvider) ?? Providers.FirstOrDefault() ?? ProviderPresets.Defaults()[0];

    public string ResolveModelId(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return model;
        return ModelAliases != null && ModelAliases.TryGetValue(model.Trim(), out var target) && !string.IsNullOrWhiteSpace(target)
            ? target.Trim() : model;
    }

    public ModelTuning GetModelTuning(string model)
    {
        var key = ResolveModelId(model) ?? "";
        return ModelConfigs != null && ModelConfigs.TryGetValue(key, out var t) ? t : null;
    }

    public void Normalize()
    {
        Providers ??= ProviderPresets.Defaults();
        if (Providers.Count == 0) Providers = ProviderPresets.Defaults();
        Agent ??= new();
        Permissions ??= new();
        Terminal ??= new();
        Browser ??= new();
        Editor ??= new();
        Git ??= new();
        Appearance ??= new();
        Appearance.CustomTheme ??= new();
        ModelConfigs ??= new();
        ModelAliases ??= new();
        McpServers ??= new();
        Hooks ??= new();
        Addons ??= new();
        Shortcuts ??= DefaultShortcuts.Create();
        // Ensure any new default shortcuts exist
        foreach (var def in DefaultShortcuts.Create())
            if (!Shortcuts.Any(s => s.ActionId == def.ActionId))
                Shortcuts.Add(def);

        // Sync legacy top-level fields with Agent/Permissions
        if (MaxSteps > 0 && Agent.MaxIterations == 40 && MaxSteps != 40) Agent.MaxIterations = MaxSteps;
        MaxSteps = Math.Clamp(Agent.MaxIterations, 5, 200);
        if (!string.IsNullOrWhiteSpace(CustomInstructions) && string.IsNullOrWhiteSpace(Agent.CustomInstructions))
            Agent.CustomInstructions = CustomInstructions;
        CustomInstructions = Agent.CustomInstructions;

        if (AutoAcceptEdits && Permissions.FileModify == PermissionAction.Ask)
            Permissions.FileModify = PermissionAction.Allow;
        if (AutoApproveCommands && Permissions.TerminalExec == PermissionAction.Ask)
            Permissions.TerminalExec = PermissionAction.Allow;

        if (SchemaVersion < 2)
        {
            Permissions.RestrictToWorkspace = false;
            Permissions.AskOutsideWorkspace = false;
            SchemaVersion = 2;
        }
        if (SchemaVersion < 3)
        {
            if (Agent.MaxToolCallsPerTurn == 25) Agent.MaxToolCallsPerTurn = 100;
            Agent.AutoContinueOnLimit = true;
            SchemaVersion = 3;
        }

        if (ChatFontSize < 11 || ChatFontSize > 24) ChatFontSize = 14.5;
        if (string.IsNullOrWhiteSpace(Language)) Language = "en-US";
        if (string.IsNullOrWhiteSpace(UpdateChannel)) UpdateChannel = "Stable";
    }

    public AppSettings Clone()
    {
        var json = JsonSerializer.Serialize(this);
        var copy = JsonSerializer.Deserialize<AppSettings>(json)!;
        copy.Normalize();
        return copy;
    }
}

public class FileChangeRecord
{
    public string FilePath { get; set; } = "";
    public string Kind { get; set; } = "modified"; // created | modified | deleted
    public int Added { get; set; }
    public int Removed { get; set; }
    public string BeforeText { get; set; } = "";
    public string AfterText { get; set; } = "";
}

public class Session
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New session";
    public string Mode { get; set; } = "code"; // "chat" | "code"
    public string Folder { get; set; } = "";
    public bool FolderAutoCreated { get; set; }
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<ChatMsg> Messages { get; set; } = new();
    public List<FileChangeRecord> ChangedFiles { get; set; } = new();
    public long TotalInputTokens { get; set; }
    public long TotalOutputTokens { get; set; }
    public long TotalCachedTokens { get; set; }
    public int LastContextTokens { get; set; }
    public int ApiCalls { get; set; }
    public List<string> Summaries { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    public UsageInfo LastRateLimits { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string FolderName => string.IsNullOrEmpty(Folder) ? "" : (Path.GetFileName(Folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Folder);
    public override string ToString() => Title;
}

public static class Storage
{
    public static readonly string Dir = OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CinderCode")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "CinderCode");
    static readonly string SessionsDir = Path.Combine(Dir, "sessions");
    public static string SessionsPath { get { Directory.CreateDirectory(SessionsDir); return SessionsDir; } }
    static readonly string SettingsPath = Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    static byte[] GetOrCreateLocalKey()
    {
        Directory.CreateDirectory(Dir);
        var keyFile = Path.Combine(Dir, ".key");
        if (File.Exists(keyFile))
        {
            try
            {
                var raw = Convert.FromBase64String(File.ReadAllText(keyFile).Trim());
                if (raw.Length == 32) return raw;
            }
            catch { }
        }
        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(keyFile, Convert.ToBase64String(key));
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
        return key;
    }

    static string Protect(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
#if WINDOWS
        var enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(enc);
#else
        var key = GetOrCreateLocalKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(s);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var blob = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(cipher, 0, blob, 28, cipher.Length);
        return "enc2:" + Convert.ToBase64String(blob);
#endif
    }

    static string Unprotect(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        try
        {
            if (s.StartsWith("enc2:", StringComparison.Ordinal))
            {
                var blob = Convert.FromBase64String(s[5..]);
                if (blob.Length < 28) return "";
                var key = GetOrCreateLocalKey();
                var nonce = blob[..12];
                var tag = blob[12..28];
                var cipher = blob[28..];
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
#if WINDOWS
            var dec = ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(dec);
#else
            return "";
#endif
        }
        catch { return ""; }
    }

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    var defaults = ProviderPresets.Defaults();
                    foreach (var p in s.Providers ?? new())
                    {
                        p.ApiKey = Unprotect(p.ApiKey);
                        p.GoogleClientSecret = Unprotect(p.GoogleClientSecret);
                        p.GoogleRefreshToken = Unprotect(p.GoogleRefreshToken);
                        p.GoogleAccessToken = Unprotect(p.GoogleAccessToken);
                        if (p.Models == null || p.Models.Count == 0)
                            p.Models = defaults.FirstOrDefault(d => d.Name == p.Name)?.Models.ToList() ?? new();
                        p.NormalizeModels();
                    }
                    s.Normalize();
                    return s;
                }
            }
        }
        catch { }
        var fresh = new AppSettings();
        fresh.Normalize();
        return fresh;
    }

    public static void SaveSettings(AppSettings s)
    {
        Directory.CreateDirectory(Dir);
        s.Normalize();
        var copy = s.Clone();
        foreach (var p in copy.Providers)
        {
            p.ApiKey = Protect(p.ApiKey);
            p.GoogleClientSecret = Protect(p.GoogleClientSecret);
            p.GoogleRefreshToken = Protect(p.GoogleRefreshToken);
            p.GoogleAccessToken = Protect(p.GoogleAccessToken);
        }
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(copy, Opts));
        ApplyLaunchAtStartup(s.LaunchAtStartup);
    }

    public static void ExportSettings(AppSettings s, string path, bool includeSecrets = false)
    {
        var copy = s.Clone();
        if (!includeSecrets)
        {
            foreach (var p in copy.Providers)
            {
                p.ApiKey = "";
                p.GoogleClientSecret = "";
                p.GoogleRefreshToken = "";
                p.GoogleAccessToken = "";
            }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(copy, Opts));
    }

    public static AppSettings ImportSettings(string path, AppSettings current)
    {
        var imported = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))
            ?? throw new Exception("Invalid settings JSON.");
        imported.Normalize();
        // Preserve existing encrypted keys when imported providers have blank keys
        foreach (var p in imported.Providers)
        {
            var existing = current?.Providers.FirstOrDefault(x => x.Name == p.Name);
            if (existing != null && string.IsNullOrEmpty(p.ApiKey))
                p.ApiKey = existing.ApiKey;
            if (existing != null && string.IsNullOrEmpty(p.GoogleRefreshToken))
            {
                p.GoogleRefreshToken = existing.GoogleRefreshToken;
                p.GoogleAccessToken = existing.GoogleAccessToken;
                p.GoogleClientSecret = existing.GoogleClientSecret;
            }
            p.NormalizeModels();
        }
        return imported;
    }

    public static void ApplyLaunchAtStartup(bool enable)
    {
        try
        {
#if WINDOWS
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (enable)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue("CinderCode", $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue("CinderCode", throwOnMissingValue: false);
            }
#else
            var autostartDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "autostart");
            var desktopFile = Path.Combine(autostartDir, "cindercode.desktop");
            if (enable)
            {
                var exe = Environment.ProcessPath ?? "cindercode";
                Directory.CreateDirectory(autostartDir);
                File.WriteAllText(desktopFile, $"[Desktop Entry]\nType=Application\nName=Cinder Code\nExec=\"{exe}\"\nX-GNOME-Autostart-enabled=true\n");
            }
            else if (File.Exists(desktopFile))
            {
                File.Delete(desktopFile);
            }
#endif
        }
        catch { }
    }

    public static List<Session> LoadSessions()
    {
        var list = new List<Session>();
        if (!Directory.Exists(SessionsDir)) return list;
        foreach (var f in Directory.GetFiles(SessionsDir, "*.json"))
            try { var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(f)); if (s != null) list.Add(s); } catch { }
        return list.OrderByDescending(s => s.Updated).ToList();
    }

    public static void SaveSession(Session s)
    {
        Directory.CreateDirectory(SessionsDir);
        File.WriteAllText(Path.Combine(SessionsDir, s.Id + ".json"), JsonSerializer.Serialize(s, Opts));
    }

    public static void DeleteSession(Session s)
    {
        try { File.Delete(Path.Combine(SessionsDir, s.Id + ".json")); } catch { }
    }

    public static string SaveAvatarImage(string sourcePath)
    {
        Directory.CreateDirectory(Dir);
        var ext = Path.GetExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        var dest = Path.Combine(Dir, "profile_avatar" + ext.ToLowerInvariant());
        foreach (var old in Directory.GetFiles(Dir, "profile_avatar.*"))
            if (!string.Equals(old, dest, StringComparison.OrdinalIgnoreCase))
                try { File.Delete(old); } catch { }
        File.Copy(sourcePath, dest, overwrite: true);
        return dest;
    }
}
