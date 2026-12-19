using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using AgentCode.Llm;

namespace AgentCode;

public class McpConnection : IDisposable
{
    readonly McpServerConfig _cfg;
    Process _proc;
    int _nextId = 1;
    readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> _pending = new();
    readonly SemaphoreSlim _writeLock = new(1, 1);

    public List<ToolDef> Tools { get; } = new();
    public bool IsConnected => _proc is { HasExited: false } && _cfg.Status == "Connected";

    public McpConnection(McpServerConfig cfg) => _cfg = cfg;

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_cfg.Command))
        {
            _cfg.Status = "No command configured";
            return;
        }
        try
        {
            var psi = new ProcessStartInfo(_cfg.Command, _cfg.Args ?? "")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (_cfg.Env != null)
                foreach (var kv in _cfg.Env)
                    if (!string.IsNullOrWhiteSpace(kv.Key)) psi.Environment[kv.Key] = kv.Value ?? "";

            _proc = new Process { StartInfo = psi };
            _proc.Start();
            _ = ReadLoopAsync();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            await RequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = "2024-11-05",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "CinderCode", ["version"] = "1.0.0" }
            }, timeout.Token);

            await NotifyAsync("notifications/initialized", new JsonObject());

            var toolsRes = await RequestAsync("tools/list", new JsonObject(), timeout.Token);
            Tools.Clear();
            if (toolsRes?["tools"] is JsonArray arr)
            {
                foreach (var t in arr)
                {
                    var tname = t?["name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(tname)) continue;
                    var desc = t?["description"]?.ToString() ?? "";
                    var schema = t?["inputSchema"]?.ToJsonString() ?? """{"type":"object","properties":{}}""";
                    Tools.Add(new ToolDef
                    {
                        Name = $"mcp__{Sanitize(_cfg.Name)}__{tname}",
                        Description = $"[MCP: {_cfg.Name}] {desc}",
                        SchemaJson = schema
                    });
                }
            }
            _cfg.ToolCount = Tools.Count;
            _cfg.Status = "Connected";
        }
        catch (Exception ex)
        {
            _cfg.Status = "Error: " + ex.Message;
            _cfg.ToolCount = 0;
        }
    }

    async Task ReadLoopAsync()
    {
        try
        {
            while (_proc is { HasExited: false })
            {
                var line = await _proc.StandardOutput.ReadLineAsync();
                if (line == null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonNode node;
                try { node = JsonNode.Parse(line); } catch { continue; }
                if (node?["id"] != null && int.TryParse(node["id"]!.ToString(), out int id) && _pending.TryRemove(id, out var tcs))
                {
                    if (node["error"] != null)
                        tcs.TrySetException(new Exception(node["error"]!["message"]?.ToString() ?? node["error"]!.ToJsonString()));
                    else
                        tcs.TrySetResult(node["result"]);
                }
            }
        }
        catch { }
    }

    async Task<JsonNode> RequestAsync(string method, JsonNode paramsNode, CancellationToken ct)
    {
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var msg = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = paramsNode
        };
        await _writeLock.WaitAsync(ct);
        try
        {
            await _proc.StandardInput.WriteLineAsync(msg.ToJsonString());
            await _proc.StandardInput.FlushAsync();
        }
        finally { _writeLock.Release(); }

        using (ct.Register(() => tcs.TrySetCanceled()))
            return await tcs.Task;
    }

    async Task NotifyAsync(string method, JsonNode paramsNode)
    {
        var msg = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = paramsNode };
        await _writeLock.WaitAsync();
        try
        {
            await _proc.StandardInput.WriteLineAsync(msg.ToJsonString());
            await _proc.StandardInput.FlushAsync();
        }
        finally { _writeLock.Release(); }
    }

    public async Task<string> CallToolAsync(string rawToolName, string argsJson, CancellationToken ct)
    {
        JsonNode args;
        try { args = JsonNode.Parse(argsJson) ?? new JsonObject(); } catch { args = new JsonObject(); }
        var res = await RequestAsync("tools/call", new JsonObject
        {
            ["name"] = rawToolName,
            ["arguments"] = args
        }, ct);

        if (res?["content"] is JsonArray arr)
        {
            var sb = new StringBuilder();
            foreach (var item in arr)
            {
                if (item?["text"] != null) sb.AppendLine(item["text"]!.ToString());
                else sb.AppendLine(item?.ToJsonString());
            }
            return sb.ToString().Trim();
        }
        return res?.ToJsonString() ?? "(empty)";
    }

    public static string Sanitize(string s) =>
        new string((s ?? "srv").Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).ToLowerInvariant();

    public void Dispose()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        _proc?.Dispose();
    }
}

public static class McpManager
{
    static readonly ConcurrentDictionary<string, McpConnection> Active = new();

    public static List<McpServerConfig> AllConfiguredServers(AppSettings settings, string workspace = "")
    {
        var list = new List<McpServerConfig>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in settings?.McpServers ?? new())
        {
            list.Add(s);
            seenIds.Add(s.Id);
            seenNames.Add(McpConnection.Sanitize(s.Name));
        }
        foreach (var s in Addons.AddonManager.LoadCatalog(settings, workspace).McpServers)
        {
            if (seenIds.Contains(s.Id) || seenNames.Contains(McpConnection.Sanitize(s.Name))) continue;
            list.Add(s);
            seenIds.Add(s.Id);
            seenNames.Add(McpConnection.Sanitize(s.Name));
        }
        return list;
    }

    public static async Task SyncServersAsync(AppSettings settings, CancellationToken ct = default)
    {
        var all = AllConfiguredServers(settings);
        var enabled = all.Where(s => s.Enabled).ToList();
        var enabledIds = enabled.Select(s => s.Id).ToHashSet();

        foreach (var kv in Active.ToList())
        {
            if (!enabledIds.Contains(kv.Key) && Active.TryRemove(kv.Key, out var old))
                old.Dispose();
        }

        foreach (var srv in all)
            if (!srv.Enabled) { srv.Status = "Disabled"; srv.ToolCount = 0; }

        await Task.WhenAll(enabled.Select(async srv =>
        {
            if (Active.TryGetValue(srv.Id, out var existing) && existing.IsConnected) return;
            if (Active.TryRemove(srv.Id, out var stale)) stale.Dispose();
            var conn = new McpConnection(srv);
            Active[srv.Id] = conn;
            await conn.ConnectAsync(ct);
        }));
    }

    public static List<ToolDef> GetTools(AppSettings settings)
    {
        var list = new List<ToolDef>();
        foreach (var srv in AllConfiguredServers(settings))
            if (srv.Enabled && Active.TryGetValue(srv.Id, out var conn) && conn.IsConnected)
                list.AddRange(conn.Tools);
        return list;
    }

    public static (McpServerConfig cfg, McpConnection conn, string rawToolName)? ResolveTool(AppSettings settings, string fullToolName)
    {
        foreach (var srv in AllConfiguredServers(settings))
        {
            var prefix = $"mcp__{McpConnection.Sanitize(srv.Name)}__";
            if (fullToolName.StartsWith(prefix, StringComparison.Ordinal) && Active.TryGetValue(srv.Id, out var conn))
                return (srv, conn, fullToolName[prefix.Length..]);
        }
        return null;
    }

    public static void DisposeAll()
    {
        foreach (var kv in Active) kv.Value.Dispose();
        Active.Clear();
    }
}
