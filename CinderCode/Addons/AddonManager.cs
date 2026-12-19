using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentCode.Llm;
using AgentCode.Tools;

namespace AgentCode.Addons;

public record SkillEntry(string Name, string Description, string FilePath, string BaseDir, string SourceLabel, string RawContent);

public record PromptTemplate(string Name, string Description, string FilePath, string SourceLabel, string Body);

public class ExtensionToolDef
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string SchemaJson { get; set; } = """{"type":"object","properties":{}}""";
    public string Command { get; set; } = "";
    public string Shell { get; set; } = "powershell"; // powershell | cmd | bash
    public string WorkingDir { get; set; } = "";
    public string AddonId { get; set; } = "";
    public string SourceLabel { get; set; } = "";
}

public class AddonCatalog
{
    public List<SkillEntry> Skills { get; } = new();
    public List<PromptTemplate> Prompts { get; } = new();
    public List<ExtensionToolDef> Tools { get; } = new();
    public List<HookConfig> Hooks { get; } = new();
    public List<McpServerConfig> McpServers { get; } = new();
}

public record AddonInspectSummary(int Skills, int Prompts, int Tools, int Hooks, int McpServers)
{
    public string FormatBadge()
    {
        var parts = new List<string>();
        if (Skills > 0) parts.Add($"{Skills} skill{(Skills == 1 ? "" : "s")}");
        if (Prompts > 0) parts.Add($"{Prompts} prompt{(Prompts == 1 ? "" : "s")}");
        if (Tools > 0) parts.Add($"{Tools} tool{(Tools == 1 ? "" : "s")}");
        if (Hooks > 0) parts.Add($"{Hooks} hook{(Hooks == 1 ? "" : "s")}");
        if (McpServers > 0) parts.Add($"{McpServers} MCP");
        return parts.Count == 0 ? "Empty / Manifest only" : string.Join(" · ", parts);
    }
}

