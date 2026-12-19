using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentCode.Llm;

public class ToolCall
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string ArgsJson { get; set; } = "{}";
}

public class AttachmentItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string MimeType { get; set; } = "";
    public bool IsImage { get; set; }
    public string Base64Data { get; set; } = "";
    public string TextContent { get; set; } = "";
    public long SizeBytes { get; set; }
}

/// <summary>Provider-neutral message. Role: user | assistant | tool.</summary>
public class ChatMsg
{
    public string Role { get; set; } = "user";
    public string Text { get; set; } = "";
    public string Model { get; set; } = "";
    public List<ToolCall> Calls { get; set; } = new();
    public List<AttachmentItem> Attachments { get; set; } = new();
    public string ToolCallId { get; set; } = "";
    public string ToolName { get; set; } = "";
    public bool IsError { get; set; }
}

public static class AttachmentHelper
{
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };

    public static AttachmentItem LoadFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var fi = new FileInfo(path);
        var ext = fi.Extension.ToLowerInvariant();
        if (ImageExts.Contains(ext))
        {
            if (fi.Length > 10 * 1024 * 1024)
                throw new InvalidOperationException($"Image '{fi.Name}' exceeds 10 MB limit.");
            var bytes = File.ReadAllBytes(path);
            return new AttachmentItem
            {
                Name = fi.Name, Path = path, IsImage = true, SizeBytes = fi.Length,
                MimeType = ext switch { ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => "image/png" },
                Base64Data = Convert.ToBase64String(bytes)
            };
        }

        const int maxRead = 256 * 1024;
        byte[] raw;
        using (var fs = File.OpenRead(path))
        {
            int len = (int)Math.Min(fi.Length, maxRead);
            raw = new byte[len];
            int off = 0;
            while (off < len)
            {
                int r = fs.Read(raw, off, len - off);
                if (r <= 0) break;
                off += r;
            }
            if (off < len) Array.Resize(ref raw, off);
        }

        bool looksBinary = raw.Take(Math.Min(raw.Length, 4096)).Any(b => b == 0);
        string text;
        if (looksBinary)
            text = $"[Binary file '{fi.Name}' ({FormatSize(fi.Length)}), path: {path}]";
        else
        {
            text = System.Text.Encoding.UTF8.GetString(raw);
            if (text.Length > 48000) text = text[..48000] + "\n… (truncated)";
            if (fi.Length > maxRead) text += $"\n… ({FormatSize(fi.Length)} total; full path: {path})";
        }
        return new AttachmentItem
        {
            Name = fi.Name, Path = path, IsImage = false, SizeBytes = fi.Length,
            MimeType = "text/plain", TextContent = text
        };
    }

    public static AttachmentItem FromImageBytes(byte[] pngBytes, string name = "pasted-image.png") => new()
    {
        Name = name, Path = "", IsImage = true, SizeBytes = pngBytes.Length,
        MimeType = "image/png", Base64Data = Convert.ToBase64String(pngBytes)
    };

    public static string BuildUserContentText(ChatMsg m)
    {
        if (m.Attachments == null || m.Attachments.Count == 0) return m.Text ?? "";
        var sb = new System.Text.StringBuilder(m.Text ?? "");
        foreach (var a in m.Attachments)
        {
            if (a.IsImage)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append($"[Attached image: {a.Name}]");
            }
            else if (!string.IsNullOrEmpty(a.TextContent))
            {
                var ext = Path.GetExtension(a.Name).TrimStart('.');
                sb.AppendLine().AppendLine();
                sb.AppendLine($"[Attached file: {a.Name}{(string.IsNullOrEmpty(a.Path) ? "" : $" ({a.Path})")}]");
                sb.AppendLine($"```{ext}");
                sb.AppendLine(a.TextContent);
                sb.Append("```");
            }
        }
        return sb.ToString();
    }

    public static string FormatSize(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB"
        : $"{bytes} B";
}

public class ToolDef
{
    public string Name { get; set; }
    public string Description { get; set; }
    public string SchemaJson { get; set; }
    public JsonNode Schema() => JsonNode.Parse(SchemaJson)!;
}

