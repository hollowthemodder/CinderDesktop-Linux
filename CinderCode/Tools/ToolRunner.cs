using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentCode.Llm;

namespace AgentCode.Tools;

public record ToolResult(string Output, bool IsError = false);

public class ToolRunner
{
    string _root;
    readonly AppSettings _settings;
    readonly Session _session;
    public ITerminalHost Terminal { get; set; }
    public IBrowserHost Browser { get; set; }
    public IMusicHost Music { get; set; }
    public Action<string> OnFolderRenamed;
    public Action<string, string, int, int, string, string> OnFileChanged;

    public ToolRunner(string root, AppSettings settings = null, Session session = null)
    {
        _root = root;
        _settings = settings ?? new AppSettings();
        _session = session;
    }

    const int MaxOutput = 30000;

    public static List<ToolDef> Definitions(AppSettings settings = null, Session session = null)
    {
        var defs = new List<ToolDef>
        {
            new ToolDef { Name = "read_file", Description = "Read a text file. Returns lines prefixed with line numbers. Use offset/limit for big files.",
                SchemaJson = """{"type":"object","properties":{"path":{"type":"string"},"offset":{"type":"integer","description":"1-based first line"},"limit":{"type":"integer","description":"max lines"}},"required":["path"]}""" },
            new ToolDef { Name = "write_file", Description = "Create or overwrite a file with the given content. Parent folders are created.",
                SchemaJson = """{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"]}""" },
            new ToolDef { Name = "edit_file", Description = "Replace an exact string in a file. old_string must match exactly once unless replace_all is true. Read the file first.",
                SchemaJson = """{"type":"object","properties":{"path":{"type":"string"},"old_string":{"type":"string"},"new_string":{"type":"string"},"replace_all":{"type":"boolean"}},"required":["path","old_string","new_string"]}""" },
            new ToolDef { Name = "delete_file", Description = "Delete a file on disk.",
                SchemaJson = """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""" },
            new ToolDef { Name = "list_dir", Description = "List files and folders in a directory (default: project root).",
                SchemaJson = """{"type":"object","properties":{"path":{"type":"string"}}}""" },
            new ToolDef { Name = "glob", Description = "Find files by glob pattern, e.g. **/*.cs or src/**/*.ts.",
                SchemaJson = """{"type":"object","properties":{"pattern":{"type":"string"}},"required":["pattern"]}""" },
            new ToolDef { Name = "grep", Description = "Search file contents with a regular expression. Optional glob restricts files.",
                SchemaJson = """{"type":"object","properties":{"pattern":{"type":"string"},"path":{"type":"string"},"glob":{"type":"string"}},"required":["pattern"]}""" },
            new ToolDef { Name = "run_command", Description = "Run a shell command in the project folder and return stdout/stderr and exit code.",
                SchemaJson = """{"type":"object","properties":{"command":{"type":"string"},"timeout_seconds":{"type":"integer"}},"required":["command"]}""" },

            // Git tools
            new ToolDef { Name = "git_status", Description = "Show current git branch and changed files in the project.",
                SchemaJson = """{"type":"object","properties":{}}""" },
            new ToolDef { Name = "git_diff", Description = "Show git diff for the repo or a specific file.",
                SchemaJson = """{"type":"object","properties":{"file":{"type":"string"}}}""" },
            new ToolDef { Name = "git_branch", Description = "Create and switch to a new git branch.",
                SchemaJson = """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}""" },
            new ToolDef { Name = "git_commit", Description = "Stage all changes and create a git commit with a message.",
                SchemaJson = """{"type":"object","properties":{"message":{"type":"string"}},"required":["message"]}""" },
        };

        if (settings?.Terminal.AllowAgentTerminal ?? true)
        {
            defs.AddRange(new[]
            {
                new ToolDef { Name = "terminal_create", Description = "Create a persistent terminal session tab (PowerShell, CMD, Bash, Zsh).",
                    SchemaJson = """{"type":"object","properties":{"shell":{"type":"string"},"working_dir":{"type":"string"}}}""" },
                new ToolDef { Name = "terminal_exec", Description = "Run a command inside a persistent terminal session and return its output.",
                    SchemaJson = """{"type":"object","properties":{"session_id":{"type":"string"},"command":{"type":"string"},"timeout_seconds":{"type":"integer"}},"required":["command"]}""" },
                new ToolDef { Name = "terminal_read", Description = "Read recent output lines from a terminal session.",
                    SchemaJson = """{"type":"object","properties":{"session_id":{"type":"string"},"tail_lines":{"type":"integer"}}}""" },
                new ToolDef { Name = "terminal_list", Description = "List open terminal sessions and their status.",
                    SchemaJson = """{"type":"object","properties":{}}""" },
                new ToolDef { Name = "terminal_stop", Description = "Stop and close a terminal session (e.g. a running dev server).",
                    SchemaJson = """{"type":"object","properties":{"session_id":{"type":"string"}},"required":["session_id"]}""" },
            });
        }

        if (settings?.Browser.AllowAgentBrowser ?? true)
        {
            defs.AddRange(new[]
            {
                new ToolDef { Name = "browser_navigate", Description = "Navigate the built-in browser to a URL (including http://localhost:PORT).",
                    SchemaJson = """{"type":"object","properties":{"url":{"type":"string"}},"required":["url"]}""" },
                new ToolDef { Name = "browser_inspect", Description = "Inspect page DOM, text preview, viewport size, and interactive elements.",
                    SchemaJson = """{"type":"object","properties":{"selector":{"type":"string"}}}""" },
                new ToolDef { Name = "browser_click", Description = "Click a page element matching a CSS selector.",
                    SchemaJson = """{"type":"object","properties":{"selector":{"type":"string"}},"required":["selector"]}""" },
                new ToolDef { Name = "browser_type", Description = "Type text into a form input matching a CSS selector.",
                    SchemaJson = """{"type":"object","properties":{"selector":{"type":"string"},"text":{"type":"string"},"submit":{"type":"boolean"}},"required":["selector","text"]}""" },
                new ToolDef { Name = "browser_screenshot", Description = "Capture a PNG screenshot of the built-in browser page.",
                    SchemaJson = """{"type":"object","properties":{"filename":{"type":"string"}}}""" },
                new ToolDef { Name = "browser_console", Description = "Read browser console logs, errors, and recent network responses.",
                    SchemaJson = """{"type":"object","properties":{"limit":{"type":"integer"}}}""" },
            });
        }

        if (session?.FolderAutoCreated == true)
        {
            defs.Add(new ToolDef
            {
                Name = "rename_project_folder",
                Description = "Give a descriptive name to the auto-created scratch project folder for this session (e.g. 'todo-web-app' or 'gd-speedhack-mod'). Only available for auto-created scratch folders.",
                SchemaJson = """{"type":"object","properties":{"name":{"type":"string","description":"Short descriptive folder name (letters, numbers, hyphens, underscores)"}},"required":["name"]}"""
            });
        }

        if (settings != null)
        {
            var catalog = Addons.AddonManager.LoadCatalog(settings, session?.Folder ?? "");
            if (catalog.Skills.Count > 0)
            {
                defs.Add(new ToolDef
                {
                    Name = "load_skill",
                    Description = "Load the full SKILL.md instructions for an installed skill when its description matches the task.",
                    SchemaJson = """{"type":"object","properties":{"name":{"type":"string","description":"Skill name from <available_skills>"}},"required":["name"]}"""
                });
            }
            defs.Add(new ToolDef
            {
                Name = "manage_addons",
                Description = "Manage Pi-style addons, packages, skills, and extensions in CinderCode (list, install git/npm/url/local, remove, or reload).",
                SchemaJson = """{"type":"object","properties":{"action":{"type":"string","enum":["list","install","remove","reload"]},"source":{"type":"string","description":"For install: git repo, owner/repo, npm:pkg, URL, or local directory. For remove: addon name."}},"required":["action"]}"""
            });
            foreach (var ext in catalog.Tools)
            {
                defs.Add(new ToolDef { Name = ext.Name, Description = ext.Description, SchemaJson = ext.SchemaJson });
            }
            defs.AddRange(McpManager.GetTools(settings));
            defs.AddRange(MusicDefinitions());
        }

        return defs;
    }

