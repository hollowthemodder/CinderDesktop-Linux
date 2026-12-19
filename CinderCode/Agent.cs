using System.Text;
using System.Text.Json.Nodes;
using AgentCode.Llm;
using AgentCode.Tools;

namespace AgentCode;

public enum ApprovalResult { Allow, AllowAlways, Deny }

/// <summary>The agent loop: call model (streaming + fallbacks + tuning), enforce granular permissions, run hooks & tools, compress context.</summary>
public class Agent
{
    public Func<ToolCall, bool, Task<ApprovalResult>> RequestApproval;
    public Action<ChatMsg> OnAssistant;
    public Action<string> OnStreamStart;
    public Action<string> OnStreamDelta;
    public Action OnStreamEnd;
    public Action<ToolCall> OnToolStart;
    public Action<ToolCall, ToolResult, bool> OnToolDone;
    public Action<string> OnStatus;
    public Action<UsageInfo> OnUsage;
    public Action<string> OnFolderRenamed;
    public Action<string> OnCompacted;
    public Action OnFilesChanged;

    public bool AutoAcceptEdits;
    public bool AutoApproveCommands;
    public int MaxSteps = 40;
    public string CustomInstructions = "";
    public ITerminalHost TerminalPanel { get; set; }
    public IBrowserHost BrowserPanel { get; set; }
    public IMusicHost MusicPanel { get; set; }

    public static ILlmClient CreateClient(ProviderProfile p) =>
        p.Kind == ProviderKind.Anthropic ? new AnthropicClient(p) : new OpenAiCompatibleClient(p);