public class UsageInfo
{
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CachedTokens { get; set; }
    public int TotalTokens => InputTokens + OutputTokens;
    public int? RateLimitRequestsLimit { get; set; }
    public int? RateLimitRequestsRemaining { get; set; }
    public string RateLimitRequestsReset { get; set; } = "";
    public int? RateLimitTokensLimit { get; set; }
    public int? RateLimitTokensRemaining { get; set; }
    public string RateLimitTokensReset { get; set; } = "";
    public double? ProviderReportedCostUsd { get; set; }
    public bool HasAnyTokens => InputTokens > 0 || OutputTokens > 0;
    public bool HasRateLimits => RateLimitRequestsRemaining.HasValue || RateLimitTokensRemaining.HasValue;
}

public class AccountQuotaInfo
{
    public string Label { get; set; } = "";
    public string PrimaryText { get; set; } = "";
    public string SecondaryText { get; set; } = "";
    public double? UsedFraction { get; set; }
}

public record EffortOption(string Id, string Label, string Badge = null, bool IsWarningBadge = false);

public static class ModelLimits
{
    static readonly ConcurrentDictionary<string, int> DiscoveredContexts = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, int> NativeMaxContexts = new(StringComparer.OrdinalIgnoreCase);

    static string CtxKey(ProviderProfile p, string model) => $"{GetOrigin(p?.BaseUrl)}|{model?.Trim()}";

    public static void RecordContextWindow(ProviderProfile p, string model, int ctx, int? nativeMax = null)
    {
        if (string.IsNullOrWhiteSpace(model)) return;
        if (ctx >= 1024 && ctx <= 2_000_000)
        {
            DiscoveredContexts[CtxKey(p, model)] = ctx;
            DiscoveredContexts["*|" + model.Trim()] = ctx;
        }
        if (nativeMax is >= 1024 and <= 2_000_000)
            NativeMaxContexts[CtxKey(p, model)] = nativeMax.Value;
    }

    public static int? NativeMaxContext(ProviderProfile p, string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        return NativeMaxContexts.TryGetValue(CtxKey(p, model), out int n) ? n : null;
    }

    public static int ContextWindow(string model) => ContextWindow(null, model);

    public static int ContextWindow(ProviderProfile p, string model)
    {
        if (!string.IsNullOrWhiteSpace(model))
        {
            if (p != null && DiscoveredContexts.TryGetValue(CtxKey(p, model), out int exact)) return exact;
            if (p == null && DiscoveredContexts.TryGetValue("*|" + model.Trim(), out int cached)) return cached;
        }

        if (p?.IsLocal == true)
            return NativeMaxContext(p, model) is int nm ? Math.Clamp(nm, 4096, 16_384) : 16_384;

        if (string.IsNullOrWhiteSpace(model)) return 128_000;
        var m = model.ToLowerInvariant();
        if (m.Contains("gemini-2.") || m.Contains("gemini-1.5") || m.Contains("gemini-3") || m.Contains("gemini-4") || m.Contains("gpt-4.1")) return 1_000_000;
        if (m.Contains("claude")) return 200_000;
        if (m.Contains("o4-") || m.Contains("o3") || m.Contains("o1")) return 200_000;
        if (m.Contains("gpt-4o") || m.Contains("gpt-4-turbo") || m.Contains("gpt-5")) return 128_000;
        if (m.Contains("deepseek")) return 128_000;
        if (m.Contains("llama-3.3") || m.Contains("llama-3.1") || m.Contains("qwen")) return 128_000;
        return 128_000;
    }

    public static bool SupportsTemperature(ProviderProfile p, string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") || m.Contains("/o1") || m.Contains("/o3") || m.Contains("/o4"))
            return false;
        if (m.Contains("deepseek-reasoner")) return false;
        return true;
    }

    public static bool SupportsTopP(ProviderProfile p, string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") || m.Contains("/o1") || m.Contains("/o3") || m.Contains("/o4"))
            return false;
        if (m.Contains("deepseek-reasoner")) return false;
        return true;
    }

    public static bool SupportsStopSequences(ProviderProfile p, string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4")) return false;
        return true;
    }

    public static bool SupportsThinkingBudget(ProviderProfile p, string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        return (p?.Kind == ProviderKind.Anthropic || m.Contains("claude")) &&
               !(m.Contains("claude-2") || m.Contains("claude-3-haiku") || m.Contains("claude-3-opus") || m.Contains("claude-3-sonnet"));
    }

    public static string FormatTokens(long tokens)
    {
        if (tokens >= 1_000_000) return (tokens / 1_000_000.0).ToString("0.#") + "M";
        if (tokens >= 1_000) return (tokens / 1_000.0).ToString("0.#") + "k";
        return tokens.ToString("N0");
    }