    public static List<ToolDef> MusicDefinitions() => new()
    {
        new ToolDef
        {
            Name = "play_music",
            Description = "ONLY call when the user explicitly asks to play music. Plays an audio file, folder (e.g. /mnt/storage), 'random', URL, or matching track in the built-in player.",
            SchemaJson = """{"type":"object","properties":{"query":{"type":"string","description":"File path, folder path (e.g. /mnt/storage), 'random', audio URL, or search query"}},"required":["query"]}"""
        },
        new ToolDef
        {
            Name = "music_control",
            Description = "ONLY call when the user explicitly asks to control music playback (pause, resume, stop, next, prev, volume, status, list).",
            SchemaJson = """{"type":"object","properties":{"action":{"type":"string","enum":["pause","resume","stop","next","prev","volume","status","list"]},"volume":{"type":"integer","description":"0-100 when action is volume"}},"required":["action"]}"""
        }
    };

    static readonly HashSet<string> ReadOnly = new()
    {
        "read_file", "list_dir", "glob", "grep",
        "git_status", "git_diff",
        "terminal_read", "terminal_list",
        "browser_inspect", "browser_screenshot", "browser_console",
        "play_music", "music_control",
        "load_skill"
    };

    public static bool IsReadOnly(string tool) => ReadOnly.Contains(tool);