public static class AddonManager
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    static readonly object SyncLock = new();
    static AddonCatalog _cached;
    static string _cacheKey = "";

    public static string PackagesDir { get { var d = Path.Combine(Storage.Dir, "packages"); Directory.CreateDirectory(d); return d; } }
    public static string GlobalSkillsDir { get { var d = Path.Combine(Storage.Dir, "skills"); Directory.CreateDirectory(d); return d; } }
    public static string GlobalPromptsDir { get { var d = Path.Combine(Storage.Dir, "prompts"); Directory.CreateDirectory(d); return d; } }
    public static string GlobalExtensionsDir { get { var d = Path.Combine(Storage.Dir, "extensions"); Directory.CreateDirectory(d); return d; } }

    public static void Invalidate()
    {
        lock (SyncLock) { _cached = null; _cacheKey = ""; }
    }

    public static AddonCatalog LoadCatalog(AppSettings settings, string workspace = "", bool forceReload = false)
    {
        var addonsKey = string.Join("|", (settings?.Addons ?? new()).Select(a => $"{a.Id}:{a.Enabled}:{a.InstallPath}"));
        var key = $"{addonsKey}||{settings?.ScanExternalSkillDirs}||{workspace}";
        lock (SyncLock)
        {
            if (!forceReload && _cached != null && _cacheKey == key)
                return _cached;
        }

        var cat = new AddonCatalog();
        var seenSkills = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPrompts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Project-local directories (highest precedence)
        if (!string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace))
        {
            foreach (var sub in new[] { ".cindercode", ".pi", ".claude" })
            {
                var root = Path.Combine(workspace, sub);
                if (!Directory.Exists(root)) continue;
                ScanSkillRoot(Path.Combine(root, "skills"), $"project:{sub}", cat, seenSkills);
                ScanPromptsRoot(Path.Combine(root, "prompts"), $"project:{sub}", cat, seenPrompts);
                ScanPromptsRoot(Path.Combine(root, "commands"), $"project:{sub}", cat, seenPrompts);
                ScanExtensionsRoot(Path.Combine(root, "extensions"), "", $"project:{sub}", cat, seenTools);
            }
            TryReadMcpFile(Path.Combine(workspace, ".mcp.json"), "project", "proj", cat);
        }

        // 2. Installed & enabled Addons/Packages
        foreach (var addon in settings?.Addons ?? new())
        {
            if (!addon.Enabled || string.IsNullOrWhiteSpace(addon.InstallPath)) continue;
            if (!Directory.Exists(addon.InstallPath)) continue;
            ScanPackageDirectory(addon.InstallPath, addon, cat, seenSkills, seenPrompts, seenTools);
        }

        // 3. Global CinderCode directories
        ScanSkillRoot(GlobalSkillsDir, "global", cat, seenSkills);
        ScanPromptsRoot(GlobalPromptsDir, "global", cat, seenPrompts);
        ScanExtensionsRoot(GlobalExtensionsDir, "", "global", cat, seenTools);

        // 4. External user skill directories (~/.agents, ~/.claude, ~/.pi)
        if (settings?.ScanExternalSkillDirs ?? true)
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var (rel, label) in new[]
            {
                (Path.Combine(".pi", "agent", "skills"), "pi-global"),
                (Path.Combine(".agents", "skills"), "agents-global"),
                (Path.Combine(".claude", "skills"), "claude-global"),
            })
                ScanSkillRoot(Path.Combine(home, rel), label, cat, seenSkills);

            foreach (var (rel, label) in new[]
            {
                (Path.Combine(".pi", "agent", "prompts"), "pi-global"),
                (Path.Combine(".claude", "commands"), "claude-global"),
            })
                ScanPromptsRoot(Path.Combine(home, rel), label, cat, seenPrompts);

            ScanExtensionsRoot(Path.Combine(home, ".pi", "agent", "extensions"), "", "pi-global", cat, seenTools);
        }

        lock (SyncLock)
        {
            _cached = cat;
            _cacheKey = key;
        }
        return cat;
    }

    public static AddonInspectSummary InspectAddon(InstalledAddon addon)
    {
        if (addon == null || string.IsNullOrWhiteSpace(addon.InstallPath) || !Directory.Exists(addon.InstallPath))
            return new(0, 0, 0, 0, 0);

        var cat = new AddonCatalog();
        ScanPackageDirectory(addon.InstallPath, addon, cat, new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        return new(cat.Skills.Count, cat.Prompts.Count, cat.Tools.Count, cat.Hooks.Count, cat.McpServers.Count);
    }

    public static SkillEntry FindSkill(AppSettings settings, string workspace, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = name.Trim().TrimStart('/');
        if (clean.StartsWith("skill:", StringComparison.OrdinalIgnoreCase)) clean = clean[6..];
        var cat = LoadCatalog(settings, workspace);
        return cat.Skills.FirstOrDefault(s => string.Equals(s.Name, clean, StringComparison.OrdinalIgnoreCase))
            ?? cat.Skills.FirstOrDefault(s => s.Name.Contains(clean, StringComparison.OrdinalIgnoreCase));
    }

    public static PromptTemplate FindPrompt(AppSettings settings, string workspace, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = name.Trim().TrimStart('/');
        var cat = LoadCatalog(settings, workspace);
        return cat.Prompts.FirstOrDefault(p => string.Equals(p.Name, clean, StringComparison.OrdinalIgnoreCase));
    }

    public static string ExpandPrompt(PromptTemplate pt, string rawArgs)
    {
        var args = (rawArgs ?? "").Trim();
        var tokens = SplitArgs(args);
        var body = pt.Body;
        body = body.Replace("$ARGUMENTS", args).Replace("$@", args);
        for (int i = 0; i < 9; i++)
            body = body.Replace($"${i + 1}", i < tokens.Count ? tokens[i] : "");
        if (!pt.Body.Contains("$ARGUMENTS") && !pt.Body.Contains("$@") && !Regex.IsMatch(pt.Body, @"\$[1-9]") && args.Length > 0)
            body = body.TrimEnd() + "\n\n" + args;
        return body.Trim();
    }

    static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return list;
        foreach (Match m in Regex.Matches(s, "\"([^\"]*)\"|(\\S+)"))
            list.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        return list;
    }

    static void ScanPackageDirectory(string pkgDir, InstalledAddon addon, AddonCatalog cat, HashSet<string> seenSkills, HashSet<string> seenPrompts, HashSet<string> seenTools)
    {
        var label = $"addon:{addon.Name}";
        // Gather candidate package roots (support npm layout node_modules/<pkg> too)
        var roots = new List<string> { pkgDir };
        var nm = Path.Combine(pkgDir, "node_modules");
        if (Directory.Exists(nm))
        {
            foreach (var sub in Directory.GetDirectories(nm))
            {
                if (Path.GetFileName(sub).StartsWith("@"))
                    foreach (var scoped in Directory.GetDirectories(sub)) roots.Add(scoped);
                else if (Path.GetFileName(sub) != ".bin")
                    roots.Add(sub);
            }
        }

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Direct SKILL.md in root
            var rootSkill = Path.Combine(root, "SKILL.md");
            if (File.Exists(rootSkill)) TryAddSkill(rootSkill, Path.GetFileName(root), label, cat, seenSkills);

            // Manifest-declared paths (package.json "pi", .claude-plugin/plugin.json, cinder-addon.json)
            TryLoadPackageManifest(root, addon, label, cat, seenSkills, seenPrompts, seenTools);

            // Standard folder layouts
            foreach (var rel in new[] { "skills", Path.Combine(".pi", "skills"), Path.Combine(".claude", "skills") })
                ScanSkillRoot(Path.Combine(root, rel), label, cat, seenSkills);

            foreach (var rel in new[] { "prompts", "commands", Path.Combine(".pi", "prompts"), Path.Combine(".claude", "commands") })
                ScanPromptsRoot(Path.Combine(root, rel), label, cat, seenPrompts);

            foreach (var rel in new[] { "extensions", Path.Combine(".pi", "extensions"), Path.Combine(".cindercode", "extensions") })
                ScanExtensionsRoot(Path.Combine(root, rel), addon.Id, label, cat, seenTools);

            TryReadMcpFile(Path.Combine(root, ".mcp.json"), addon.Name, addon.Id, cat);
            TryReadMcpFile(Path.Combine(root, "mcp.json"), addon.Name, addon.Id, cat);
        }
    }

    static void TryLoadPackageManifest(string root, InstalledAddon addon, string label, AddonCatalog cat, HashSet<string> seenSkills, HashSet<string> seenPrompts, HashSet<string> seenTools)
    {
        foreach (var file in new[] { "cinder-addon.json", "package.json", Path.Combine(".claude-plugin", "plugin.json") })
        {
            var path = Path.Combine(root, file);
            if (!File.Exists(path)) continue;
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(path));
                if (j == null) continue;

                if (string.IsNullOrWhiteSpace(addon.Version) && j["version"] != null)
                    addon.Version = j["version"]!.ToString();
                if (string.IsNullOrWhiteSpace(addon.Description) && j["description"] != null)
                    addon.Description = j["description"]!.ToString();

                // Pi manifest convention: "pi": { "skills": [...], "prompts": [...], "extensions": [...] }
                if (j["pi"] is JsonObject pi)
                {
                    foreach (var sp in ReadStringList(pi["skills"]))
                    {
                        var full = Path.GetFullPath(Path.Combine(root, sp));
                        if (File.Exists(full)) TryAddSkill(full, Path.GetFileName(Path.GetDirectoryName(full) ?? root), label, cat, seenSkills);
                        else ScanSkillRoot(full, label, cat, seenSkills);
                    }
                    foreach (var pp in ReadStringList(pi["prompts"]))
                    {
                        var full = Path.GetFullPath(Path.Combine(root, pp));
                        if (File.Exists(full)) TryAddPrompt(full, label, cat, seenPrompts);
                        else ScanPromptsRoot(full, label, cat, seenPrompts);
                    }
                    foreach (var ep in ReadStringList(pi["extensions"]))
                    {
                        var full = Path.GetFullPath(Path.Combine(root, ep));
                        if (File.Exists(full)) TryLoadExtensionFile(full, addon.Id, label, cat, seenTools);
                        else ScanExtensionsRoot(full, addon.Id, label, cat, seenTools);
                    }
                    if (pi["mcpServers"] != null) ParseMcpObject(pi["mcpServers"], addon.Name, addon.Id, cat);
                }

                // Claude plugin manifest / cinder-addon manifest
                if (j["skills"] != null)
                {
                    foreach (var sp in ReadStringList(j["skills"]))
                        ScanSkillRoot(Path.GetFullPath(Path.Combine(root, sp)), label, cat, seenSkills);
                }
                if (j["commands"] != null)
                {
                    foreach (var cp in ReadStringList(j["commands"]))
                        ScanPromptsRoot(Path.GetFullPath(Path.Combine(root, cp)), label, cat, seenPrompts);
                }
                if (j["mcpServers"] != null) ParseMcpObject(j["mcpServers"], addon.Name, addon.Id, cat);
                if (j["tools"] is JsonArray) TryLoadExtensionJson(j, addon.Id, label, cat, seenTools);
                if (j["hooks"] is JsonArray) TryLoadHooksJson(j, addon.Id, cat);
            }
            catch { }
        }
    }

    static IEnumerable<string> ReadStringList(JsonNode node)
    {
        if (node is JsonValue v) { var s = v.ToString(); if (!string.IsNullOrWhiteSpace(s)) yield return s; }
        else if (node is JsonArray arr)
            foreach (var item in arr)
                if (item != null && !string.IsNullOrWhiteSpace(item.ToString())) yield return item.ToString();
    }

    static void ScanSkillRoot(string dir, string label, AddonCatalog cat, HashSet<string> seenSkills)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            var direct = Path.Combine(dir, "SKILL.md");
            if (File.Exists(direct)) TryAddSkill(direct, Path.GetFileName(dir), label, cat, seenSkills);

            foreach (var sub in Directory.GetDirectories(dir))
            {
                var sk = Path.Combine(sub, "SKILL.md");
                if (File.Exists(sk)) TryAddSkill(sk, Path.GetFileName(sub), label, cat, seenSkills);
                else
                {
                    // Check 2 levels deep (e.g. skills/<group>/<skill>/SKILL.md)
                    foreach (var nested in Directory.GetDirectories(sub))
                    {
                        var nsk = Path.Combine(nested, "SKILL.md");
                        if (File.Exists(nsk)) TryAddSkill(nsk, Path.GetFileName(nested), label, cat, seenSkills);
                    }
                }
            }
        }
        catch { }
    }

    static void TryAddSkill(string file, string fallbackName, string label, AddonCatalog cat, HashSet<string> seenSkills)
    {
        try
        {
            var raw = File.ReadAllText(file);
            var (meta, body) = ParseFrontmatter(raw);
            var name = !string.IsNullOrWhiteSpace(meta.GetValueOrDefault("name")) ? meta["name"] : fallbackName;
            name = Regex.Replace(name.Trim().ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(name) || !seenSkills.Add(name)) return;

            var desc = meta.GetValueOrDefault("description") ?? "";
            if (string.IsNullOrWhiteSpace(desc))
            {
                desc = body.Split('\n').Select(l => l.Trim().TrimStart('#', ' ')).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "";
                if (desc.Length > 180) desc = desc[..180] + "…";
            }
            cat.Skills.Add(new SkillEntry(name, desc, file, Path.GetDirectoryName(file)!, label, raw));
        }
        catch { }
    }

    static void ScanPromptsRoot(string dir, string label, AddonCatalog cat, HashSet<string> seenPrompts)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.md", SearchOption.AllDirectories))
                TryAddPrompt(f, label, cat, seenPrompts);
        }
        catch { }
    }

    static void TryAddPrompt(string file, string label, AddonCatalog cat, HashSet<string> seenPrompts)
    {
        if (string.Equals(Path.GetFileName(file), "README.md", StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(Path.GetFileName(file), "SKILL.md", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var raw = File.ReadAllText(file);
            var (meta, body) = ParseFrontmatter(raw);
            var name = !string.IsNullOrWhiteSpace(meta.GetValueOrDefault("name"))
                ? meta["name"]
                : Path.GetFileNameWithoutExtension(file);
            name = Regex.Replace(name.Trim().ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
            if (string.IsNullOrWhiteSpace(name) || !seenPrompts.Add(name)) return;

            var desc = meta.GetValueOrDefault("description") ?? "";
            if (string.IsNullOrWhiteSpace(desc))
                desc = body.Split('\n').Select(l => l.Trim().TrimStart('#', ' ')).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "Prompt template";
            cat.Prompts.Add(new PromptTemplate(name, desc, file, label, body));
        }
        catch { }
    }

    static void ScanExtensionsRoot(string dir, string addonId, string label, AddonCatalog cat, HashSet<string> seenTools)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories))
                TryLoadExtensionFile(f, addonId, label, cat, seenTools);
        }
        catch { }
    }

    static void TryLoadExtensionFile(string file, string addonId, string label, AddonCatalog cat, HashSet<string> seenTools)
    {
        try
        {
            var j = JsonNode.Parse(File.ReadAllText(file));
            if (j == null) return;
            TryLoadExtensionJson(j, addonId, label, cat, seenTools);
            TryLoadHooksJson(j, addonId, cat);
            if (j["mcpServers"] != null) ParseMcpObject(j["mcpServers"], Path.GetFileNameWithoutExtension(file), addonId, cat);
        }
        catch { }
    }

    static void TryLoadExtensionJson(JsonNode j, string addonId, string label, AddonCatalog cat, HashSet<string> seenTools)
    {
        if (j["tools"] is not JsonArray arr) return;
        foreach (var t in arr.OfType<JsonObject>())
        {
            var rawName = t["name"]?.ToString()?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(rawName)) continue;
            var safeName = "ext__" + Regex.Replace(rawName.ToLowerInvariant(), @"[^a-z0-9_-]+", "_");
            if (!seenTools.Add(safeName)) continue;

            cat.Tools.Add(new ExtensionToolDef
            {
                Name = safeName,
                Description = t["description"]?.ToString() ?? rawName,
                SchemaJson = t["parameters"]?.ToJsonString() ?? """{"type":"object","properties":{}}""",
                Command = t["command"]?.ToString() ?? "",
                Shell = t["shell"]?.ToString() ?? "powershell",
                WorkingDir = t["workingDir"]?.ToString() ?? "",
                AddonId = addonId,
                SourceLabel = label
            });
        }
    }

    static void TryLoadHooksJson(JsonNode j, string addonId, AddonCatalog cat)
    {
        if (j["hooks"] is not JsonArray arr) return;
        foreach (var h in arr.OfType<JsonObject>())
        {
            var cmd = h["command"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(cmd)) continue;
            cat.Hooks.Add(new HookConfig
            {
                Id = $"addon_{addonId}_{cat.Hooks.Count}",
                Event = h["event"]?.ToString() ?? "BeforeTool",
                ToolPattern = h["toolPattern"]?.ToString() ?? h["tool"]?.ToString() ?? "*",
                Command = cmd,
                Enabled = (bool?)h["enabled"] ?? true
            });
        }
    }

    static void TryReadMcpFile(string file, string serverPrefix, string idPrefix, AddonCatalog cat)
    {
        if (!File.Exists(file)) return;
        try
        {
            var j = JsonNode.Parse(File.ReadAllText(file));
            if (j?["mcpServers"] != null) ParseMcpObject(j["mcpServers"], serverPrefix, idPrefix, cat);
        }
        catch { }
    }

    static void ParseMcpObject(JsonNode node, string serverPrefix, string idPrefix, AddonCatalog cat)
    {
        if (node is not JsonObject obj) return;
        foreach (var kv in obj)
        {
            if (kv.Value is not JsonObject s) continue;
            var cmd = s["command"]?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(cmd)) continue;

            string args = "";
            if (s["args"] is JsonArray arr)
                args = string.Join(" ", arr.Select(x => QuoteIfNeeded(x?.ToString() ?? "")));
            else if (s["args"] != null)
                args = s["args"]!.ToString();

            var env = new Dictionary<string, string>();
            if (s["env"] is JsonObject envObj)
                foreach (var ekv in envObj)
                    env[ekv.Key] = ekv.Value?.ToString() ?? "";

            var id = $"addon_{idPrefix}_{kv.Key}";
            if (cat.McpServers.Any(m => m.Id == id)) continue;

            cat.McpServers.Add(new McpServerConfig
            {
                Id = id,
                Name = kv.Key,
                Command = cmd,
                Args = args,
                Env = env,
                Enabled = true,
                Permission = PermissionAction.Ask
            });
        }
    }

    static string QuoteIfNeeded(string s) => s.Contains(' ') && !s.StartsWith('"') ? $"\"{s}\"" : s;

    public static (Dictionary<string, string> meta, string body) ParseFrontmatter(string raw)
    {
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(raw)) return (meta, "");
        var norm = raw.Replace("\r\n", "\n");
        if (!norm.StartsWith("---\n", StringComparison.Ordinal)) return (meta, raw);

        int end = norm.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        int endLen = 5;
        if (end < 0)
        {
            end = norm.IndexOf("\n---", 4, StringComparison.Ordinal);
            endLen = 4;
        }
        if (end < 0) return (meta, raw);

        var header = norm[4..end];
        var body = norm[(end + endLen)..].TrimStart('\n');
        foreach (var line in header.Split('\n'))
        {
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            var k = line[..idx].Trim();
            var v = line[(idx + 1)..].Trim().Trim('"', '\'');
            if (!string.IsNullOrWhiteSpace(k)) meta[k] = v;
        }
        return (meta, body);
    }

    // ==================== Install / Update / Remove ====================

    public static async Task<(bool ok, string message, InstalledAddon addon)> InstallAsync(AppSettings settings, string source, CancellationToken ct = default)
    {
        source = (source ?? "").Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(source))
            return (false, "Provide a git URL, owner/repo, npm:package, file URL, or local directory.", null);

        try
        {
            string sourceType, normalizedSource, slug;
            if (source.StartsWith("npm:", StringComparison.OrdinalIgnoreCase))
            {
                sourceType = "npm";
                normalizedSource = source[4..].Trim();
                slug = MakeSlug(normalizedSource.Split('@', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? normalizedSource);
            }
            else if (Directory.Exists(source))
            {
                sourceType = "local";
                normalizedSource = Path.GetFullPath(source);
                slug = MakeSlug(Path.GetFileName(normalizedSource.TrimEnd('\\', '/')));
            }
            else if (File.Exists(source) && source.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                sourceType = "local";
                normalizedSource = Path.GetFullPath(source);
                slug = MakeSlug(Path.GetFileNameWithoutExtension(normalizedSource));
            }
            else if ((source.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                     && source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                sourceType = "url";
                normalizedSource = source;
                var segs = new Uri(source).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var pick = segs.LastOrDefault()?.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase) == true && segs.Length >= 2
                    ? segs[^2] : Path.GetFileNameWithoutExtension(segs.LastOrDefault() ?? "addon");
                slug = MakeSlug(pick);
            }
            else
            {
                sourceType = "git";
                var s = source.StartsWith("git:", StringComparison.OrdinalIgnoreCase) ? source[4..].Trim() : source;
                if (Regex.IsMatch(s, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
                    s = $"https://github.com/{s}.git";
                else if (s.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase))
                    s = "https://" + s;
                normalizedSource = s;
                var uriName = normalizedSource.TrimEnd('/').Split('/').LastOrDefault() ?? "addon";
                if (uriName.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) uriName = uriName[..^4];
                slug = MakeSlug(uriName);
            }

            if (string.IsNullOrWhiteSpace(slug)) slug = "addon-" + Guid.NewGuid().ToString("N")[..6];

            // Avoid reusing another source's folder blindly if names collide differently
            string destDir = Path.Combine(PackagesDir, slug);
            if (sourceType == "local" && Directory.Exists(normalizedSource))
                destDir = normalizedSource;

            if (sourceType == "git")
            {
                if (Directory.Exists(destDir)) DeleteDirectoryForce(destDir);
                var (code, outp) = await RunProcAsync("git", $"-c core.longpaths=true clone --depth 1 \"{normalizedSource}\" \"{destDir}\"", PackagesDir, ct);
                if (code != 0)
                    return (false, $"git clone failed (exit {code}): {outp}", null);
            }
            else if (sourceType == "npm")
            {
                Directory.CreateDirectory(destDir);
                if (!File.Exists(Path.Combine(destDir, "package.json")))
                    File.WriteAllText(Path.Combine(destDir, "package.json"), "{\"name\":\"cindercode-pkg-host\",\"private\":true}");
                var (code, outp) = OperatingSystem.IsWindows()
                    ? await RunProcAsync("cmd.exe", $"/c npm install --no-audit --no-fund --prefix \"{destDir}\" \"{normalizedSource}\"", destDir, ct)
                    : await RunProcAsync("/bin/sh", $"-c \"npm install --no-audit --no-fund --prefix \\\"{destDir}\\\" \\\"{normalizedSource}\\\"\"", destDir, ct);
                if (code != 0)
                    return (false, $"npm install failed (exit {code}): {outp}", null);
            }
            else if (sourceType == "url")
            {
                Directory.CreateDirectory(destDir);
                var text = await Http.GetStringAsync(normalizedSource, ct);
                var fn = normalizedSource.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "cinder-addon.json" : "SKILL.md";
                if (fn == "cinder-addon.json")
                    File.WriteAllText(Path.Combine(destDir, fn), text, new UTF8Encoding(false));
                else
                    File.WriteAllText(Path.Combine(destDir, "SKILL.md"), text, new UTF8Encoding(false));
            }
            else if (sourceType == "local" && File.Exists(normalizedSource))
            {
                Directory.CreateDirectory(destDir);
                File.Copy(normalizedSource, Path.Combine(destDir, "SKILL.md"), true);
            }

            // Register or update settings.Addons
            settings.Addons ??= new();
            var existing = settings.Addons.FirstOrDefault(a =>
                string.Equals(a.InstallPath, destDir, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Name, slug, StringComparison.OrdinalIgnoreCase));

            var addon = existing ?? new InstalledAddon();
            addon.Name = slug;
            addon.Source = source;
            addon.SourceType = sourceType;
            addon.InstallPath = destDir;
            addon.Enabled = true;
            addon.InstalledAt = DateTime.Now;

            var summary = InspectAddon(addon);
            if (string.IsNullOrWhiteSpace(addon.Description))
            {
                // Pull first discovered skill description if manifest lacked one
                var tmpCat = new AddonCatalog();
                ScanPackageDirectory(destDir, addon, tmpCat, new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
                addon.Description = tmpCat.Skills.FirstOrDefault()?.Description ?? tmpCat.Prompts.FirstOrDefault()?.Description ?? "";
            }

            if (existing == null) settings.Addons.Add(addon);
            Invalidate();
            Storage.SaveSettings(settings);
            await McpManager.SyncServersAsync(settings, ct);
            return (true, $"Installed addon '{addon.Name}' ({summary.FormatBadge()}).", addon);
        }
        catch (Exception ex)
        {
            return (false, $"Install error: {ex.Message}", null);
        }
    }

    public static async Task<(bool ok, string message)> UpdateAsync(AppSettings settings, InstalledAddon addon, CancellationToken ct = default)
    {
        if (addon == null) return (false, "Addon not found.");
        if (!Directory.Exists(addon.InstallPath)) return (false, "Install folder missing.");

        if (addon.SourceType == "git")
        {
            var (code, outp) = await RunProcAsync("git", "pull --ff-only", addon.InstallPath, ct);
            if (code != 0) return (false, $"git pull failed: {outp}");
        }
        else if (addon.SourceType == "npm")
        {
            var (code, outp) = OperatingSystem.IsWindows()
                ? await RunProcAsync("cmd.exe", $"/c npm update --prefix \"{addon.InstallPath}\"", addon.InstallPath, ct)
                : await RunProcAsync("/bin/sh", $"-c \"npm update --prefix \\\"{addon.InstallPath}\\\"\"", addon.InstallPath, ct);
            if (code != 0) return (false, $"npm update failed: {outp}");
        }
        else if (addon.SourceType == "url")
        {
            var (_, msg, _) = await InstallAsync(settings, addon.Source, ct);
            return (true, msg);
        }
        else
        {
            Invalidate();
            await McpManager.SyncServersAsync(settings, ct);
            return (true, $"Reloaded local addon '{addon.Name}'.");
        }

        Invalidate();
        await McpManager.SyncServersAsync(settings, ct);
        var summary = InspectAddon(addon);
        return (true, $"Updated '{addon.Name}' ({summary.FormatBadge()}).");
    }

    public static void Remove(AppSettings settings, InstalledAddon addon, bool deleteFiles = true)
    {
        if (addon == null) return;
        settings?.Addons?.Remove(addon);
        if (deleteFiles && addon.SourceType != "local" && !string.IsNullOrWhiteSpace(addon.InstallPath))
        {
            try
            {
                var fullPkg = Path.GetFullPath(addon.InstallPath);
                var fullRoot = Path.GetFullPath(PackagesDir);
                if (fullPkg.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(fullPkg))
                    DeleteDirectoryForce(fullPkg);
            }
            catch { }
        }
        Invalidate();
        if (settings != null) Storage.SaveSettings(settings);
    }

    public static async Task<ToolResult> RunExtensionToolAsync(ExtensionToolDef tool, string argsJson, string workspace, CancellationToken ct)
    {
        if (tool == null || string.IsNullOrWhiteSpace(tool.Command))
            return new ToolResult("Extension tool has no command configured.", true);

        string cmd = tool.Command;
        var envVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CINDER_TOOL_NAME"] = tool.Name,
            ["CINDER_TOOL_ARGS"] = argsJson ?? "{}",
            ["CINDER_WORKSPACE"] = workspace ?? ""
        };

        try
        {
            if (JsonNode.Parse(argsJson ?? "{}") is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    var val = kv.Value?.ToString() ?? "";
                    var envKey = "CINDER_ARG_" + Regex.Replace(kv.Key.ToUpperInvariant(), @"[^A-Z0-9_]", "_");
                    envVars[envKey] = val;
                    cmd = cmd.Replace("{{" + kv.Key + "}}", val);
                }
            }
        }
        catch { }

        var wd = !string.IsNullOrWhiteSpace(tool.WorkingDir) && Directory.Exists(tool.WorkingDir)
            ? tool.WorkingDir
            : (Directory.Exists(workspace) ? workspace : Environment.CurrentDirectory);

        ProcessStartInfo psi = (tool.Shell.ToLowerInvariant(), OperatingSystem.IsWindows()) switch
        {
            ("cmd", true) => new ProcessStartInfo("cmd.exe", $"/c {cmd}"),
            ("bash", true) => new ProcessStartInfo("bash", $"-c \"{cmd.Replace("\"", "\\\"")}\""),
            (_, true) => new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{cmd.Replace("\"", "\\\"")}\""),
            _ => new ProcessStartInfo("/bin/bash", $"-c \"{cmd.Replace("\"", "\\\"")}\"")
        };
        psi.WorkingDirectory = wd;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        foreach (var kv in envVars) psi.Environment[kv.Key] = kv.Value;

        using var proc = Process.Start(psi)!;
        using var tcs = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tcs.CancelAfter(TimeSpan.FromSeconds(60));
        await proc.WaitForExitAsync(tcs.Token);
        var stdout = await proc.StandardOutput.ReadToEndAsync(tcs.Token);
        var stderr = await proc.StandardError.ReadToEndAsync(tcs.Token);
        var merged = string.IsNullOrWhiteSpace(stderr) ? stdout : (stdout + "\n" + stderr);
        if (merged.Length > 28000) merged = merged[..28000] + "\n… (truncated)";
        return new ToolResult(string.IsNullOrWhiteSpace(merged) ? $"(exit {proc.ExitCode})" : merged.Trim(), proc.ExitCode != 0);
    }

    static async Task<(int code, string output)> RunProcAsync(string exe, string args, string wd, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            WorkingDirectory = Directory.Exists(wd) ? wd : Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        using var tcs = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tcs.CancelAfter(TimeSpan.FromMinutes(3));
        await proc.WaitForExitAsync(tcs.Token);
        var outp = (await proc.StandardOutput.ReadToEndAsync(tcs.Token) + "\n" + await proc.StandardError.ReadToEndAsync(tcs.Token)).Trim();
        return (proc.ExitCode, outp);
    }

    static void DeleteDirectoryForce(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            foreach (var d in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(d, FileAttributes.Directory); } catch { }
            File.SetAttributes(path, FileAttributes.Directory);
            Directory.Delete(path, true);
        }
        catch
        {
            // Fallback: rename aside if a background handle still touches an indexed file
            if (Directory.Exists(path))
            {
                var trash = path + ".old-" + Guid.NewGuid().ToString("N")[..6];
                Directory.Move(path, trash);
                _ = Task.Run(() => { try { Directory.Delete(trash, true); } catch { } });
            }
        }
    }

    static string MakeSlug(string s)
    {
        var clean = Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9._-]+", "-").Trim('-', '.');
        return clean;
    }
}