    public static int? HeaderInt(HttpResponseHeaders headers, params string[] names)
    {
        foreach (var n in names)
            if (headers.TryGetValues(n, out var vals) && int.TryParse(vals.FirstOrDefault(), out var v))
                return v;
        return null;
    }

    public static string HeaderStr(HttpResponseHeaders headers, params string[] names)
    {
        foreach (var n in names)
            if (headers.TryGetValues(n, out var vals))
                return vals.FirstOrDefault() ?? "";
        return "";
    }

    static readonly HttpClient QuotaHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<AccountQuotaInfo> FetchAccountQuotaAsync(ProviderProfile p, CancellationToken ct)
    {
        if (p == null || string.IsNullOrWhiteSpace(p.ApiKey)) return null;
        var baseUrl = (p.BaseUrl ?? "").TrimEnd('/');

        if (baseUrl.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/key");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
            using var resp = await QuotaHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?["data"];
            if (node == null) return null;
            double? usage = (double?)node["usage"];
            double? limit = (double?)node["limit"];
            double? rem = (double?)node["limit_remaining"];
            bool isFree = (bool?)node["is_free_tier"] ?? false;
            return new AccountQuotaInfo
            {
                Label = "OpenRouter key usage",
                PrimaryText = limit.HasValue
                    ? $"${usage ?? 0:0.00} / ${limit:0.00} used (${rem ?? Math.Max(0, limit.Value - (usage ?? 0)):0.00} left)"
                    : $"${usage ?? 0:0.0000} spent" + (isFree ? " (free tier)" : ""),
                SecondaryText = node["rate_limit"] is JsonObject rl
                    ? $"Rate limit: {rl["requests"]} req / {rl["interval"]}"
                    : "",
                UsedFraction = limit is > 0 && usage.HasValue ? Math.Clamp(usage.Value / limit.Value, 0, 1) : null
            };
        }

        if (baseUrl.Contains("api.deepseek.com", StringComparison.OrdinalIgnoreCase))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
            using var resp = await QuotaHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
            var info = root?["balance_infos"] is JsonArray bi && bi.Count > 0 ? bi[0] : null;
            if (info == null) return null;
            var currency = info["currency"]?.ToString() ?? "USD";
            var total = info["total_balance"]?.ToString() ?? "0";
            return new AccountQuotaInfo
            {
                Label = "DeepSeek balance",
                PrimaryText = $"{total} {currency} available",
                SecondaryText = (bool?)root?["is_available"] == true ? "Account active" : "Balance depleted"
            };
        }