    public static bool IsMutating(string tool) =>
        tool is "write_file" or "edit_file" or "delete_file" or "run_command"
            or "terminal_create" or "terminal_exec" or "terminal_stop"
            or "git_branch" or "git_commit"
            or "browser_click" or "browser_type"
            or "manage_addons"
        || tool.StartsWith("mcp__", StringComparison.Ordinal)
        || tool.StartsWith("ext__", StringComparison.Ordinal);

    public static bool IsDangerousCommand(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd)) return false;
        var c = cmd.ToLowerInvariant();
        string[] patterns =
        {
            "rm -rf", "rm -fr", "remove-item", "del /s", "rmdir /s", "rd /s",
            "format ", "diskpart", "bcdedit", "cipher /w",
            "git push --force", "git push -f", "git reset --hard", "git clean -fdx",
            "stop-computer", "restart-computer", "shutdown /"
        };
        return patterns.Any(p => c.Contains(p));
    }

    /// <summary>One-line summary for the UI.</summary>
    public static string Summarize(string tool, string argsJson)
    {
        try
        {
            var a = JsonNode.Parse(argsJson);
            return tool switch
            {
                "read_file" or "write_file" or "edit_file" or "delete_file" => a?["path"]?.ToString() ?? "",
                "list_dir" => a?["path"]?.ToString() ?? ".",
                "glob" => a?["pattern"]?.ToString() ?? "",
                "grep" => a?["pattern"]?.ToString() ?? "",
                "run_command" or "terminal_exec" => a?["command"]?.ToString() ?? "",
                "browser_navigate" => a?["url"]?.ToString() ?? "",
                "browser_inspect" or "browser_click" or "browser_type" => a?["selector"]?.ToString() ?? "body",
                "play_music" => a?["query"]?.ToString() ?? "",
                "music_control" => a?["action"]?.ToString() ?? "status",
                "git_commit" => a?["message"]?.ToString() ?? "",
                "git_branch" => a?["name"]?.ToString() ?? "",
                "rename_project_folder" => a?["name"]?.ToString() ?? "",
                "load_skill" => a?["name"]?.ToString() ?? "",
                "manage_addons" => $"{a?["action"]} {a?["source"]}".Trim(),
                _ => argsJson
            };
        }
        catch { return argsJson; }
    }

    public string Resolve(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return _root;
        return Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(_root, p));
    }

    public bool IsOutsideRoot(string tool, string argsJson)
    {
        try
        {
            var a = JsonNode.Parse(argsJson);
            var p = a?["path"]?.ToString();
            if (p == null) return false;
            var full = Resolve(p);
            if (IsUnder(full, _root)) return false;
            foreach (var td in _settings?.Permissions.TrustedDirectories ?? new())
                if (!string.IsNullOrWhiteSpace(td) && IsUnder(full, td))
                    return false;
            return true;
        }
        catch { return false; }
    }

    static bool IsUnder(string path, string dir)
    {
        try
        {
            var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            return (path + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public async Task<ToolResult> RunAsync(string tool, string argsJson, CancellationToken ct)
    {
        JsonNode a;
        try { a = JsonNode.Parse(argsJson) ?? new JsonObject(); }
        catch (Exception e) { return new ToolResult("Invalid JSON arguments: " + e.Message, true); }

        try
        {
            switch (tool)
            {
                case "read_file": return ReadFile(a);
                case "write_file": return WriteFile(a);
                case "edit_file": return EditFile(a);
                case "delete_file": return DeleteFile(a);
                case "list_dir": return ListDir(a);
                case "glob": return Glob(a);
                case "grep": return Grep(a, ct);
                case "run_command": return await RunCommand(a, ct);

                case "terminal_create":
                    return Terminal == null
                        ? new ToolResult("Terminal panel unavailable.", true)
                        : new ToolResult(Terminal.AgentCreateSession(a["shell"]?.ToString(), a["working_dir"]?.ToString()));
                case "terminal_exec":
                    return Terminal == null
                        ? new ToolResult("Terminal panel unavailable.", true)
                        : new ToolResult(await Terminal.AgentExecAsync(a["session_id"]?.ToString(), a["command"]?.ToString() ?? "", (int?)a["timeout_seconds"] ?? 0, ct));
                case "terminal_read":
                    return Terminal == null
                        ? new ToolResult("Terminal panel unavailable.", true)
                        : new ToolResult(Terminal.AgentReadOutput(a["session_id"]?.ToString(), (int?)a["tail_lines"] ?? 80));
                case "terminal_list":
                    return Terminal == null
                        ? new ToolResult("Terminal panel unavailable.", true)
                        : new ToolResult(Terminal.AgentListSessions());
                case "terminal_stop":
                    return Terminal == null
                        ? new ToolResult("Terminal panel unavailable.", true)
                        : new ToolResult(Terminal.AgentStopSession(a["session_id"]?.ToString()));

                case "browser_navigate":
                    return Browser == null
                        ? new ToolResult("Browser panel unavailable.", true)
                        : new ToolResult(await Browser.AgentNavigateAsync(a["url"]?.ToString() ?? ""));
                case "browser_inspect":
                    return Browser == null
                        ? new ToolResult("Browser panel unavailable.", true)
                        : new ToolResult(await Browser.AgentInspectAsync(a["selector"]?.ToString() ?? ""));
                case "browser_click":
                    return Browser == null
                        ? new ToolResult("Browser panel unavailable.", true)
                        : new ToolResult(await Browser.AgentClickAsync(a["selector"]?.ToString() ?? ""));
                case "browser_type":
                    return Browser == null
                        ? new ToolResult("Browser panel unavailable.", true)
                        : new ToolResult(await Browser.AgentTypeAsync(a["selector"]?.ToString() ?? "", a["text"]?.ToString() ?? "", (bool?)a["submit"] ?? false));
                case "browser_screenshot":
                    if (Browser == null) return new ToolResult("Browser panel unavailable.", true);
                    var fname = a["filename"]?.ToString();
                    if (string.IsNullOrWhiteSpace(fname)) fname = $"screenshot-{DateTime.Now:yyyyMMdd-HHmmss}.png";
                    return new ToolResult(await Browser.AgentScreenshotAsync(Path.Combine(_root, ".cindercode", fname)));
                case "browser_console":
                    return Browser == null
                        ? new ToolResult("Browser panel unavailable.", true)
                        : new ToolResult(Browser.AgentConsoleAndNetwork((int?)a["limit"] ?? 40));

                case "git_status":
                    if (!GitService.IsRepo(_root)) return new ToolResult("Not a Git repository.", true);
                    var br = await GitService.GetBranchAsync(_root);
                    var st = await GitService.GetStatusAsync(_root);
                    return new ToolResult($"Branch: {br}\n" + (st.Count == 0 ? "Clean working tree." : string.Join("\n", st.Select(x => $"{x.Status} {x.Path}"))));
                case "git_diff":
                    var (_, diffOut) = await GitService.GetDiffAsync(_root, a["file"]?.ToString() ?? "");
                    return new ToolResult(string.IsNullOrWhiteSpace(diffOut) ? "(no diff)" : Cap(diffOut));
                case "git_branch":
                    if (!(_settings?.Git.AllowAgentBranchCreate ?? true))
                        return new ToolResult("Agent branch creation is disabled in Git settings.", true);
                    var bname = a["name"]?.ToString() ?? "";
                    var (bc, bo) = await GitService.RunGitAsync(_root, $"checkout -b \"{bname.Replace("\"", "")}\"");
                    return new ToolResult(bo, bc != 0);
                case "git_commit":
                    if (!(_settings?.Git.AllowAgentCommit ?? false))
                        return new ToolResult("Agent git commit is disabled in Git settings.", true);
                    var msg = a["message"]?.ToString() ?? "";
                    var changed = await GitService.GetStatusAsync(_root);
                    var sens = GitService.FindSensitiveMatches(changed.Select(c => c.Path), _settings.Git.ExcludedSensitiveFiles);
                    if (sens.Count > 0)
                        return new ToolResult("Blocked commit: sensitive files detected: " + string.Join(", ", sens), true);
                    await GitService.RunGitAsync(_root, "add -A");
                    var (cc, co) = await GitService.RunGitAsync(_root, $"commit -m \"{msg.Replace("\"", "\\\"")}\"");
                    return new ToolResult(co, cc != 0);

                case "rename_project_folder":
                    return RenameProjectFolder(a);

                case "load_skill":
                    return LoadSkill(a);

                case "manage_addons":
                    return await ManageAddonsAsync(a, ct);

                case "play_music":
                    if (Music == null) return new ToolResult("Music player not available.", true);
                    return new ToolResult(await Music.AgentPlayMusicAsync(a["query"]?.ToString() ?? ""));

                case "music_control":
                    if (Music == null) return new ToolResult("Music player not available.", true);
                    return new ToolResult(Music.AgentMusicControl(a["action"]?.ToString() ?? "status", (int?)a["volume"]));

                default:
                    if (tool.StartsWith("ext__", StringComparison.Ordinal))
                    {
                        var ext = Addons.AddonManager.LoadCatalog(_settings, _root).Tools
                            .FirstOrDefault(t => string.Equals(t.Name, tool, StringComparison.Ordinal));
                        if (ext == null) return new ToolResult($"Extension tool '{tool}' not found.", true);
                        return await Addons.AddonManager.RunExtensionToolAsync(ext, argsJson, _root, ct);
                    }
                    if (tool.StartsWith("mcp__", StringComparison.Ordinal))
                    {
                        var resolved = McpManager.ResolveTool(_settings, tool);
                        if (resolved == null) return new ToolResult($"MCP tool '{tool}' not connected.", true);
                        var outp = await resolved.Value.conn.CallToolAsync(resolved.Value.rawToolName, argsJson, ct);
                        return new ToolResult(Cap(outp));
                    }
                    return new ToolResult($"Unknown tool '{tool}'.", true);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return new ToolResult(e.GetType().Name + ": " + e.Message, true); }
    }

    ToolResult ReadFile(JsonNode a)
    {
        var path = Resolve(a["path"]?.ToString());
        if (!File.Exists(path)) return new ToolResult("File not found: " + path, true);
        var lines = File.ReadAllLines(path);
        int offset = Math.Max(1, (int?)a["offset"] ?? 1);
        int limit = (int?)a["limit"] ?? 2000;
        var sb = new StringBuilder();
        for (int i = offset - 1; i < lines.Length && i < offset - 1 + limit; i++)
            sb.Append(i + 1).Append('\t').AppendLine(lines[i]);
        if (sb.Length == 0) return new ToolResult("(empty file or offset past end)");
        return new ToolResult(Cap(sb.ToString()));
    }

    public static (int added, int removed) ComputeDiffStats(string beforeText, string afterText)
    {
        static string[] SplitLines(string s) => string.IsNullOrEmpty(s) ? Array.Empty<string>() : s.Replace("\r\n", "\n").Split('\n');
        var a = SplitLines(beforeText);
        var b = SplitLines(afterText);
        int start = 0, endA = a.Length, endB = b.Length;
        while (start < endA && start < endB && a[start] == b[start]) start++;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        int lenA = endA - start, lenB = endB - start;
        if (lenA == 0 && lenB == 0) return (0, 0);
        if (lenA == 0) return (lenB, 0);
        if (lenB == 0) return (0, lenA);
        if (lenA * (long)lenB > 1_200_000)
        {
            var setA = new HashSet<string>(a.Skip(start).Take(lenA));
            var setB = new HashSet<string>(b.Skip(start).Take(lenB));
            int addFast = b.Skip(start).Take(lenB).Count(l => !setA.Contains(l));
            int remFast = a.Skip(start).Take(lenA).Count(l => !setB.Contains(l));
            return (Math.Max(addFast, lenB > lenA ? lenB - lenA : 0), Math.Max(remFast, lenA > lenB ? lenA - lenB : 0));
        }
        var dp = new int[lenB + 1];
        for (int i = 0; i < lenA; i++)
        {
            int prev = 0;
            for (int j = 1; j <= lenB; j++)
            {
                int cur = dp[j];
                dp[j] = a[start + i] == b[start + j - 1] ? prev + 1 : Math.Max(dp[j], dp[j - 1]);
                prev = cur;
            }
        }
        int lcs = dp[lenB];
        return (lenB - lcs, lenA - lcs);
    }

    ToolResult WriteFile(JsonNode a)
    {
        var path = Resolve(a["path"]?.ToString());
        var content = a["content"]?.ToString() ?? "";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bool existed = File.Exists(path);
        string before = "";
        if (existed) try { before = File.ReadAllText(path); } catch { }
        File.WriteAllText(path, content, new UTF8Encoding(false));
        var (add, rem) = ComputeDiffStats(before, content);
        OnFileChanged?.Invoke(path, existed ? "modified" : "created", add, rem, before, content);
        return new ToolResult($"{(existed ? "Overwrote" : "Created")} {path} ({content.Split('\n').Length} lines).");
    }

    ToolResult EditFile(JsonNode a)
    {
        var path = Resolve(a["path"]?.ToString());
        if (!File.Exists(path)) return new ToolResult("File not found: " + path, true);
        var oldS = a["old_string"]?.ToString() ?? "";
        var newS = a["new_string"]?.ToString() ?? "";
        bool all = (bool?)a["replace_all"] ?? false;
        if (oldS.Length == 0) return new ToolResult("old_string is empty.", true);
        var before = File.ReadAllText(path);
        int count = 0, idx = 0;
        while ((idx = before.IndexOf(oldS, idx, StringComparison.Ordinal)) >= 0) { count++; idx += oldS.Length; }
        if (count == 0) return new ToolResult("old_string not found. Re-read the file and match exactly (including whitespace).", true);
        if (count > 1 && !all) return new ToolResult($"old_string matches {count} places. Add more context or set replace_all.", true);
        var after = before.Replace(oldS, newS);
        File.WriteAllText(path, after, new UTF8Encoding(false));
        var (add, rem) = ComputeDiffStats(before, after);
        OnFileChanged?.Invoke(path, "modified", add, rem, before, after);
        return new ToolResult($"Edited {path} ({count} replacement{(count == 1 ? "" : "s")}).");
    }

    ToolResult DeleteFile(JsonNode a)
    {
        var path = Resolve(a["path"]?.ToString());
        if (!File.Exists(path)) return new ToolResult("File not found: " + path, true);
        string before = "";
        try { before = File.ReadAllText(path); } catch { }
        File.Delete(path);
        var (add, rem) = ComputeDiffStats(before, "");
        OnFileChanged?.Invoke(path, "deleted", add, rem, before, "");
        return new ToolResult($"Deleted {path}.");
    }

    ToolResult RenameProjectFolder(JsonNode a)
    {
        if (_session is not { FolderAutoCreated: true })
            return new ToolResult("Cannot rename: this project folder was chosen by the user.", true);

        var raw = (a["name"]?.ToString() ?? "").Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(raw.Select(c => invalid.Contains(c) ? '-' : (char.IsWhiteSpace(c) ? '-' : c)).ToArray()).Trim('-', '.', ' ');
        while (clean.Contains("--")) clean = clean.Replace("--", "-");
        if (string.IsNullOrWhiteSpace(clean))
            return new ToolResult("Provide a non-empty folder name.", true);

        var parent = Path.GetDirectoryName(_root.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(_root))
            return new ToolResult("Current scratch folder is missing on disk.", true);

        var candidate = Path.Combine(parent, clean);
        if (string.Equals(candidate, _root, StringComparison.OrdinalIgnoreCase))
            return new ToolResult($"Folder is already named {clean}.");

        int suffix = 2;
        while (Directory.Exists(candidate))
            candidate = Path.Combine(parent, $"{clean}-{suffix++}");

        Directory.Move(_root, candidate);
        _root = candidate;
        _session.Folder = candidate;
        if (_settings != null) _settings.LastFolder = candidate;
        OnFolderRenamed?.Invoke(candidate);
        return new ToolResult($"Renamed session project folder to {candidate}");
    }

    ToolResult LoadSkill(JsonNode a)
    {
        var name = a?["name"]?.ToString() ?? "";
        var sk = Addons.AddonManager.FindSkill(_settings, _root, name);
        if (sk == null) return new ToolResult($"Skill '{name}' not found.", true);
        var content = sk.RawContent.Length > 24000 ? sk.RawContent[..24000] + "\n… (truncated)" : sk.RawContent;
        return new ToolResult($"[Skill: {sk.Name} | BaseDir: {sk.BaseDir} | Source: {sk.SourceLabel}]\n\n{content}");
    }

    async Task<ToolResult> ManageAddonsAsync(JsonNode a, CancellationToken ct)
    {
        var act = (a?["action"]?.ToString() ?? "list").Trim().ToLowerInvariant();
        var src = a?["source"]?.ToString() ?? "";
        switch (act)
        {
            case "list":
                var cat = Addons.AddonManager.LoadCatalog(_settings, _root);
                var sb = new StringBuilder();
                sb.AppendLine($"Installed addons ({_settings?.Addons?.Count ?? 0}):");
                foreach (var ad in _settings?.Addons ?? new())
                    sb.AppendLine($"- {ad.Name} ({ad.SourceType}, {(ad.Enabled ? "enabled" : "disabled")}): {Addons.AddonManager.InspectAddon(ad).FormatBadge()}");
                sb.AppendLine($"Discovered skills ({cat.Skills.Count}): {string.Join(", ", cat.Skills.Select(s => s.Name))}");
                sb.AppendLine($"Prompt templates ({cat.Prompts.Count}): {string.Join(", ", cat.Prompts.Select(p => "/" + p.Name))}");
                sb.AppendLine($"Extension tools ({cat.Tools.Count}): {string.Join(", ", cat.Tools.Select(t => t.Name))}");
                return new ToolResult(sb.ToString());
            case "install":
                var (_, msg, _) = await Addons.AddonManager.InstallAsync(_settings, src, ct);
                return new ToolResult(msg);
            case "remove":
                var target = _settings?.Addons?.FirstOrDefault(x => string.Equals(x.Name, src.Trim(), StringComparison.OrdinalIgnoreCase));
                if (target == null) return new ToolResult($"Addon '{src}' not found.", true);
                Addons.AddonManager.Remove(_settings, target);
                await McpManager.SyncServersAsync(_settings, ct);
                return new ToolResult($"Removed addon '{target.Name}'.");
            case "reload":
                Addons.AddonManager.Invalidate();
                await McpManager.SyncServersAsync(_settings, ct);
                var c = Addons.AddonManager.LoadCatalog(_settings, _root, true);
                return new ToolResult($"Reloaded addons: {c.Skills.Count} skills, {c.Prompts.Count} prompts, {c.Tools.Count} tools, {c.McpServers.Count} MCP servers.");
            default:
                return new ToolResult($"Unknown manage_addons action '{act}'.", true);
        }
    }

    HashSet<string> BuildSkipDirs()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", ".vs", "__pycache__", ".idea", "dist", "target" };
        foreach (var p in _settings?.Agent.IgnorePatterns ?? new())
            if (!string.IsNullOrWhiteSpace(p)) set.Add(p.Trim());
        foreach (var p in _settings?.Editor.ExcludedDirectories ?? new())
            if (!string.IsNullOrWhiteSpace(p)) set.Add(p.Trim());
        return set;
    }

    ToolResult ListDir(JsonNode a)
    {
        var path = Resolve(a["path"]?.ToString());
        if (!Directory.Exists(path)) return new ToolResult("Directory not found: " + path, true);
        var skip = BuildSkipDirs();
        var sb = new StringBuilder();
        foreach (var d in Directory.GetDirectories(path).OrderBy(x => x))
            if (!skip.Contains(Path.GetFileName(d)))
                sb.AppendLine(Path.GetFileName(d) + "/");
        foreach (var f in Directory.GetFiles(path).OrderBy(x => x))
            sb.AppendLine(Path.GetFileName(f));
        return new ToolResult(sb.Length == 0 ? "(empty)" : Cap(sb.ToString()));
    }

    IEnumerable<string> Walk(string dir)
    {
        var skip = BuildSkipDirs();
        IEnumerable<string> files = Array.Empty<string>(), dirs = Array.Empty<string>();
        try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); } catch { }
        foreach (var f in files) yield return f;
        foreach (var d in dirs)
        {
            if (skip.Contains(Path.GetFileName(d))) continue;
            foreach (var f in Walk(d)) yield return f;
        }
    }

    static Regex GlobToRegex(string glob)
    {
        glob = glob.Replace('\\', '/');
        var sb = new StringBuilder("^");
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            if (c == '*')
            {
                if (i + 1 < glob.Length && glob[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }
                    else sb.Append(".*");
                }
                else sb.Append("[^/]*");
            }
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase);
    }

    string Rel(string full) => Path.GetRelativePath(_root, full).Replace('\\', '/');

    ToolResult Glob(JsonNode a)
    {
        var rx = GlobToRegex(a["pattern"]?.ToString() ?? "*");
        var hits = Walk(_root).Select(Rel).Where(r => rx.IsMatch(r)).Take(500).ToList();
        return new ToolResult(hits.Count == 0 ? "No matches." : string.Join("\n", hits));
    }

    ToolResult Grep(JsonNode a, CancellationToken ct)
    {
        var rx = new Regex(a["pattern"]?.ToString() ?? "", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        var baseDir = Resolve(a["path"]?.ToString());
        var g = a["glob"]?.ToString();
        var grx = string.IsNullOrWhiteSpace(g) ? null : GlobToRegex(g.Contains('/') ? g : "**/" + g);
        var sb = new StringBuilder();
        int n = 0;
        var files = File.Exists(baseDir) ? new[] { baseDir } : Walk(baseDir);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (grx != null && !grx.IsMatch(Rel(f))) continue;
            string[] lines;
            try
            {
                if (new FileInfo(f).Length > 2_000_000) continue;
                lines = File.ReadAllLines(f);
            }
            catch { continue; }
            if (lines.Take(50).Any(l => l.Contains('\0'))) continue;
            for (int i = 0; i < lines.Length; i++)
                if (rx.IsMatch(lines[i]))
                {
                    sb.AppendLine($"{Rel(f)}:{i + 1}: {lines[i].Trim()}");
                    if (++n >= 300) return new ToolResult(sb + "… (truncated)");
                }
        }
        return new ToolResult(n == 0 ? "No matches." : sb.ToString());
    }

    async Task<ToolResult> RunCommand(JsonNode a, CancellationToken ct)
    {
        var cmd = a["command"]?.ToString() ?? "";
        int defTimeout = _settings?.Terminal.CommandTimeoutSeconds ?? 120;
        int timeout = Math.Clamp((int?)a["timeout_seconds"] ?? defTimeout, 1, 900);
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("powershell.exe")
            : new ProcessStartInfo("/bin/bash");
        psi.WorkingDirectory = _root;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.RedirectStandardInput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        if (OperatingSystem.IsWindows())
        {
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add(cmd);
        }
        else
        {
            psi.ArgumentList.Add("-lc");
            psi.ArgumentList.Add(cmd);
        }

        using var proc = Process.Start(psi)!;
        proc.StandardInput.Close();
        var sb = new StringBuilder();
        var gate = new object();
        void Add(string s) { if (s != null) lock (gate) { if (sb.Length < MaxOutput * 2) sb.AppendLine(s); } }
        proc.OutputDataReceived += (_, e) => Add(e.Data);
        proc.ErrorDataReceived += (_, e) => Add(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            await proc.WaitForExitAsync(linked.Token);
            proc.WaitForExit();
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { }
            if (ct.IsCancellationRequested) throw;
            return new ToolResult(Cap(sb.ToString()) + $"\n[timed out after {timeout}s and was killed]", true);
        }
        var output = Cap(sb.ToString());
        if (string.IsNullOrWhiteSpace(output)) output = "(no output)";
        return new ToolResult($"{output}\n[exit code {proc.ExitCode}]", proc.ExitCode != 0);
    }

    int EffectiveMaxOutput()
    {
        var p = _settings?.Active();
        var model = p?.Model ?? "";
        int ctx = _settings?.GetModelTuning(model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(p, model);
        if (ctx <= 10_000) return 4500;
        if (ctx <= 20_000) return 7000;
        if (ctx <= 40_000) return 12000;
        return MaxOutput;
    }

    string Cap(string s)
    {
        int max = EffectiveMaxOutput();
        return s.Length > max ? s[..max] + $"\n… (output truncated at {max:N0} chars for model context)" : s;
    }
}