    public static string BuildChatSystemPrompt(AppSettings settings, Session session)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Cinder, a thoughtful, direct, and helpful AI assistant.");
        sb.AppendLine("Respond conversationally and clearly like Claude Chat. Format answers cleanly in Markdown with fenced code blocks when sharing code.");
        sb.AppendLine($"Date: {DateTime.Now:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(settings?.Language) && !settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            sb.AppendLine($"Preferred response language: {settings.Language}");
        if (!string.IsNullOrWhiteSpace(settings?.Agent.GlobalInstructions))
        {
            sb.AppendLine();
            sb.AppendLine("Global Instructions:");
            sb.AppendLine(settings.Agent.GlobalInstructions.Trim());
        }
        var custom = !string.IsNullOrWhiteSpace(settings?.Agent.CustomInstructions) ? settings.Agent.CustomInstructions : settings?.CustomInstructions;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            sb.AppendLine();
            sb.AppendLine("Custom Instructions:");
            sb.AppendLine(custom.Trim());
        }
        var catalog = Addons.AddonManager.LoadCatalog(settings, session?.Folder ?? "");
        if (catalog.Skills.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Installed Skills:");
            sb.AppendLine("<available_skills>");
            foreach (var sk in catalog.Skills.Take(50))
                sb.AppendLine($"  <skill name=\"{sk.Name}\" source=\"{sk.SourceLabel}\" path=\"{sk.FilePath}\">{sk.Description}</skill>");
            sb.AppendLine("</available_skills>");
        }
        if (session?.Summaries is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Earlier Conversation Summary:");
            sb.AppendLine(string.Join("\n", session.Summaries));
        }
        return sb.ToString();
    }

    public static string BuildSystemPrompt(AppSettings settings, Session session)
    {
        if (string.Equals(session?.Mode, "chat", StringComparison.OrdinalIgnoreCase))
            return BuildChatSystemPrompt(settings, session);
        var folder = session?.Folder ?? "";
        var sb = new StringBuilder();
        sb.AppendLine("You are an expert software engineering agent running inside Cinder Code, a desktop AI coding environment.");
        sb.AppendLine("You help the user with coding tasks in their project by reading, searching, editing files, running terminal commands, using Git, and inspecting web apps in the built-in browser.");
        sb.AppendLine();
        sb.AppendLine("Environment:");
        sb.AppendLine($"- Project folder (working directory): {folder}");
        sb.AppendLine($"- OS: {(OperatingSystem.IsWindows() ? "Windows. Default shell: PowerShell." : "Linux. Default shell: Bash.")}");
        sb.AppendLine($"- Date: {DateTime.Now:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(settings?.Language) && !settings.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            sb.AppendLine($"- Preferred response language: {settings.Language}");

        sb.AppendLine();
        sb.AppendLine("Guidelines:");
        sb.AppendLine("- Explore before changing: use list_dir, glob, grep and read_file to understand the code.");
        sb.AppendLine("- Prefer edit_file for small changes; read a file before editing it. Use write_file only for new files or full rewrites.");
        sb.AppendLine("- Keep going until the task is actually complete; verify by building/running tests when possible.");
        sb.AppendLine("- Be concise. Don't repeat file contents back to the user. Use Markdown, with fenced code blocks for code.");
        if (!(settings?.Permissions.RestrictToWorkspace ?? false))
            sb.AppendLine("- You may read/access files outside the project folder anywhere on the system using full paths when needed.");
        if (session?.FolderAutoCreated == true)
            sb.AppendLine("- This session uses an auto-created scratch folder. When creating or organizing a project here, call `rename_project_folder` once to give the folder a clean descriptive name.");

        if (!string.IsNullOrWhiteSpace(settings?.Agent.GlobalInstructions))
        {
            sb.AppendLine();
            sb.AppendLine("Global Instructions:");
            sb.AppendLine(settings.Agent.GlobalInstructions.Trim());
        }
        var custom = !string.IsNullOrWhiteSpace(settings?.Agent.CustomInstructions) ? settings.Agent.CustomInstructions : settings?.CustomInstructions;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            sb.AppendLine();
            sb.AppendLine("Custom Instructions:");
            sb.AppendLine(custom.Trim());
        }

        if ((settings?.Agent.LoadAgentsMd ?? true) && !string.IsNullOrWhiteSpace(folder))
        {
            foreach (var name in new[] { "AGENTS.md", ".cindercode/instructions.md" })
            {
                var p = Path.Combine(folder, name);
                if (File.Exists(p))
                {
                    try
                    {
                        var txt = File.ReadAllText(p);
                        if (txt.Length > 8000) txt = txt[..8000] + "\n… (truncated)";
                        sb.AppendLine();
                        sb.AppendLine($"Project {name}:");
                        sb.AppendLine(txt.Trim());
                    }
                    catch { }
                }
            }
        }

        foreach (var cf in settings?.Agent.CustomContextFiles ?? new())
        {
            if (string.IsNullOrWhiteSpace(cf) || !File.Exists(cf)) continue;
            try
            {
                var txt = File.ReadAllText(cf);
                if (txt.Length > 6000) txt = txt[..6000] + "\n… (truncated)";
                sb.AppendLine();
                sb.AppendLine($"Pinned Context ({Path.GetFileName(cf)}):");
                sb.AppendLine(txt.Trim());
            }
            catch { }
        }

        // Pi-style skills index (<available_skills> keeps base prompt lean until load_skill is called)
        var catalog = Addons.AddonManager.LoadCatalog(settings, folder);
        if (catalog.Skills.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Available Skills (call `load_skill` to read full SKILL.md instructions when a task matches):");
            sb.AppendLine("<available_skills>");
            foreach (var sk in catalog.Skills.Take(50))
                sb.AppendLine($"  <skill name=\"{sk.Name}\" source=\"{sk.SourceLabel}\" path=\"{sk.FilePath}\">{sk.Description}</skill>");
            sb.AppendLine("</available_skills>");
        }

        if (session?.Summaries is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Earlier Conversation Summary:");
            sb.AppendLine(string.Join("\n", session.Summaries));
        }
        return sb.ToString();
    }

    public static void RepairHistory(Session s)
    {
        for (int i = 0; i < s.Messages.Count; i++)
        {
            var m = s.Messages[i];
            if (m.Role != "assistant" || m.Calls.Count == 0) continue;
            int insertAt = i + 1;
            foreach (var c in m.Calls)
            {
                bool has = s.Messages.Skip(i + 1).Any(x => x.Role == "tool" && x.ToolCallId == c.Id);
                if (!has)
                    s.Messages.Insert(insertAt++, new ChatMsg
                    {
                        Role = "tool", ToolCallId = c.Id, ToolName = c.Name, IsError = true,
                        Text = "Interrupted before this tool ran."
                    });
            }
        }
    }

    public static void RecordFileChange(Session session, string fullPath, string kind, int added, int removed, string beforeText, string afterText)
    {
        if (session == null || string.IsNullOrWhiteSpace(fullPath)) return;
        session.ChangedFiles ??= new();
        lock (session.ChangedFiles)
        {
            var rec = session.ChangedFiles.FirstOrDefault(x => string.Equals(x.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            static string TrimSnap(string s) => s == null ? "" : (s.Length > 250_000 ? s[..250_000] : s);
            if (rec == null)
            {
                session.ChangedFiles.Add(new FileChangeRecord
                {
                    FilePath = fullPath,
                    Kind = kind,
                    Added = added,
                    Removed = removed,
                    BeforeText = TrimSnap(beforeText),
                    AfterText = TrimSnap(afterText)
                });
            }
            else
            {
                if (rec.Kind == "created" && kind == "deleted")
                {
                    session.ChangedFiles.Remove(rec);
                    return;
                }
                rec.Kind = rec.Kind == "created" ? "created" : kind;
                rec.AfterText = TrimSnap(afterText);
                var (netAdd, netRem) = ToolRunner.ComputeDiffStats(rec.BeforeText, rec.AfterText);
                rec.Added = netAdd;
                rec.Removed = netRem;
            }
        }
    }

    public Task RunAsync(ProviderProfile provider, Session session, string effort, CancellationToken ct) =>
        RunAsync(new AppSettings { ActiveProvider = provider.Name, Providers = new() { provider }, Effort = effort, MaxSteps = MaxSteps, CustomInstructions = CustomInstructions, AutoAcceptEdits = AutoAcceptEdits, AutoApproveCommands = AutoApproveCommands }, session, ct);

    public async Task RunAsync(AppSettings settings, Session session, CancellationToken ct)
    {
        RepairHistory(session);
        var provider = settings.Active();
        var modelId = settings.ResolveModelId(provider.Model);
        var tools = new ToolRunner(session.Folder, settings, session)
        {
            Terminal = TerminalPanel,
            Browser = BrowserPanel,
            Music = MusicPanel,
            OnFolderRenamed = p => OnFolderRenamed?.Invoke(p),
            OnFileChanged = (path, kind, add, rem, before, after) =>
            {
                RecordFileChange(session, path, kind, add, rem, before, after);
                OnFilesChanged?.Invoke();
            }
        };
        bool isChat = string.Equals(session.Mode, "chat", StringComparison.OrdinalIgnoreCase);
        var lastUserText = session.Messages.LastOrDefault(m => m.Role == "user")?.Text ?? "";
        bool wantsMusic = lastUserText.Contains("music", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("song", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("track", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("audio", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("play ", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("pause", StringComparison.OrdinalIgnoreCase)
            || lastUserText.Contains("volume", StringComparison.OrdinalIgnoreCase);
        var defs = isChat ? (wantsMusic ? ToolRunner.MusicDefinitions() : new List<ToolDef>()) : ToolRunner.Definitions(settings, session);
        if (isChat)
        {
            var chatCatalog = Addons.AddonManager.LoadCatalog(settings, session?.Folder ?? "");
            if (chatCatalog.Skills.Count > 0 && (lastUserText.Contains("skill", StringComparison.OrdinalIgnoreCase) ||
                chatCatalog.Skills.Any(s => lastUserText.Contains(s.Name, StringComparison.OrdinalIgnoreCase))))
            {
                defs.Add(new ToolDef
                {
                    Name = "load_skill",
                    Description = "Load the full SKILL.md instructions for an installed skill when the user asks about or uses it.",
                    SchemaJson = """{"type":"object","properties":{"name":{"type":"string","description":"Skill name from <available_skills>"}},"required":["name"]}"""
                });
            }
        }
        var system = BuildSystemPrompt(settings, session);

        int maxIter = Math.Clamp(settings.Agent.MaxIterations, 5, 200);
        int maxToolCalls = Math.Clamp(settings.Agent.MaxToolCallsPerTurn, 1, 250);
        int totalToolsThisTurn = 0;
        int lengthContinuations = 0;
        var toolCallCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        bool alwaysShell = settings.AutoApproveCommands || AutoApproveCommands;

        await HookRunner.RunAsync(settings, "BeforeTask", "", session.Folder, "{}", ct);
        UsageLedger.LogAgent($"Starting task on {provider.Name} ({modelId})");

        using var runTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        runTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.Agent.AgentTimeoutSeconds, 30, 3600)));
        var rct = runTimeout.Token;

        try
        {
            for (int step = 0; step < maxIter; step++)
            {
                rct.ThrowIfCancellationRequested();
                if (await CompressContextIfNeededAsync(settings, provider, session, system, rct))
                    system = BuildSystemPrompt(settings, session);

                OnStatus?.Invoke("Thinking…");
                LlmResponse resp = null;
                for (int ovRetry = 0; ovRetry < 2; ovRetry++)
                {
                    try
                    {
                        resp = await CompleteWithFallbackAsync(settings, provider, modelId, system, session, defs, rct);
                        break;
                    }
                    catch (Exception ex) when (ovRetry == 0 && IsContextOverflowError(ex.Message))
                    {
                        UsageLedger.LogAgent($"Context overflow from provider ({ex.Message}); running emergency compaction and retrying.");
                        if (await CompressContextIfNeededAsync(settings, provider, session, system, rct, force: true, emergency: true))
                            system = BuildSystemPrompt(settings, session);
                        else
                            throw;
                    }
                }

                if (resp.Usage != null)
                {
                    session.ApiCalls++;
                    if (resp.Usage.HasAnyTokens)
                    {
                        session.TotalInputTokens += resp.Usage.InputTokens;
                        session.TotalOutputTokens += resp.Usage.OutputTokens;
                        session.TotalCachedTokens += resp.Usage.CachedTokens;
                        session.LastContextTokens = resp.Usage.InputTokens + resp.Usage.OutputTokens;
                    }
                    if (resp.Usage.HasRateLimits)
                        session.LastRateLimits = resp.Usage;
                    OnUsage?.Invoke(resp.Usage);
                }

                var asst = new ChatMsg { Role = "assistant", Text = resp.Text ?? "", Model = modelId, Calls = resp.Calls };
                session.Messages.Add(asst);
                OnAssistant?.Invoke(asst);

                if (resp.Calls.Count == 0)
                {
                    if (resp.StopReason is "length" or "max_tokens")
                    {
                        if (settings.Agent.AutoContinueOnLimit && lengthContinuations < 3 && step < maxIter - 1)
                        {
                            lengthContinuations++;
                            var visible = OpenAiCompatibleClient.StripThinkingForHistory(asst.Text);
                            string contPrompt;
                            if (visible.Length < 40)
                            {
                                contPrompt = "Your previous reasoning hit the output limit before giving a response. Skip further reasoning and write your concise, direct final answer now.";
                            }
                            else
                            {
                                var tail = visible.Length > 140 ? visible[^140..] : visible;
                                contPrompt = $"Your previous response was cut off mid-output. Continue IMMEDIATELY from the exact words below without repeating anything before them or adding an intro:\n\"{tail.Trim()}\"";
                            }
                            session.Messages.Add(new ChatMsg { Role = "user", Text = contPrompt });
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(asst.Text) || !asst.Text.Contains("limit reached"))
                        {
                            var note = "\n\n*(Response stopped at the output/context limit — increase Context window in Settings → Models if needed.)*";
                            asst.Text = (asst.Text ?? "") + note;
                            OnAssistant?.Invoke(new ChatMsg { Role = "assistant", Text = note.Trim(), Model = modelId });
                        }
                    }
                    return;
                }

                // Enforce max tool calls per turn
                var calls = resp.Calls;
                if (totalToolsThisTurn + calls.Count > maxToolCalls)
                {
                    int remain = Math.Max(0, maxToolCalls - totalToolsThisTurn);
                    calls = calls.Take(remain).ToList();
                    if (calls.Count == 0)
                    {
                        session.Messages.Add(new ChatMsg { Role = "assistant", Text = $"(Paused: reached max tool calls per turn ({maxToolCalls}).)" });
                        OnAssistant?.Invoke(session.Messages[^1]);
                        return;
                    }
                }
                totalToolsThisTurn += calls.Count;

                // Check if we can run read-only tools in parallel
                bool allReadOnly = settings.Agent.ParallelReadOnlyTools && calls.Count > 1 && calls.All(c =>
                    ToolRunner.IsReadOnly(c.Name) && EvaluatePolicy(settings, tools, c, alwaysShell) == PermissionAction.Allow);

                if (allReadOnly)
                {
                    foreach (var c in calls) OnToolStart?.Invoke(c);
                    OnStatus?.Invoke($"Running {calls.Count} read-only tools in parallel…");
                    var results = await Task.WhenAll(calls.Select(async call =>
                    {
                        var (ok, hookMsg) = await HookRunner.RunAsync(settings, "BeforeTool", call.Name, session.Folder, call.ArgsJson, rct);
                        if (!ok) return (call, res: new ToolResult(hookMsg, true));
                        var res = await Task.Run(() => tools.RunAsync(call.Name, call.ArgsJson, rct), rct);
                        await HookRunner.RunAsync(settings, "AfterTool", call.Name, session.Folder, res.Output, rct);
                        return (call, res);
                    }));
                    foreach (var (call, res) in results)
                    {
                        session.Messages.Add(new ChatMsg { Role = "tool", ToolCallId = call.Id, ToolName = call.Name, Text = res.Output, IsError = res.IsError });
                        OnToolDone?.Invoke(call, res, false);
                    }
                    continue;
                }

                foreach (var call in calls)
                {
                    rct.ThrowIfCancellationRequested();
                    OnToolStart?.Invoke(call);

                    var dupKey = call.Name + "|" + (call.ArgsJson ?? "");
                    toolCallCounts[dupKey] = toolCallCounts.GetValueOrDefault(dupKey) + 1;
                    if (toolCallCounts[dupKey] >= 3)
                    {
                        var dupRes = new ToolResult($"Repeated identical call to '{call.Name}' blocked to prevent an infinite loop. Use the previous output or try a different approach/arguments.", true);
                        session.Messages.Add(new ChatMsg { Role = "tool", ToolCallId = call.Id, ToolName = call.Name, Text = dupRes.Output, IsError = true });
                        OnToolDone?.Invoke(call, dupRes, false);
                        continue;
                    }

                    var (hookOk, hookMsg) = await HookRunner.RunAsync(settings, "BeforeTool", call.Name, session.Folder, call.ArgsJson, rct);
                    if (!hookOk)
                    {
                        var blocked = new ToolResult(hookMsg, true);
                        session.Messages.Add(new ChatMsg { Role = "tool", ToolCallId = call.Id, ToolName = call.Name, Text = blocked.Output, IsError = true });
                        OnToolDone?.Invoke(call, blocked, true);
                        continue;
                    }

                    bool outside = tools.IsOutsideRoot(call.Name, call.ArgsJson);
                    var policy = EvaluatePolicy(settings, tools, call, alwaysShell);

                    ToolResult result;
                    bool denied = false;
                    if (policy == PermissionAction.Deny)
                    {
                        denied = true;
                        result = new ToolResult(settings.Permissions.ReadOnlyMode
                            ? "Blocked: Read-Only mode is enabled in Permissions & Security."
                            : $"Blocked by Permissions policy for '{call.Name}'.", true);
                    }
                    else if (policy == PermissionAction.Ask)
                    {
                        OnStatus?.Invoke("Waiting for permission…");
                        var ans = await RequestApproval(call, outside);
                        if (ans == ApprovalResult.Deny)
                        {
                            denied = true;
                            result = new ToolResult("The user denied this action. Ask what they'd like instead.", true);
                        }
                        else
                        {
                            if (ans == ApprovalResult.AllowAlways)
                            {
                                if (call.Name is "run_command" or "terminal_exec") alwaysShell = true;
                                else AutoAcceptEdits = true;
                            }
                            OnStatus?.Invoke("Running " + call.Name + "…");
                            result = await Task.Run(() => tools.RunAsync(call.Name, call.ArgsJson, rct), rct);
                        }
                    }
                    else
                    {
                        OnStatus?.Invoke("Running " + call.Name + "…");
                        result = await Task.Run(() => tools.RunAsync(call.Name, call.ArgsJson, rct), rct);
                    }

                    session.Messages.Add(new ChatMsg
                    {
                        Role = "tool", ToolCallId = call.Id, ToolName = call.Name,
                        Text = result.Output, IsError = result.IsError
                    });
                    OnToolDone?.Invoke(call, result, denied);
                    await HookRunner.RunAsync(settings, "AfterTool", call.Name, session.Folder, result.Output, rct);
                }
            }
            session.Messages.Add(new ChatMsg { Role = "assistant", Text = $"(Stopped: reached max iterations ({maxIter}). Say \"continue\" to go on.)" });
            OnAssistant?.Invoke(session.Messages[^1]);
        }
        finally
        {
            await HookRunner.RunAsync(settings, "AfterTask", "", session.Folder, "{}", CancellationToken.None);
        }
    }

    async Task<LlmResponse> CompleteWithFallbackAsync(
        AppSettings settings, ProviderProfile provider, string modelId,
        string system, Session session, List<ToolDef> defs, CancellationToken ct)
    {
        var history = session.Messages;
        var tuning = settings.GetModelTuning(modelId);
        var eff = settings.Agent.EnableThinking
            ? (!string.IsNullOrEmpty(tuning?.ReasoningEffort) ? tuning.ReasoningEffort : settings.Effort)
            : "low";

        var opts = new LlmCallOptions
        {
            ModelOverride = modelId,
            Effort = eff,
            Temperature = tuning?.Temperature,
            TopP = tuning?.TopP,
            MaxOutputTokens = tuning?.MaxOutputTokens,
            ContextWindowOverride = tuning?.ContextWindowOverride,
            ThinkingBudget = settings.Agent.EnableThinking ? tuning?.ThinkingBudget : 0,
            StopSequences = tuning?.StopSequences,
            EnableStreaming = provider.EnableStreaming && OnStreamDelta != null,
            OnStreamDelta = delta => OnStreamDelta?.Invoke(delta),
            ProjectName = string.IsNullOrEmpty(session?.FolderName) ? "Scratch" : session.FolderName
        };

        bool startedStream = false;
        if (opts.EnableStreaming)
        {
            opts.OnStreamDelta = d =>
            {
                if (!startedStream) { startedStream = true; OnStreamStart?.Invoke(modelId); }
                OnStreamDelta?.Invoke(d);
            };
        }

        try
        {
            var client = CreateClient(provider);
            var res = await client.CompleteAsync(system, history, defs, ct, eff, opts);
            if (startedStream) OnStreamEnd?.Invoke();
            return res;
        }
        catch (Exception primaryEx) when (!ct.IsCancellationRequested)
        {
            if (startedStream) { OnStreamEnd?.Invoke(); startedStream = false; }

            // Try model/provider fallback if configured
            string fbModel = !string.IsNullOrWhiteSpace(tuning?.FallbackModel) ? tuning.FallbackModel
                : !string.IsNullOrWhiteSpace(provider.FallbackModel) ? provider.FallbackModel
                : settings.DefaultFallbackModel;
            ProviderProfile fbProv = !string.IsNullOrWhiteSpace(provider.FallbackProvider)
                ? settings.Providers.FirstOrDefault(p => p.Name == provider.FallbackProvider && p.Configured) ?? provider
                : provider;

            if (!string.IsNullOrWhiteSpace(fbModel) && (fbModel != modelId || fbProv != provider))
            {
                UsageLedger.LogAgent($"Primary {provider.Name}/{modelId} failed ({primaryEx.Message}); falling back to {fbProv.Name}/{fbModel}.");
                OnStatus?.Invoke($"Fallback to {fbModel}…");
                opts.ModelOverride = settings.ResolveModelId(fbModel);
                opts.EnableStreaming = fbProv.EnableStreaming && OnStreamDelta != null;
                var fbClient = CreateClient(fbProv);
                var res = await fbClient.CompleteAsync(system, history, defs, ct, eff, opts);
                if (startedStream) OnStreamEnd?.Invoke();
                return res;
            }
            throw;
        }
    }

    PermissionAction EvaluatePolicy(AppSettings settings, ToolRunner tools, ToolCall call, bool alwaysShell)
    {
        var perm = settings.Permissions;
        if (perm.ReadOnlyMode && ToolRunner.IsMutating(call.Name))
            return PermissionAction.Deny;

        bool outside = tools.IsOutsideRoot(call.Name, call.ArgsJson);
        if (outside)
        {
            if (perm.RestrictToWorkspace) return PermissionAction.Deny;
            if (perm.AskOutsideWorkspace) return PermissionAction.Ask;
        }

        switch (call.Name)
        {
            case "read_file":
            case "list_dir":
            case "glob":
            case "grep":
                return perm.FileRead;
            case "write_file":
                var path = tools.Resolve(TryStr(call.ArgsJson, "path"));
                bool exists = File.Exists(path);
                if (AutoAcceptEdits && !outside && ((exists && perm.FileModify != PermissionAction.Deny) || (!exists && perm.FileCreate != PermissionAction.Deny)))
                    return PermissionAction.Allow;
                return exists ? perm.FileModify : perm.FileCreate;
            case "edit_file":
                if (AutoAcceptEdits && !outside && perm.FileModify != PermissionAction.Deny)
                    return PermissionAction.Allow;
                return perm.FileModify;
            case "delete_file":
                return perm.FileDelete;
            case "run_command":
            case "terminal_exec":
                var cmd = TryStr(call.ArgsJson, "command");
                if (perm.DangerousCommandProtection && ToolRunner.IsDangerousCommand(cmd))
                    return PermissionAction.Ask;
                if (cmd.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) || cmd.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || cmd.EndsWith(".sh", StringComparison.OrdinalIgnoreCase))
                    return perm.ExternalScripts == PermissionAction.Allow && alwaysShell ? PermissionAction.Allow : perm.ExternalScripts;
                if (alwaysShell && perm.TerminalExec != PermissionAction.Deny)
                    return PermissionAction.Allow;
                return perm.TerminalExec;
            case "terminal_create":
            case "terminal_stop":
                return alwaysShell && perm.TerminalExec != PermissionAction.Deny ? PermissionAction.Allow : perm.TerminalExec;
            case "terminal_read":
            case "terminal_list":
                return perm.TerminalExec == PermissionAction.Deny ? PermissionAction.Deny : PermissionAction.Allow;
            case "load_skill":
                return PermissionAction.Allow;
            case "manage_addons":
                var mact = TryStr(call.ArgsJson, "action");
                if (mact is "list" or "reload") return PermissionAction.Allow;
                return perm.CustomTools;
            case "browser_navigate":
                if (perm.BrowserAccess == PermissionAction.Deny) return PermissionAction.Deny;
                var url = TryStr(call.ArgsJson, "url");
                bool isLocal = url.Contains("localhost", StringComparison.OrdinalIgnoreCase) || url.Contains("127.0.0.1");
                if (isLocal) return perm.BrowserLocalhost;
                return settings.Browser.ConfirmExternalNavigation ? PermissionAction.Ask : perm.BrowserExternalNav;
            case "browser_inspect":
            case "browser_click":
            case "browser_type":
            case "browser_screenshot":
            case "browser_console":
                return perm.BrowserAccess;
            case "git_status":
            case "git_diff":
                return perm.GitOps == PermissionAction.Deny ? PermissionAction.Deny : PermissionAction.Allow;
            case "git_branch":
            case "git_commit":
                return perm.GitOps;
            default:
                if (call.Name.StartsWith("mcp__", StringComparison.Ordinal))
                {
                    var mcp = McpManager.ResolveTool(settings, call.Name);
                    if (mcp != null && mcp.Value.cfg.Permission != PermissionAction.Ask)
                        return mcp.Value.cfg.Permission;
                    return perm.McpTools;
                }
                return perm.CustomTools;
        }
    }

    static string TryStr(string json, string prop)
    {
        try { return JsonNode.Parse(json)?[prop]?.ToString() ?? ""; }
        catch { return ""; }
    }

    static bool IsContextOverflowError(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return false;
        var m = msg.ToLowerInvariant();
        return m.Contains("longer than the context length") ||
               m.Contains("context_length_exceeded") ||
               m.Contains("maximum context length") ||
               m.Contains("context length") && m.Contains("exceed") ||
               m.Contains("too many tokens");
    }

    public static long EstimateFullContextTokens(string system, Session session, int toolCount = 24)
    {
        long msgChars = session?.Messages.Sum(m => (long)(m.Text?.Length ?? 0) + m.Calls.Sum(c => c.ArgsJson?.Length ?? 0)) ?? 0;
        long sysChars = system?.Length ?? 0;
        long schemaTokens = toolCount * 45;
        return Math.Max(1, (msgChars + sysChars) / 3 + (session?.Messages.Count > 0 ? schemaTokens : 0));
    }

    public async Task<(bool compacted, string detail)> CompactNowAsync(AppSettings settings, ProviderProfile provider, Session session, CancellationToken ct)
    {
        var sys = BuildSystemPrompt(settings, session);
        long before = Math.Max(session.LastContextTokens, EstimateFullContextTokens(sys, session));
        bool ok = await CompressContextIfNeededAsync(settings, provider, session, sys, ct, force: true);
        if (!ok) return (false, "Conversation is already compact.");
        var afterSys = BuildSystemPrompt(settings, session);
        long after = EstimateFullContextTokens(afterSys, session);
        return (true, $"Compacted {ModelLimits.FormatTokens(before)} → {ModelLimits.FormatTokens(after)} tokens.");
    }

    async Task<bool> CompressContextIfNeededAsync(AppSettings settings, ProviderProfile provider, Session session, string systemPrompt, CancellationToken ct, bool force = false, bool emergency = false)
    {
        if (!force && !settings.Agent.AutoCompressContext && !settings.Agent.AutoSummarizeContext) return false;
        int limit = settings.GetModelTuning(provider.Model)?.ContextWindowOverride ?? ModelLimits.ContextWindow(provider, provider.Model);
        limit = Math.Min(settings.Agent.MaxConversationContextTokens, limit);
        int threshold = (int)(limit * (Math.Clamp(settings.Agent.CompressThresholdPercent, 40, 95) / 100.0));
        int targetBudget = Math.Max(1024, (int)(limit * (emergency ? 0.45 : 0.55)));

        long estBefore = Math.Max(session.LastContextTokens, EstimateFullContextTokens(systemPrompt, session));
        if (!force && estBefore < threshold) return false;
        if (session.Messages.Count < 2) return false;

        bool changed = false;

        // Stage 1: Trim oversized older tool/assistant messages (and tail tool blobs if tight/emergency)
        if (force || settings.Agent.AutoCompressContext)
        {
            int keepTail = emergency ? 1 : (limit <= 32_768 ? Math.Min(2, session.Messages.Count) : Math.Min(4, session.Messages.Count));
            int capIdx = Math.Max(0, session.Messages.Count - keepTail);
            for (int i = 0; i < session.Messages.Count; i++)
            {
                var m = session.Messages[i];
                bool inTail = i >= capIdx;
                int toolCap = inTail ? (emergency || limit <= 16_384 ? 600 : 12000) : 160;
                int textCap = inTail ? (emergency ? 1200 : int.MaxValue) : 800;

                if (m.Role == "tool" && m.Text.Length > toolCap)
                {
                    m.Text = m.Text[..Math.Max(120, toolCap / 2)] + "\n… [compacted earlier tool output]";
                    changed = true;
                }
                else if (m.Role is "assistant" or "user" && m.Text.Length > textCap)
                {
                    m.Text = m.Text[..(textCap / 2)] + "\n… [compacted earlier message]";
                    changed = true;
                }
            }
        }

        // Stage 2: Summarize & prune older messages whenever still above target budget (or forced with >= 3 msgs)
        long estAfterToolTrim = EstimateFullContextTokens(systemPrompt, session);
        if ((force || settings.Agent.AutoSummarizeContext) && session.Messages.Count >= 3 && (emergency || estAfterToolTrim > targetBudget))
        {
            int minKeep = (emergency || limit <= 32_768) ? 1 : Math.Min(2, session.Messages.Count);
            int idealCut = Math.Max(2, (session.Messages.Count * 2) / 3);
            int cut = Math.Min(idealCut, session.Messages.Count - minKeep);
            while (cut > 1 && cut < session.Messages.Count - minKeep && session.Messages[cut].Role != "user")
                cut++;
            if (cut >= session.Messages.Count - minKeep || session.Messages[cut].Role != "user")
            {
                cut = Math.Min(idealCut, session.Messages.Count - minKeep);
                while (cut > 0 && session.Messages[cut].Role == "tool") cut--;
            }

            if (cut >= 1 && cut < session.Messages.Count)
            {
                var slice = session.Messages.Take(cut).ToList();
                var textToSum = string.Join("\n", slice.Where(x => !string.IsNullOrWhiteSpace(x.Text)).Select(x => $"{x.Role}: {(x.Text.Length > 300 ? x.Text[..300] : x.Text)}"));
                if (textToSum.Length > 3500) textToSum = textToSum[..3500] + "\n…";

                string summaryText = "";
                if (!emergency)
                {
                    try
                    {
                        OnStatus?.Invoke("Compacting context…");
                        var client = CreateClient(provider);
                        var sumOpts = new LlmCallOptions
                        {
                            ModelOverride = settings.ResolveModelId(provider.Model),
                            EnableStreaming = false,
                            MaxOutputTokens = 350,
                            ContextWindowOverride = settings.GetModelTuning(provider.Model)?.ContextWindowOverride
                        };
                        var sum = await client.CompleteAsync(
                            "Summarize this prior conversation concisely in <= 6 short bullet points (decisions, file paths, facts only).",
                            new List<ChatMsg> { new() { Role = "user", Text = textToSum } }, new List<ToolDef>(), ct, "low", sumOpts);
                        summaryText = sum.Text?.Trim() ?? "";
                    }
                    catch { }
                }

                if (string.IsNullOrWhiteSpace(summaryText))
                {
                    var bullets = slice
                        .Where(x => x.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(x.Text))
                        .TakeLast(5)
                        .Select(x => $"- {x.Role}: {(x.Text.Length > 140 ? x.Text[..140].Replace('\n', ' ') + "…" : x.Text.Replace('\n', ' '))}");
                    summaryText = string.Join("\n", bullets);
                }

                if (summaryText.Length > 900) summaryText = summaryText[..900] + "…";
                if (!string.IsNullOrWhiteSpace(summaryText))
                {
                    session.Summaries.Add(summaryText);
                    while (session.Summaries.Count > 2)
                        session.Summaries.RemoveAt(0);
                }
                session.Messages.RemoveRange(0, cut);
                changed = true;
            }
        }

        // Stage 3: Hard budget guarantee — ensure new estimated tokens actually fit comfortably under targetBudget (never 100%!)
        long currentEst = EstimateFullContextTokens(BuildSystemPrompt(settings, session), session);
        while (currentEst > targetBudget && session.Messages.Count > 1)
        {
            if (session.Messages[0].Role == "assistant" && session.Messages[0].Calls.Count > 0)
            {
                // Drop assistant + its tool responses together cleanly
                session.Messages.RemoveAt(0);
                while (session.Messages.Count > 1 && session.Messages[0].Role == "tool")
                    session.Messages.RemoveAt(0);
            }
            else
            {
                session.Messages.RemoveAt(0);
            }
            changed = true;
            currentEst = EstimateFullContextTokens(BuildSystemPrompt(settings, session), session);
        }

        if (currentEst > targetBudget && session.Messages.Count == 1)
        {
            var only = session.Messages[0];
            int maxChars = Math.Max(400, (targetBudget * 3) / 2);
            if (only.Text.Length > maxChars)
            {
                only.Text = only.Text[..maxChars] + "\n… [trimmed to fit context window]";
                changed = true;
                currentEst = EstimateFullContextTokens(BuildSystemPrompt(settings, session), session);
            }
        }

        if (changed)
        {
            var newEst = (int)Math.Min(limit - 128, Math.Max(1, currentEst));
            session.LastContextTokens = newEst;
            OnUsage?.Invoke(new UsageInfo());
            var info = $"Compacted context ({ModelLimits.FormatTokens(estBefore)} → {ModelLimits.FormatTokens(newEst)} tokens).";
            UsageLedger.LogAgent(info);
            OnCompacted?.Invoke(info);
        }
        return changed;
    }
}