        return null;
    }

    public static List<EffortOption> SupportedEfforts(ProviderProfile p, string model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(m)) return new();

        // Anthropic Claude (3.7+, 4.x, 5.x): thinking budget / max effort
        if (p?.Kind == ProviderKind.Anthropic || m.Contains("claude"))
        {
            if (m.Contains("claude-2") || m.Contains("claude-3-haiku") || m.Contains("claude-3-opus") || m.Contains("claude-3-sonnet"))
                return new();
            return new()
            {
                new("low", "Low"),
                new("medium", "Medium", "Recommended"),
                new("high", "High"),
                new("max", "Max", "3.5× or more usage", true)
            };
        }

        // Google Gemini 2.5 / 3 / 4+ (OpenAI-compatible reasoning_effort)
        if (m.Contains("gemini-2.5") || m.Contains("gemini-3") || m.Contains("gemini-4"))
        {
            return new()
            {
                new("low", "Low"),
                new("medium", "Medium", "Recommended"),
                new("high", "High")
            };
        }

        // OpenAI o-series & gpt-5, plus Groq gpt-oss / OpenRouter reasoning models
        if (m.StartsWith("o1") || m.StartsWith("o3") || m.StartsWith("o4") ||
            m.Contains("/o1") || m.Contains("/o3") || m.Contains("/o4") ||
            m.Contains("gpt-5") || m.Contains("gpt-oss"))
        {
            return new()
            {
                new("low", "Low"),
                new("medium", "Medium", "Recommended"),
                new("high", "High")
            };
        }

        return new();
    }

    public static string EffectiveEffort(ProviderProfile p, string model, string requested)
    {
        var opts = SupportedEfforts(p, model);
        if (opts.Count == 0) return "";
        var req = (requested ?? "").ToLowerInvariant();
        if (opts.Any(o => o.Id == req)) return req;
        return opts.Any(o => o.Id == "high") ? "high" : opts[^1].Id;
    }

    public static string EffortLabel(string id) => id switch
    {
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "max" => "Max",
        _ => ""
    };

    static readonly string[] NonChatMarkers =
    {
        "embedding", "embed-", "nomic-embed", "mxbai-embed", "all-minilm", "bge-", "snowflake-arctic-embed",
        "whisper", "tts", "orpheus", "dall-e", "imagen", "veo", "sora",
        "transcribe", "moderation", "babbage", "davinci", "/aqa", "aqa", "audio-preview", "realtime",
        "prompt-guard", "llama-guard", "safeguard"
    };

    static bool IsChatModel(string id)
    {
        var lower = id.ToLowerInvariant();
        return !NonChatMarkers.Any(m => lower.Contains(m));
    }

    static readonly HttpClient LocalProbeHttp = new() { Timeout = TimeSpan.FromMilliseconds(1300) };

    public static bool IsLoopbackUrl(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return false;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var u)) return false;
        var h = u.Host.ToLowerInvariant();
        return h is "localhost" or "127.0.0.1" or "::1" or "0.0.0.0";
    }

    public static string NormalizeOpenAiBaseUrl(string baseUrl)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(b)) return b;
        if (Uri.TryCreate(b, UriKind.Absolute, out var u) && IsLoopbackUrl(b) && (u.AbsolutePath == "" || u.AbsolutePath == "/"))
            return b + "/v1";
        return b;
    }

    public static bool IsOllamaInstalled()
    {
        try
        {
            var exe = OperatingSystem.IsWindows() ? "ollama.exe" : "ollama";
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(Path.Combine(dir.Trim(), exe))) return true;
            }
            if (OperatingSystem.IsWindows())
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var prog = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (File.Exists(Path.Combine(local, "Programs", "Ollama", "ollama.exe")) ||
                    File.Exists(Path.Combine(prog, "Ollama", "ollama.exe")))
                    return true;
            }
            else
            {
                if (File.Exists("/usr/local/bin/ollama") || File.Exists("/usr/bin/ollama") ||
                    File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "ollama")))
                    return true;
            }
            var ollamaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
            if (Directory.Exists(ollamaDir)) return true;
        }
        catch { }
        return false;
    }

    static string GetOrigin(string baseUrl) =>
        Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}" : (baseUrl ?? "").Trim().TrimEnd('/');

    public static async Task<(bool online, List<string> models, string detail)> ProbeLocalAsync(ProviderProfile p, CancellationToken ct, bool chatOnly = true)
    {
        var models = new List<string>();
        if (p == null || string.IsNullOrWhiteSpace(p.BaseUrl)) return (false, models, "No URL");
        var apiBase = NormalizeOpenAiBaseUrl(p.BaseUrl);
        var origin = GetOrigin(p.BaseUrl);
        bool reachable = false;
        string extraNote = "";

        // 1. Standard OpenAI /v1/models
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiBase + "/models");
            if (!string.IsNullOrWhiteSpace(p.ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
            LlmExecutor.ApplyCustomHeaders(req, p);
            using var resp = await LocalProbeHttp.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                reachable = true;
                var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                var arr = root?["data"] as JsonArray ?? root?["models"] as JsonArray;
                if (arr != null)
                {
                    foreach (var item in arr)
                    {
                        var id = (item?["id"] ?? item?["name"])?.ToString()?.Trim();
                        if (string.IsNullOrEmpty(id)) continue;
                        if (chatOnly && !IsChatModel(id)) continue;
                        if (!models.Contains(id, StringComparer.OrdinalIgnoreCase)) models.Add(id);
                    }
                }
            }
        }
        catch { }

        // 2. Ollama native /api/tags, /api/ps, and /api/show (detects models + real context_length / num_ctx)
        if (p.IsOllama || (!reachable && models.Count == 0))
        {
            var runningCtx = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var psReq = new HttpRequestMessage(HttpMethod.Get, origin + "/api/ps");
                using var psResp = await LocalProbeHttp.SendAsync(psReq, ct);
                if (psResp.IsSuccessStatusCode)
                {
                    reachable = true;
                    var psRoot = JsonNode.Parse(await psResp.Content.ReadAsStringAsync(ct));
                    if (psRoot?["models"] is JsonArray psArr)
                    {
                        foreach (var item in psArr)
                        {
                            var nm = (item?["name"] ?? item?["model"])?.ToString()?.Trim();
                            int ctxLen = (int?)item?["context_length"] ?? 0;
                            if (!string.IsNullOrEmpty(nm) && ctxLen >= 1024)
                            {
                                runningCtx[nm] = ctxLen;
                                RecordContextWindow(p, nm, ctxLen);
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, origin + "/api/tags");
                using var resp = await LocalProbeHttp.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    reachable = true;
                    var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (root?["models"] is JsonArray arr)
                    {
                        var notes = new List<string>();
                        foreach (var item in arr)
                        {
                            var id = (item?["name"] ?? item?["model"])?.ToString()?.Trim();
                            if (string.IsNullOrEmpty(id)) continue;
                            if (chatOnly && !IsChatModel(id)) continue;
                            if (!models.Contains(id, StringComparer.OrdinalIgnoreCase)) models.Add(id);

                            int? nativeCtx = null;
                            int? modelfileNumCtx = null;
                            if (notes.Count < 6)
                            {
                                try
                                {
                                    using var showReq = new HttpRequestMessage(HttpMethod.Post, origin + "/api/show")
                                    {
                                        Content = new System.Net.Http.StringContent(new JsonObject { ["model"] = id }.ToJsonString(), System.Text.Encoding.UTF8, "application/json")
                                    };
                                    using var showResp = await LocalProbeHttp.SendAsync(showReq, ct);
                                    if (showResp.IsSuccessStatusCode)
                                    {
                                        var sj = JsonNode.Parse(await showResp.Content.ReadAsStringAsync(ct));
                                        if (sj?["model_info"] is JsonObject mi)
                                        {
                                            foreach (var kv in mi)
                                            {
                                                if (kv.Key.EndsWith("context_length", StringComparison.OrdinalIgnoreCase) &&
                                                    int.TryParse(kv.Value?.ToString(), out int cval) && cval >= 1024)
                                                {
                                                    nativeCtx = cval;
                                                    break;
                                                }
                                            }
                                        }
                                        var parms = sj?["parameters"]?.ToString() ?? "";
                                        var mCtx = System.Text.RegularExpressions.Regex.Match(parms, @"num_ctx\s+(\d+)");
                                        if (mCtx.Success && int.TryParse(mCtx.Groups[1].Value, out int nval) && nval >= 1024)
                                            modelfileNumCtx = nval;
                                    }
                                }
                                catch { }
                            }

                            int effCtx = runningCtx.TryGetValue(id, out int rc) ? rc
                                : (modelfileNumCtx ?? (nativeCtx.HasValue ? Math.Clamp(nativeCtx.Value, 4096, 16_384) : 16_384));
                            RecordContextWindow(p, id, effCtx, nativeCtx);

                            var psize = item?["details"]?["parameter_size"]?.ToString();
                            var quant = item?["details"]?["quantization_level"]?.ToString();
                            if (notes.Count < 2 && (!string.IsNullOrEmpty(psize) || !string.IsNullOrEmpty(quant)))
                                notes.Add($"{id} ({psize} {quant} · {FormatTokens(effCtx)} ctx)".Trim());
                        }
                        if (notes.Count > 0) extraNote = string.Join(", ", notes);
                    }
                }
            }
            catch { }
        }

        // 2b. If Ollama daemon isn't running yet but `ollama` CLI is installed, query `ollama list`
        if (p.IsOllama && !reachable && IsOllamaInstalled())
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("ollama", "list")
                {
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    UseShellExecute = false, CreateNoWindow = true
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                if (proc != null)
                {
                    var output = await proc.StandardOutput.ReadToEndAsync(ct);
                    await proc.WaitForExitAsync(ct);
                    if (proc.ExitCode == 0)
                    {
                        reachable = true;
                        foreach (var line in output.Split('\n').Skip(1))
                        {
                            var name = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                            if (string.IsNullOrEmpty(name)) continue;
                            if (chatOnly && !IsChatModel(name)) continue;
                            if (!models.Contains(name, StringComparer.OrdinalIgnoreCase)) models.Add(name);
                        }
                        if (models.Count > 0) extraNote = $"detected via ollama CLI ({models.Count})";
                    }
                }
            }
            catch { }
        }

        // 3. LM Studio REST /api/v0/models fallback (+ real loaded_context_length)
        if (p.Name.Contains("LM Studio", StringComparison.OrdinalIgnoreCase) || origin.Contains(":1234") || (models.Count == 0 && !reachable))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, origin + "/api/v0/models");
                using var resp = await LocalProbeHttp.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    reachable = true;
                    var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
                    if (root?["data"] is JsonArray arr)
                    {
                        foreach (var item in arr)
                        {
                            var state = item?["state"]?.ToString() ?? "";
                            var id = item?["id"]?.ToString()?.Trim();
                            if (string.IsNullOrEmpty(id)) continue;
                            if (chatOnly && !IsChatModel(id)) continue;
                            if (!models.Contains(id, StringComparer.OrdinalIgnoreCase)) models.Add(id);

                            int? loadedCtx = (int?)item?["loaded_context_length"];
                            int? maxCtx = (int?)item?["max_context_length"];
                            int effCtx = loadedCtx is >= 1024 ? loadedCtx.Value : (maxCtx is >= 1024 ? maxCtx.Value : 8_192);
                            RecordContextWindow(p, id, effCtx, maxCtx);

                            if (state == "loaded" && string.IsNullOrEmpty(extraNote))
                                extraNote = $"loaded: {id} ({FormatTokens(effCtx)} ctx)";
                        }
                    }
                }
            }
            catch { }
        }

        // 4. llama.cpp /props context length check
        if (reachable && (p.Name.Contains("llama.cpp", StringComparison.OrdinalIgnoreCase) || origin.Contains(":8080")))
        {
            try
            {
                using var propsResp = await LocalProbeHttp.SendAsync(new HttpRequestMessage(HttpMethod.Get, origin + "/props"), ct);
                if (propsResp.IsSuccessStatusCode)
                {
                    var pj = JsonNode.Parse(await propsResp.Content.ReadAsStringAsync(ct));
                    int nCtx = (int?)pj?["default_generation_settings"]?["n_ctx"] ?? 0;
                    if (nCtx >= 1024)
                        foreach (var m in models) RecordContextWindow(p, m, nCtx, nCtx);
                }
            }
            catch { }
        }

        var ordered = models.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var summary = !reachable ? "Offline" : ordered.Count > 0 ? $"Online · {ordered.Count} model{(ordered.Count == 1 ? "" : "s")}{(string.IsNullOrEmpty(extraNote) ? "" : " · " + extraNote)}" : "Online (no models loaded)";
        return (reachable, ordered, summary);
    }

    public static async Task<List<string>> FetchModelsAsync(ProviderProfile p, CancellationToken ct, bool chatOnly = true)
    {
        var list = new List<string>();
        if (p == null || string.IsNullOrWhiteSpace(p.BaseUrl)) return list;
        if (p.IsLocal)
        {
            var (online, localModels, _) = await ProbeLocalAsync(p, ct, chatOnly);
            return localModels;
        }
        var baseUrl = p.BaseUrl.TrimEnd('/');
        var url = p.Kind == ProviderKind.Anthropic ? baseUrl + "/v1/models" : baseUrl + "/models";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        var token = p.Kind == ProviderKind.Anthropic ? p.ApiKey : await GoogleAuth.ResolveBearerTokenAsync(p, ct);
        if (!string.IsNullOrWhiteSpace(token))
        {
            if (p.Kind == ProviderKind.Anthropic)
            {
                req.Headers.Add("x-api-key", token);
                req.Headers.Add("anthropic-version", "2023-06-01");
            }
            else
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (p.UseGoogleOAuth && !string.IsNullOrWhiteSpace(p.GoogleProjectId))
                    req.Headers.Add("x-goog-user-project", p.GoogleProjectId);
            }
        }
        using var resp = await QuotaHttp.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return list;
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (root?["data"] is JsonArray data)
        {
            foreach (var item in data)
            {
                var id = item?["id"]?.ToString()?.Trim();
                if (string.IsNullOrEmpty(id)) continue;
                if (id.StartsWith("models/", StringComparison.OrdinalIgnoreCase))
                    id = id["models/".Length..];
                if (chatOnly && !IsChatModel(id)) continue;
                list.Add(id);
            }
        }
        return list.Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<int> SyncModelsAsync(ProviderProfile p, CancellationToken ct)
    {
        if (p == null || !p.Configured) return 0;
        var fetched = await FetchModelsAsync(p, ct, chatOnly: true);
        if (fetched.Count == 0) return 0;
        p.Models ??= new();
        p.Models.RemoveAll(m => !string.Equals(m, p.Model, StringComparison.OrdinalIgnoreCase) && !IsChatModel(m));
        int added = 0;
        foreach (var id in fetched)
        {
            if (!p.Models.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                p.Models.Add(id);
                added++;
            }
        }
        p.NormalizeModels();
        p.ModelsSyncedUtc = DateTime.UtcNow;
        p.ModelsSyncVer = 2;
        return added;
    }
}

