using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;

namespace AgentCode.Llm;

public class AnthropicClient : ILlmClient
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly ProviderProfile _p;
    public AnthropicClient(ProviderProfile p) => _p = p;

    public async Task<LlmResponse> CompleteAsync(string system, List<ChatMsg> history, List<ToolDef> tools, CancellationToken ct, string effort = "", LlmCallOptions options = null)
    {
        var model = !string.IsNullOrWhiteSpace(options?.ModelOverride) ? options.ModelOverride : _p.Model;
        var msgs = new JsonArray();
        JsonArray pendingResults = null;

        void Flush()
        {
            if (pendingResults != null)
            {
                msgs.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
                pendingResults = null;
            }
        }

        foreach (var m in history)
        {
            if (m.Role == "tool")
            {
                pendingResults ??= new JsonArray();
                var tr = new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = m.ToolCallId,
                    ["content"] = m.Text
                };
                if (m.IsError) tr["is_error"] = true;
                pendingResults.Add(tr);
                continue;
            }
            Flush();
            if (m.Role == "user")
            {
                var imgs = m.Attachments?.Where(a => a.IsImage && !string.IsNullOrEmpty(a.Base64Data)).ToList();
                var fullTxt = AttachmentHelper.BuildUserContentText(m);
                if (imgs is { Count: > 0 })
                {
                    var parts = new JsonArray();
                    foreach (var img in imgs)
                        parts.Add(new JsonObject
                        {
                            ["type"] = "image",
                            ["source"] = new JsonObject
                            {
                                ["type"] = "base64",
                                ["media_type"] = img.MimeType,
                                ["data"] = img.Base64Data
                            }
                        });
                    parts.Add(new JsonObject { ["type"] = "text", ["text"] = fullTxt });
                    msgs.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
                }
                else
                {
                    msgs.Add(new JsonObject { ["role"] = "user", ["content"] = fullTxt });
                }
            }
            else
            {
                var blocks = new JsonArray();
                if (!string.IsNullOrEmpty(m.Text))
                    blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
                foreach (var c in m.Calls)
                {
                    JsonNode input;
                    try { input = JsonNode.Parse(c.ArgsJson) ?? new JsonObject(); } catch { input = new JsonObject(); }
                    blocks.Add(new JsonObject { ["type"] = "tool_use", ["id"] = c.Id, ["name"] = c.Name, ["input"] = input });
                }
                if (blocks.Count == 0) blocks.Add(new JsonObject { ["type"] = "text", ["text"] = "(no content)" });
                msgs.Add(new JsonObject { ["role"] = "assistant", ["content"] = blocks });
            }
        }
        Flush();

        var eff = ModelLimits.EffectiveEffort(_p, model, !string.IsNullOrEmpty(options?.Effort) ? options.Effort : effort);
        int budget = options?.ThinkingBudget ?? eff switch { "medium" => 4096, "high" => 10240, "max" => 24576, _ => 0 };
        if (!ModelLimits.SupportsThinkingBudget(_p, model)) budget = 0;

        int maxOut = options?.MaxOutputTokens ?? 8192;
        int maxTokens = budget > 0 ? Math.Max(maxOut, budget + 4096) : maxOut;

        var body = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = maxTokens,
            ["system"] = system,
            ["messages"] = msgs
        };
        if (budget > 0)
            body["thinking"] = new JsonObject { ["type"] = "enabled", ["budget_tokens"] = budget };
        else if (options?.Temperature != null && ModelLimits.SupportsTemperature(_p, model))
            body["temperature"] = options.Temperature.Value;

        if (budget == 0 && options?.TopP != null && ModelLimits.SupportsTopP(_p, model))
            body["top_p"] = options.TopP.Value;

        if (options?.StopSequences is { Count: > 0 } stops && ModelLimits.SupportsStopSequences(_p, model))
        {
            var sa = new JsonArray();
            foreach (var s in stops.Where(x => !string.IsNullOrEmpty(x))) sa.Add(s);
            if (sa.Count > 0) body["stop_sequences"] = sa;
        }

        if (tools.Count > 0)
        {
            var ta = new JsonArray();
            foreach (var t in tools)
                ta.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = t.Schema() });
            body["tools"] = ta;
        }

        bool streaming = (options?.EnableStreaming ?? _p.EnableStreaming) && options?.OnStreamDelta != null;
        if (streaming) body["stream"] = true;

        var url = _p.BaseUrl.TrimEnd('/') + "/v1/messages";
        var bodyStr = body.ToJsonString();
        var gate = LlmExecutor.GateFor(_p);
        await gate.WaitAsync(ct);

        var sw = Stopwatch.StartNew();
        string redactedHeaders = "";
        string rawResp = "";
        int statusCode = 0;
        try
        {
            int attempts = Math.Clamp(_p.RetryAttempts, 0, 5) + 1;
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_p.TimeoutSeconds, 10, 900)));

                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(bodyStr, Encoding.UTF8, "application/json")
                };
                req.Headers.Add("x-api-key", _p.ApiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                LlmExecutor.ApplyCustomHeaders(req, _p);
                redactedHeaders = UsageLedger.RedactHeaders(req.Headers);

                HttpResponseMessage resp = null;
                try
                {
                    resp = await Http.SendAsync(req, streaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
                    statusCode = (int)resp.StatusCode;

                    if (!resp.IsSuccessStatusCode)
                    {
                        rawResp = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                        if (attempt < attempts && LlmExecutor.IsTransientStatus(resp.StatusCode))
                        {
                            resp.Dispose();
                            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), ct);
                            continue;
                        }
                        throw new Exception($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {(rawResp.Length > 1200 ? rawResp[..1200] : rawResp)}");
                    }

                    LlmResponse result;
                    var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                    if (streaming && mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        (result, rawResp) = await ReadSseAsync(resp, options.OnStreamDelta, timeoutCts.Token);
                    }
                    else
                    {
                        rawResp = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                        result = ParseNonStream(resp, rawResp);
                    }

                    sw.Stop();
                    UsageLedger.Record(new RequestRecord
                    {
                        Provider = _p.Name, Model = model, Project = options?.ProjectName ?? "",
                        InputTokens = result.Usage?.InputTokens ?? 0,
                        OutputTokens = result.Usage?.OutputTokens ?? 0,
                        CachedTokens = result.Usage?.CachedTokens ?? 0,
                        LatencyMs = sw.ElapsedMilliseconds, Success = true
                    }, new RequestInspectEntry
                    {
                        Provider = _p.Name, Model = model, Url = url, StatusCode = statusCode,
                        LatencyMs = sw.ElapsedMilliseconds,
                        InputTokens = result.Usage?.InputTokens ?? 0,
                        OutputTokens = result.Usage?.OutputTokens ?? 0,
                        RequestHeaders = redactedHeaders, RequestJson = bodyStr, ResponseJson = rawResp,
                        SystemPrompt = system
                    });
                    return result;
                }
                catch (Exception ex) when (attempt < attempts && ex is HttpRequestException && !ct.IsCancellationRequested)
                {
                    resp?.Dispose();
                    await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), ct);
                }
                finally
                {
                    resp?.Dispose();
                }
            }
            throw new Exception("Request failed after retries.");
        }
        catch (Exception ex)
        {
            sw.Stop();
            UsageLedger.Record(new RequestRecord
            {
                Provider = _p.Name, Model = model, Project = options?.ProjectName ?? "",
                LatencyMs = sw.ElapsedMilliseconds, Success = false, Error = ex.Message
            }, new RequestInspectEntry
            {
                Provider = _p.Name, Model = model, Url = url, StatusCode = statusCode,
                LatencyMs = sw.ElapsedMilliseconds, RequestHeaders = redactedHeaders,
                RequestJson = bodyStr, ResponseJson = rawResp, SystemPrompt = system, Error = ex.Message
            });
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    static LlmResponse ParseNonStream(HttpResponseMessage resp, string text)
    {
        var root = JsonNode.Parse(text);
        var result = new LlmResponse { StopReason = root?["stop_reason"]?.ToString() ?? "" };
        var u = root?["usage"];
        result.Usage = BuildUsage(resp, u);
        var sb = new StringBuilder();
        var thinkSb = new StringBuilder();
        if (root?["content"] is JsonArray content)
            foreach (var b in content)
            {
                var type = b?["type"]?.ToString();
                if (type == "thinking") thinkSb.Append(b["thinking"]?.ToString());
                else if (type == "text") sb.Append(b["text"]?.ToString());
                else if (type == "tool_use")
                    result.Calls.Add(new ToolCall
                    {
                        Id = b["id"]?.ToString() ?? "",
                        Name = b["name"]?.ToString() ?? "",
                        ArgsJson = b["input"]?.ToJsonString() ?? "{}"
                    });
            }
        result.Text = thinkSb.Length > 0 ? $"<think>{thinkSb}</think>\n\n{sb}" : sb.ToString();
        return result;
    }

    static async Task<(LlmResponse, string)> ReadSseAsync(HttpResponseMessage resp, Action<string> onDelta, CancellationToken ct)
    {
        var result = new LlmResponse();
        var u = new UsageInfo();
        var textSb = new StringBuilder();
        var thinkSb = new StringBuilder();
        var rawSb = new StringBuilder();
        var blocks = new Dictionary<int, (string type, ToolCall call, StringBuilder args)>();

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        string line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
        {
            ct.ThrowIfCancellationRequested();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var jsonStr = line[5..].Trim();
            if (jsonStr.Length == 0 || jsonStr == "[DONE]") continue;
            rawSb.AppendLine(jsonStr);
            JsonNode ev;
            try { ev = JsonNode.Parse(jsonStr); } catch { continue; }
            var type = ev?["type"]?.ToString();
            switch (type)
            {
                case "message_start":
                    var mu = ev?["message"]?["usage"];
                    if (mu != null)
                    {
                        u.InputTokens = (int?)mu["input_tokens"] ?? 0;
                        u.CachedTokens = ((int?)mu["cache_read_input_tokens"] ?? 0) + ((int?)mu["cache_creation_input_tokens"] ?? 0);
                    }
                    break;
                case "content_block_start":
                    int idx = (int?)ev?["index"] ?? 0;
                    var cb = ev?["content_block"];
                    var bt = cb?["type"]?.ToString() ?? "";
                    if (bt == "tool_use")
                    {
                        var tc = new ToolCall { Id = cb["id"]?.ToString() ?? "", Name = cb["name"]?.ToString() ?? "" };
                        blocks[idx] = (bt, tc, new StringBuilder());
                    }
                    else
                    {
                        blocks[idx] = (bt, null, null);
                    }
                    break;
                case "content_block_delta":
                    int didx = (int?)ev?["index"] ?? 0;
                    var delta = ev?["delta"];
                    var dt = delta?["type"]?.ToString();
                    if (dt == "text_delta")
                    {
                        var d = delta["text"]?.ToString() ?? "";
                        textSb.Append(d);
                        if (d.Length > 0) onDelta(d);
                    }
                    else if (dt == "thinking_delta")
                    {
                        thinkSb.Append(delta["thinking"]?.ToString() ?? "");
                    }
                    else if (dt == "input_json_delta" && blocks.TryGetValue(didx, out var blk) && blk.args != null)
                    {
                        blk.args.Append(delta["partial_json"]?.ToString() ?? "");
                    }
                    break;
                case "message_delta":
                    result.StopReason = ev?["delta"]?["stop_reason"]?.ToString() ?? result.StopReason;
                    if (ev?["usage"]?["output_tokens"] != null)
                        u.OutputTokens = (int?)ev["usage"]["output_tokens"] ?? u.OutputTokens;
                    break;
            }
        }

        foreach (var kv in blocks.OrderBy(k => k.Key))
        {
            if (kv.Value.call != null)
            {
                var args = kv.Value.args?.ToString();
                kv.Value.call.ArgsJson = string.IsNullOrWhiteSpace(args) ? "{}" : args;
                result.Calls.Add(kv.Value.call);
            }
        }
        FillRateLimits(resp, u);
        result.Usage = u;
        result.Text = thinkSb.Length > 0 ? $"<think>{thinkSb}</think>\n\n{textSb}" : textSb.ToString();
        return (result, rawSb.ToString());
    }

    static UsageInfo BuildUsage(HttpResponseMessage resp, JsonNode u)
    {
        var info = new UsageInfo
        {
            InputTokens = (int?)u?["input_tokens"] ?? 0,
            OutputTokens = (int?)u?["output_tokens"] ?? 0,
            CachedTokens = ((int?)u?["cache_read_input_tokens"] ?? 0) + ((int?)u?["cache_creation_input_tokens"] ?? 0),
        };
        FillRateLimits(resp, info);
        return info;
    }

    static void FillRateLimits(HttpResponseMessage resp, UsageInfo info)
    {
        info.RateLimitRequestsLimit = ModelLimits.HeaderInt(resp.Headers, "anthropic-ratelimit-requests-limit");
        info.RateLimitRequestsRemaining = ModelLimits.HeaderInt(resp.Headers, "anthropic-ratelimit-requests-remaining");
        info.RateLimitRequestsReset = ModelLimits.HeaderStr(resp.Headers, "anthropic-ratelimit-requests-reset");
        info.RateLimitTokensLimit = ModelLimits.HeaderInt(resp.Headers, "anthropic-ratelimit-tokens-limit");
        info.RateLimitTokensRemaining = ModelLimits.HeaderInt(resp.Headers, "anthropic-ratelimit-tokens-remaining");
        info.RateLimitTokensReset = ModelLimits.HeaderStr(resp.Headers, "anthropic-ratelimit-tokens-reset");
    }
}
