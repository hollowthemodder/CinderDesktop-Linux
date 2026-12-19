using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentCode;

public class RequestRecord
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public string Project { get; set; } = "";
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int CachedTokens { get; set; }
    public long LatencyMs { get; set; }
    public bool Success { get; set; }
    public string Error { get; set; } = "";
    public double EstimatedCostUsd { get; set; }
    public double? ProviderReportedCostUsd { get; set; }
}

public class RequestInspectEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public string Url { get; set; } = "";
    public int StatusCode { get; set; }
    public long LatencyMs { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public string RequestHeaders { get; set; } = "";
    public string RequestJson { get; set; } = "";
    public string ResponseJson { get; set; } = "";
    public string SystemPrompt { get; set; } = "";
    public string Error { get; set; } = "";
}

public static class UsageLedger
{
    static readonly object LockObj = new();
    static readonly string LedgerPath = Path.Combine(Storage.Dir, "usage_stats.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static List<RequestRecord> Records { get; private set; } = Load();
    public static List<RequestInspectEntry> InspectorEntries { get; } = new();
    public static List<string> AgentLogs { get; } = new();
    public static event Action Updated;

    static List<RequestRecord> Load()
    {
        try
        {
            if (File.Exists(LedgerPath))
                return JsonSerializer.Deserialize<List<RequestRecord>>(File.ReadAllText(LedgerPath)) ?? new();
        }
        catch { }
        return new();
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            if (Records.Count > 2000) Records = Records.Skip(Records.Count - 2000).ToList();
            File.WriteAllText(LedgerPath, JsonSerializer.Serialize(Records, Opts));
        }
        catch { }
    }

    public static void LogAgent(string msg)
    {
        lock (LockObj)
        {
            AgentLogs.Add($"[{DateTime.Now:HH:mm:ss}] {RedactSecrets(msg)}");
            if (AgentLogs.Count > 400) AgentLogs.RemoveAt(0);
        }
    }

    public static void Record(RequestRecord rec, RequestInspectEntry inspect)
    {
        rec.Error = RedactSecrets(rec.Error ?? "");
        rec.EstimatedCostUsd = EstimateCostUsd(rec.Model, rec.InputTokens, rec.OutputTokens, rec.CachedTokens);
        static string CapInspect(string s, int max = 32_000) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max] + "\n… [truncated in inspector]");

        if (inspect != null)
        {
            inspect.RequestHeaders = RedactSecrets(inspect.RequestHeaders ?? "");
            inspect.RequestJson = CapInspect(RedactSecrets(inspect.RequestJson ?? ""));
            inspect.ResponseJson = CapInspect(RedactSecrets(inspect.ResponseJson ?? ""));
            inspect.SystemPrompt = CapInspect(inspect.SystemPrompt ?? "", 16_000);
            inspect.Error = RedactSecrets(inspect.Error ?? "");
        }

        lock (LockObj)
        {
            Records.Add(rec);
            if (inspect != null)
            {
                InspectorEntries.Insert(0, inspect);
                if (InspectorEntries.Count > 40) InspectorEntries.RemoveAt(InspectorEntries.Count - 1);
            }
            Save();
        }
        Updated?.Invoke();
    }

    public static void ClearAll()
    {
        lock (LockObj)
        {
            Records.Clear();
            InspectorEntries.Clear();
            AgentLogs.Clear();
            Save();
        }
        Updated?.Invoke();
    }

    public static string RedactHeaders(HttpRequestHeaders headers)
    {
        if (headers == null) return "";
        var lines = new List<string>();
        foreach (var h in headers)
        {
            bool sensitive = h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                || h.Key.Equals("x-api-key", StringComparison.OrdinalIgnoreCase)
                || h.Key.Contains("key", StringComparison.OrdinalIgnoreCase)
                || h.Key.Contains("token", StringComparison.OrdinalIgnoreCase)
                || h.Key.Contains("secret", StringComparison.OrdinalIgnoreCase);
            lines.Add($"{h.Key}: {(sensitive ? "[REDACTED]" : string.Join(", ", h.Value))}");
        }
        return string.Join("\n", lines);
    }

    public static string RedactSecrets(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, @"(Bearer\s+)[A-Za-z0-9._\-]+", "$1[REDACTED]", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(sk-[A-Za-z0-9_\-]{12,}|AIza[A-Za-z0-9_\-]{16,}|gsk_[A-Za-z0-9_\-]{12,}|ya29\.[A-Za-z0-9._\-]{16,})\b", "[REDACTED]");
        return s;
    }

    /// <summary>Per-1M-token approximate rates (USD). Clearly marked as Estimated in UI.</summary>
    public static double EstimateCostUsd(string model, int inputTokens, int outputTokens, int cachedTokens)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.Contains("local") || m.Contains("llama") && !m.Contains("groq") || m.Contains("qwen") && !m.Contains("openrouter"))
            return 0;

        (double inPerM, double outPerM) = m switch
        {
            _ when m.Contains("opus") => (15.0, 75.0),
            _ when m.Contains("sonnet") => (3.0, 15.0),
            _ when m.Contains("haiku") => (0.80, 4.0),
            _ when m.Contains("gemini-2.5-pro") || m.Contains("gemini-4") => (1.25, 10.0),
            _ when m.Contains("gemini-2.5-flash-lite") => (0.10, 0.40),
            _ when m.Contains("gemini") => (0.30, 2.50),
            _ when m.Contains("gpt-4.1-mini") || m.Contains("o4-mini") => (0.40, 1.60),
            _ when m.Contains("gpt-4.1") || m.Contains("gpt-4o") => (2.0, 8.0),
            _ when m.Contains("deepseek-reasoner") => (0.55, 2.19),
            _ when m.Contains("deepseek") => (0.27, 1.10),
            _ => (1.0, 3.0)
        };

        int uncachedIn = Math.Max(0, inputTokens - cachedTokens);
        return (uncachedIn * inPerM + cachedTokens * (inPerM * 0.1) + outputTokens * outPerM) / 1_000_000.0;
    }

    public static string ExportDebugBundle(AppSettings s)
    {
        lock (LockObj)
        {
            var bundle = new
            {
                ExportedAt = DateTime.UtcNow,
                ActiveProvider = s?.ActiveProvider,
                ActiveModel = s?.Active().Model,
                RecentRequests = InspectorEntries.Take(25).ToList(),
                AgentLogs = AgentLogs.TakeLast(100).ToList(),
            };
            return RedactSecrets(JsonSerializer.Serialize(bundle, Opts));
        }
    }
}