public class LlmCallOptions
{
    public string ModelOverride { get; set; } = "";
    public string Effort { get; set; } = "";
    public double? Temperature { get; set; }
    public double? TopP { get; set; }
    public int? MaxOutputTokens { get; set; }
    public int? ContextWindowOverride { get; set; }
    public int? ThinkingBudget { get; set; }
    public List<string> StopSequences { get; set; }
    public bool EnableStreaming { get; set; }
    public Action<string> OnStreamDelta { get; set; }
    public string ProjectName { get; set; } = "";
}

public class LlmResponse
{
    public string Text { get; set; } = "";
    public List<ToolCall> Calls { get; set; } = new();
    public string StopReason { get; set; } = "";
    public UsageInfo Usage { get; set; }
}

public interface ILlmClient
{
    Task<LlmResponse> CompleteAsync(string system, List<ChatMsg> history, List<ToolDef> tools, CancellationToken ct, string effort = "", LlmCallOptions options = null);
}

public static class LlmExecutor
{
    static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new();

    public static SemaphoreSlim GateFor(ProviderProfile p)
    {
        int max = Math.Clamp(p?.MaxConcurrentRequests ?? 4, 1, 32);
        var key = $"{p?.Id ?? p?.Name}:{max}";
        return Gates.GetOrAdd(key, _ => new SemaphoreSlim(max, max));
    }

    public static void ApplyCustomHeaders(HttpRequestMessage req, ProviderProfile p)
    {
        if (p?.CustomHeaders == null) return;
        foreach (var kv in p.CustomHeaders)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            try { req.Headers.TryAddWithoutValidation(kv.Key.Trim(), kv.Value ?? ""); } catch { }
        }
    }

    public static bool IsTransientStatus(HttpStatusCode code) =>
        code == HttpStatusCode.TooManyRequests ||
        code == HttpStatusCode.BadGateway ||
        code == HttpStatusCode.ServiceUnavailable ||
        code == HttpStatusCode.GatewayTimeout ||
        (int)code == 529;
}

public enum ProviderKind { OpenAiCompatible, Anthropic }

public class ProviderProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public ProviderKind Kind { get; set; } = ProviderKind.OpenAiCompatible;
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string ApiKey { get; set; } = "";   // stored DPAPI-encrypted on disk
    public bool NeedsKey { get; set; } = true;
    public List<string> Models { get; set; } = new();
    public Dictionary<string, string> CustomHeaders { get; set; } = new();
    public int TimeoutSeconds { get; set; } = 120;
    public int RetryAttempts { get; set; } = 2;
    public int MaxConcurrentRequests { get; set; } = 4;
    public bool EnableStreaming { get; set; } = true;
    public string FallbackProvider { get; set; } = "";
    public string FallbackModel { get; set; } = "";

    // Optional Google Account OAuth 2.0 credentials (encrypted on disk via Storage)
    public bool UseGoogleOAuth { get; set; }
    public string GoogleEmail { get; set; } = "";
    public string GoogleClientId { get; set; } = "";
    public string GoogleClientSecret { get; set; } = "";
    public string GoogleRefreshToken { get; set; } = "";
    public string GoogleAccessToken { get; set; } = "";
    public DateTime GoogleTokenExpiryUtc { get; set; }
    public string GoogleProjectId { get; set; } = "";

    public bool IsGoogle => (BaseUrl ?? "").Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase);
    public bool IsLocal => !NeedsKey || ModelLimits.IsLoopbackUrl(BaseUrl);
    public bool IsOllama => (Name ?? "").Contains("Ollama", StringComparison.OrdinalIgnoreCase) || (BaseUrl ?? "").Contains(":11434", StringComparison.OrdinalIgnoreCase);
    public bool HasGoogleAuth => UseGoogleOAuth && (!string.IsNullOrWhiteSpace(GoogleRefreshToken) || !string.IsNullOrWhiteSpace(GoogleAccessToken));
    public bool Configured => HasGoogleAuth || (!NeedsKey ? (!IsOllama || ModelLimits.IsOllamaInstalled()) : !string.IsNullOrWhiteSpace(ApiKey));
    public DateTime ModelsSyncedUtc { get; set; }
    public int ModelsSyncVer { get; set; }

    public void NormalizeModels()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N")[..8];
        Models ??= new();
        CustomHeaders ??= new();
        if (TimeoutSeconds <= 0) TimeoutSeconds = 120;
        if (RetryAttempts < 0) RetryAttempts = 0;
        if (MaxConcurrentRequests <= 0) MaxConcurrentRequests = 4;
        if (!string.IsNullOrWhiteSpace(Model) && !Models.Contains(Model)) Models.Insert(0, Model);
        Models = Models.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).Distinct().ToList();
    }

    public ProviderProfile Clone()
    {
        var c = (ProviderProfile)MemberwiseClone();
        c.Models = new List<string>(Models ?? new());
        c.CustomHeaders = new Dictionary<string, string>(CustomHeaders ?? new());
        return c;
    }
    public override string ToString() => Name;
}

public static class ProviderPresets
{
    static ProviderProfile P(string name, ProviderKind kind, string url, bool needsKey, params string[] models) =>
        new() { Name = name, Kind = kind, BaseUrl = url, Model = models.Length > 0 ? models[0] : "", NeedsKey = needsKey, Models = models.ToList() };

    public static List<ProviderProfile> Defaults() => new()
    {
        P("Google Gemini", ProviderKind.OpenAiCompatible, "https://generativelanguage.googleapis.com/v1beta/openai", true,
            "gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.5-flash-lite"),
        P("Anthropic (Claude)", ProviderKind.Anthropic, "https://api.anthropic.com", true,
            "claude-sonnet-5-5", "claude-opus-5-5", "claude-haiku-5-5"),
        P("OpenAI", ProviderKind.OpenAiCompatible, "https://api.openai.com/v1", true,
            "gpt-4.1", "gpt-4.1-mini", "o4-mini"),
        P("OpenRouter", ProviderKind.OpenAiCompatible, "https://openrouter.ai/api/v1", true,
            "anthropic/claude-sonnet-4.5", "openai/gpt-4.1", "google/gemini-2.5-pro"),
        P("Groq", ProviderKind.OpenAiCompatible, "https://api.groq.com/openai/v1", true,
            "llama-3.3-70b-versatile", "openai/gpt-oss-120b"),
        P("DeepSeek", ProviderKind.OpenAiCompatible, "https://api.deepseek.com", true,
            "deepseek-chat", "deepseek-reasoner"),
        P("Ollama (local)", ProviderKind.OpenAiCompatible, "http://localhost:11434/v1", false),
        P("LM Studio (local)", ProviderKind.OpenAiCompatible, "http://localhost:1234/v1", false,
            "local-model"),
    };

    public static List<ProviderProfile> LocalPresets() => new()
    {
        P("Ollama (local)", ProviderKind.OpenAiCompatible, "http://localhost:11434/v1", false),
        P("LM Studio (local)", ProviderKind.OpenAiCompatible, "http://localhost:1234/v1", false, "local-model"),
        P("llama.cpp (local)", ProviderKind.OpenAiCompatible, "http://localhost:8080/v1", false, "local-model"),
        P("vLLM (local)", ProviderKind.OpenAiCompatible, "http://localhost:8000/v1", false, "local-model"),
        P("Jan (local)", ProviderKind.OpenAiCompatible, "http://localhost:1337/v1", false, "local-model"),
        P("KoboldCpp (local)", ProviderKind.OpenAiCompatible, "http://localhost:5001/v1", false, "local-model"),
        P("Text Gen WebUI (local)", ProviderKind.OpenAiCompatible, "http://localhost:5000/v1", false, "local-model"),
        P("LocalAI (local)", ProviderKind.OpenAiCompatible, "http://localhost:8080/v1", false, "gpt-4"),
        P("Docker Model Runner (local)", ProviderKind.OpenAiCompatible, "http://localhost:12434/engines/llama.cpp/v1", false, "ai/smollm2"),
        P("Foundry Local (local)", ProviderKind.OpenAiCompatible, "http://localhost:5273/v1", false, "qwen2.5-coder"),
    };
}
