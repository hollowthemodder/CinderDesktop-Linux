using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentCode.Llm;

/// <summary>Works with OpenAI, Gemini (OpenAI-compat endpoint), OpenRouter, Groq, DeepSeek, Ollama, LM Studio...</summary>
public class OpenAiCompatibleClient : ILlmClient
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly Regex ThinkStripRegex = new(@"<(?:think|thinking|thought|reasoning)>[\s\S]*?(?:</(?:think|thinking|thought|reasoning)>|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    readonly ProviderProfile _p;
    public OpenAiCompatibleClient(ProviderProfile p) => _p = p;

    internal static string StripThinkingForHistory(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return ThinkStripRegex.Replace(text, "").Trim();
    }

    public async Task<LlmResponse> CompleteAsync(string system, List<ChatMsg> history, List<ToolDef> tools, CancellationToken ct, string effort = "", LlmCallOptions options = null)
    {
        var model = !string.IsNullOrWhiteSpace(options?.ModelOverride) ? options.ModelOverride : _p.Model;
        if (_p.IsOllama)
        {
            var ollamaRes = await CompleteOllamaNativeAsync(model, system, history, tools, ct, options);
            if (ollamaRes != null) return ollamaRes;
        }
        var msgs = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var m in history)
        {
            if (m.Role == "user")
            {
                var imgs = m.Attachments?.Where(a => a.IsImage && !string.IsNullOrEmpty(a.Base64Data)).ToList();
                var fullTxt = AttachmentHelper.BuildUserContentText(m);
                if (imgs is { Count: > 0 })
                {
                    var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = fullTxt } };
                    foreach (var img in imgs)
                        parts.Add(new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = $"data:{img.MimeType};base64,{img.Base64Data}" }
                        });
                    msgs.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
                }
                else
                {
                    msgs.Add(new JsonObject { ["role"] = "user", ["content"] = fullTxt });
                }
            }
            else if (m.Role == "tool")
                msgs.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Text });
            else
            {
                var o = new JsonObject { ["role"] = "assistant" };
                var cleanAsst = StripThinkingForHistory(m.Text);
                o["content"] = string.IsNullOrEmpty(cleanAsst) ? (m.Calls.Count > 0 ? null : "(continued)") : cleanAsst;
                if (m.Calls.Count > 0)
                {
                    var arr = new JsonArray();
                    foreach (var c in m.Calls)
                        arr.Add(new JsonObject
                        {
                            ["id"] = c.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.ArgsJson }
                        });
                    o["tool_calls"] = arr;
                }
                msgs.Add(o);
            }
        }

        var body = new JsonObject { ["model"] = model, ["messages"] = msgs };
        var eff = ModelLimits.EffectiveEffort(_p, model, !string.IsNullOrEmpty(options?.Effort) ? options.Effort : effort);
        if (!string.IsNullOrEmpty(eff))
            body["reasoning_effort"] = eff == "max" ? "high" : eff;

        if (options?.Temperature != null && ModelLimits.SupportsTemperature(_p, model))
            body["temperature"] = options.Temperature.Value;
        if (options?.TopP != null && ModelLimits.SupportsTopP(_p, model))
            body["top_p"] = options.TopP.Value;
        if (options?.MaxOutputTokens != null)
            body["max_tokens"] = options.MaxOutputTokens.Value;
        if (options?.StopSequences is { Count: > 0 } stops && ModelLimits.SupportsStopSequences(_p, model))
        {
            var sa = new JsonArray();
            foreach (var s in stops.Where(x => !string.IsNullOrEmpty(x))) sa.Add(s);
            if (sa.Count > 0) body["stop"] = sa;
        }

        if (tools.Count > 0)
        {
            var ta = new JsonArray();
            foreach (var t in tools)
                ta.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Schema() }
                });
            body["tools"] = ta;
        }

        bool streaming = (options?.EnableStreaming ?? _p.EnableStreaming) && options?.OnStreamDelta != null;
        if (streaming)
        {
            body["stream"] = true;
            if (!_p.IsGoogle && !_p.IsLocal) // OpenAI / OpenRouter / Groq / DeepSeek support stream_options; several local servers reject it
                body["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        var url = ModelLimits.NormalizeOpenAiBaseUrl(_p.BaseUrl) + "/chat/completions";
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
                int effectiveTimeout = _p.IsLocal ? Math.Max(_p.TimeoutSeconds, 300) : Math.Clamp(_p.TimeoutSeconds, 10, 900);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(effectiveTimeout));

                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(bodyStr, Encoding.UTF8, "application/json")
                };
                var token = await GoogleAuth.ResolveBearerTokenAsync(_p, timeoutCts.Token);
                if (!string.IsNullOrWhiteSpace(token))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (_p.UseGoogleOAuth && !string.IsNullOrWhiteSpace(_p.GoogleProjectId))
                    req.Headers.Add("x-goog-user-project", _p.GoogleProjectId);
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
                        // Graceful local fallback if a local model (e.g. Ollama/llama.cpp) rejects tool definitions
                        if (attempt == 1 && _p.IsLocal && body["tools"] != null &&
                            (rawResp.Contains("does not support tools", StringComparison.OrdinalIgnoreCase) ||
                             rawResp.Contains("tools is not supported", StringComparison.OrdinalIgnoreCase)))
                        {
                            body.Remove("tools");
                            bodyStr = body.ToJsonString();
                            resp.Dispose();
                            continue;
                        }
                        if (attempt < attempts && LlmExecutor.IsTransientStatus(resp.StatusCode))
                        {
                            resp.Dispose();
                            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), ct);
                            continue;
                        }
                        throw new Exception($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {Trim(rawResp)}");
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
                        LatencyMs = sw.ElapsedMilliseconds, Success = true,
                        ProviderReportedCostUsd = result.Usage?.ProviderReportedCostUsd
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
        var choice = root?["choices"] is JsonArray ca && ca.Count > 0 ? ca[0] : null;
        var message = choice?["message"];
        var result = new LlmResponse { StopReason = choice?["finish_reason"]?.ToString() ?? "" };
        var u = root?["usage"];
        result.Usage = BuildUsage(resp, u);

        var textOut = message?["content"]?.ToString() ?? "";
        var reasoning = message?["reasoning_content"]?.ToString() ?? message?["reasoning"]?.ToString() ?? "";
        bool hasCalls = message?["tool_calls"] is JsonArray tcArr && tcArr.Count > 0;
        if (!hasCalls && string.IsNullOrWhiteSpace(textOut) && !string.IsNullOrWhiteSpace(reasoning))
            result.Text = reasoning.Trim();
        else
            result.Text = !string.IsNullOrWhiteSpace(reasoning) ? $"<think>{reasoning}</think>\n\n{textOut}" : textOut;

        if (message?["tool_calls"] is JsonArray calls)
        {
            foreach (var c in calls)
            {
                var id = c?["id"]?.ToString();
                if (string.IsNullOrEmpty(id)) id = "call_" + Guid.NewGuid().ToString("N")[..12];
                var args = c?["function"]?["arguments"]?.ToString();
                if (string.IsNullOrWhiteSpace(args)) args = "{}";
                result.Calls.Add(new ToolCall { Id = id, Name = c?["function"]?["name"]?.ToString() ?? "", ArgsJson = args });
            }
        }
        return result;
    }

    static async Task<(LlmResponse, string)> ReadSseAsync(HttpResponseMessage resp, Action<string> onDelta, CancellationToken ct)
    {
        var result = new LlmResponse();
        var u = new UsageInfo();
        var textSb = new StringBuilder();
        var reasonSb = new StringBuilder();
        var rawSb = new StringBuilder();
        var calls = new Dictionary<int, (string id, string name, StringBuilder args)>();
        bool sawDone = false;

        using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        string line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
        {
            ct.ThrowIfCancellationRequested();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var jsonStr = line[5..].Trim();
            if (jsonStr.Length == 0) continue;
            if (jsonStr == "[DONE]") { sawDone = true; continue; }
            rawSb.AppendLine(jsonStr);
            JsonNode chunk;
            try { chunk = JsonNode.Parse(jsonStr); } catch { continue; }

            if (chunk?["usage"] is JsonNode un)
            {
                u.InputTokens = (int?)un["prompt_tokens"] ?? (int?)un["input_tokens"] ?? u.InputTokens;
                u.OutputTokens = (int?)un["completion_tokens"] ?? (int?)un["output_tokens"] ?? u.OutputTokens;
                u.CachedTokens = (int?)un["prompt_tokens_details"]?["cached_tokens"] ?? u.CachedTokens;
                if (un["cost"] != null) u.ProviderReportedCostUsd = (double?)un["cost"];
            }

            var choice = chunk?["choices"] is JsonArray ca && ca.Count > 0 ? ca[0] : null;
            if (choice == null) continue;
            if (choice["finish_reason"]?.ToString() is { Length: > 0 } fr)
            {
                result.StopReason = fr;
                sawDone = true;
            }

            var delta = choice["delta"];
            if (delta == null) continue;

            var rc = delta["reasoning_content"]?.ToString() ?? delta["reasoning"]?.ToString();
            if (!string.IsNullOrEmpty(rc)) reasonSb.Append(rc);

            var content = delta["content"]?.ToString();
            if (!string.IsNullOrEmpty(content))
            {
                textSb.Append(content);
                onDelta(content);
            }

            if (delta["tool_calls"] is JsonArray tcs)
            {
                foreach (var tc in tcs)
                {
                    int idx = (int?)tc?["index"] ?? 0;
                    if (!calls.TryGetValue(idx, out var cur))
                        cur = ("call_" + Guid.NewGuid().ToString("N")[..12], "", new StringBuilder());
                    if (tc?["id"]?.ToString() is { Length: > 0 } id) cur.id = id;
                    if (tc?["function"]?["name"]?.ToString() is { Length: > 0 } fn) cur.name = fn;
                    if (tc?["function"]?["arguments"]?.ToString() is { Length: > 0 } fa) cur.args.Append(fa);
                    calls[idx] = cur;
                }
            }
        }

        foreach (var kv in calls.OrderBy(k => k.Key))
        {
            var args = kv.Value.args.ToString();
            result.Calls.Add(new ToolCall
            {
                Id = kv.Value.id,
                Name = kv.Value.name,
                ArgsJson = string.IsNullOrWhiteSpace(args) ? "{}" : args
            });
        }
        FillRateLimits(resp, u);
        result.Usage = u;
        if (!sawDone && string.IsNullOrEmpty(result.StopReason) && (textSb.Length > 0 || reasonSb.Length > 0) && calls.Count == 0)
            result.StopReason = "length";
        if (result.Calls.Count == 0 && string.IsNullOrWhiteSpace(textSb.ToString()) && reasonSb.Length > 0)
            result.Text = reasonSb.ToString().Trim();
        else
            result.Text = reasonSb.Length > 0 ? $"<think>{reasonSb}</think>\n\n{textSb}" : textSb.ToString();
        return (result, rawSb.ToString());
    }

    async Task<LlmResponse> CompleteOllamaNativeAsync(
        string model, string system, List<ChatMsg> history, List<ToolDef> tools,
        CancellationToken ct, LlmCallOptions options)
    {
        var origin = Uri.TryCreate((_p.BaseUrl ?? "").Trim(), UriKind.Absolute, out var u)
            ? $"{u.Scheme}://{u.Authority}"
            : (_p.BaseUrl ?? "").Trim().TrimEnd('/');
        var url = origin + "/api/chat";

        int targetCtx = options?.ContextWindowOverride
            ?? Math.Clamp(ModelLimits.NativeMaxContext(_p, model) ?? 8192, 4096, 8192);
        ModelLimits.RecordContextWindow(_p, model, targetCtx);

        var msgs = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var m in history)
        {
            if (m.Role == "user")
            {
                var uo = new JsonObject { ["role"] = "user", ["content"] = AttachmentHelper.BuildUserContentText(m) };
                var imgs = m.Attachments?.Where(a => a.IsImage && !string.IsNullOrEmpty(a.Base64Data)).ToList();
                if (imgs is { Count: > 0 })
                {
                    var ia = new JsonArray();
                    foreach (var img in imgs) ia.Add(img.Base64Data);
                    uo["images"] = ia;
                }
                msgs.Add(uo);
            }
            else if (m.Role == "tool")
                msgs.Add(new JsonObject { ["role"] = "tool", ["tool_name"] = m.ToolName ?? "", ["content"] = m.Text });
            else
            {
                var cleanAsst = StripThinkingForHistory(m.Text);
                var o = new JsonObject { ["role"] = "assistant", ["content"] = string.IsNullOrEmpty(cleanAsst) && m.Calls.Count == 0 ? "(continued)" : cleanAsst };
                if (m.Calls.Count > 0)
                {
                    var arr = new JsonArray();
                    foreach (var c in m.Calls)
                    {
                        JsonNode argNode;
                        try { argNode = JsonNode.Parse(string.IsNullOrWhiteSpace(c.ArgsJson) ? "{}" : c.ArgsJson) ?? new JsonObject(); }
                        catch { argNode = new JsonObject(); }
                        arr.Add(new JsonObject
                        {
                            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = argNode }
                        });
                    }
                    o["tool_calls"] = arr;
                }
                msgs.Add(o);
            }
        }

        JsonObject BuildBody(int numCtx, bool includeTools)
        {
            var optsObj = new JsonObject
            {
                ["num_ctx"] = numCtx,
                ["num_predict"] = options?.MaxOutputTokens ?? -1
            };
            if (options?.Temperature != null) optsObj["temperature"] = options.Temperature.Value;
            if (options?.TopP != null) optsObj["top_p"] = options.TopP.Value;
            if (options?.StopSequences is { Count: > 0 } stops)
            {
                var sa = new JsonArray();
                foreach (var s in stops.Where(x => !string.IsNullOrEmpty(x))) sa.Add(s);
                if (sa.Count > 0) optsObj["stop"] = sa;
            }

            var b = new JsonObject
            {
                ["model"] = model,
                ["messages"] = msgs.DeepClone(),
                ["stream"] = (options?.EnableStreaming ?? _p.EnableStreaming) && options?.OnStreamDelta != null,
                ["keep_alive"] = "15m",
                ["options"] = optsObj
            };
            if (string.Equals(options?.Effort, "low", StringComparison.OrdinalIgnoreCase) || options?.ThinkingBudget == 0)
                b["think"] = false;
            if (includeTools && tools.Count > 0)
            {
                var ta = new JsonArray();
                foreach (var t in tools)
                    ta.Add(new JsonObject
                    {
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = t.Schema() }
                    });
                b["tools"] = ta;
            }
            return b;
        }

        var gate = LlmExecutor.GateFor(_p);
        await gate.WaitAsync(ct);
        var sw = Stopwatch.StartNew();
        string redactedHeaders = "", rawResp = "", bodyStr = "";
        int statusCode = 0;

        try
        {
            bool includeTools = tools.Count > 0;
            int ctxAttempt = targetCtx;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                bodyStr = BuildBody(ctxAttempt, includeTools).ToJsonString();
                bool streaming = (options?.EnableStreaming ?? _p.EnableStreaming) && options?.OnStreamDelta != null;

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(_p.TimeoutSeconds, 300)));
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(bodyStr, Encoding.UTF8, "application/json")
                };
                LlmExecutor.ApplyCustomHeaders(req, _p);
                redactedHeaders = UsageLedger.RedactHeaders(req.Headers);

                HttpResponseMessage resp = null;
                try
                {
                    resp = await Http.SendAsync(req, streaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
                    statusCode = (int)resp.StatusCode;

                    if (resp.StatusCode == HttpStatusCode.NotFound)
                        return null; // Not native Ollama -> fall back cleanly to OpenAI /v1/chat/completions

                    if (!resp.IsSuccessStatusCode)
                    {
                        rawResp = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                        if (includeTools && rawResp.Contains("does not support tools", StringComparison.OrdinalIgnoreCase))
                        {
                            includeTools = false;
                            resp.Dispose();
                            continue;
                        }
                        if (attempt < 3 && ctxAttempt > 4096 &&
                            (rawResp.Contains("memory", StringComparison.OrdinalIgnoreCase) || rawResp.Contains("num_ctx", StringComparison.OrdinalIgnoreCase) || (int)resp.StatusCode == 500))
                        {
                            ctxAttempt = ctxAttempt > 8192 ? 8192 : 4096;
                            ModelLimits.RecordContextWindow(_p, model, ctxAttempt);
                            resp.Dispose();
                            continue;
                        }
                        throw new Exception($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {Trim(rawResp)}");
                    }

                    LlmResponse result = new() { Usage = new UsageInfo() };
                    var textSb = new StringBuilder();
                    var thinkSb = new StringBuilder();
                    var rawSb = new StringBuilder();

                    bool openedThink = false;
                    bool closedThink = false;
                    bool sawDone = false;
                    void ProcessChunk(JsonNode chunk)
                    {
                        if (chunk == null) return;
                        if ((bool?)chunk["done"] == true) sawDone = true;
                        if (chunk["done_reason"]?.ToString() is { Length: > 0 } dr)
                        {
                            result.StopReason = dr;
                            sawDone = true;
                        }
                        if (chunk["prompt_eval_count"] != null) result.Usage.InputTokens = (int?)chunk["prompt_eval_count"] ?? result.Usage.InputTokens;
                        if (chunk["eval_count"] != null) result.Usage.OutputTokens = (int?)chunk["eval_count"] ?? result.Usage.OutputTokens;

                        var msg = chunk["message"];
                        if (msg == null) return;
                        var th = msg["thinking"]?.ToString();
                        if (!string.IsNullOrEmpty(th))
                        {
                            thinkSb.Append(th);
                            if (streaming)
                            {
                                if (!openedThink) { openedThink = true; options.OnStreamDelta("<think>"); }
                                options.OnStreamDelta(th);
                            }
                        }
                        var content = msg["content"]?.ToString();
                        if (!string.IsNullOrEmpty(content))
                        {
                            textSb.Append(content);
                            if (streaming)
                            {
                                if (openedThink && !closedThink) { closedThink = true; options.OnStreamDelta("</think>\n\n"); }
                                options.OnStreamDelta(content);
                            }
                        }
                        if (msg["tool_calls"] is JsonArray tcs)
                        {
                            foreach (var tc in tcs)
                            {
                                var fn = tc?["function"]?["name"]?.ToString() ?? "";
                                if (string.IsNullOrWhiteSpace(fn)) continue;
                                var argNode = tc?["function"]?["arguments"];
                                var argsJson = argNode == null ? "{}" : (argNode is JsonValue av ? av.ToString() : argNode.ToJsonString());
                                if (string.IsNullOrWhiteSpace(argsJson)) argsJson = "{}";
                                result.Calls.Add(new ToolCall
                                {
                                    Id = tc?["id"]?.ToString() is { Length: > 0 } cid ? cid : "call_" + Guid.NewGuid().ToString("N")[..12],
                                    Name = fn,
                                    ArgsJson = argsJson
                                });
                            }
                        }
                    }

                    if (streaming)
                    {
                        using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token);
                        using var reader = new StreamReader(stream);
                        string line;
                        while ((line = await reader.ReadLineAsync(timeoutCts.Token)) != null)
                        {
                            timeoutCts.Token.ThrowIfCancellationRequested();
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            rawSb.AppendLine(line);
                            try { ProcessChunk(JsonNode.Parse(line)); } catch { }
                        }
                    }
                    else
                    {
                        rawResp = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                        rawSb.Append(rawResp);
                        foreach (var jline in rawResp.Split('\n'))
                        {
                            if (string.IsNullOrWhiteSpace(jline)) continue;
                            try { ProcessChunk(JsonNode.Parse(jline)); } catch { }
                        }
                    }

                    if (!sawDone && string.IsNullOrEmpty(result.StopReason) && (textSb.Length > 0 || thinkSb.Length > 0) && result.Calls.Count == 0)
                        result.StopReason = "length";
                    if (result.Calls.Count == 0 && string.IsNullOrWhiteSpace(textSb.ToString()) && thinkSb.Length > 0)
                        result.Text = thinkSb.ToString().Trim();
                    else
                        result.Text = thinkSb.Length > 0 ? $"<think>{thinkSb}</think>\n\n{textSb}" : textSb.ToString();
                    rawResp = rawSb.ToString();

                    sw.Stop();
                    UsageLedger.Record(new RequestRecord
                    {
                        Provider = _p.Name, Model = model, Project = options?.ProjectName ?? "",
                        InputTokens = result.Usage.InputTokens, OutputTokens = result.Usage.OutputTokens,
                        LatencyMs = sw.ElapsedMilliseconds, Success = true
                    }, new RequestInspectEntry
                    {
                        Provider = _p.Name, Model = model, Url = url, StatusCode = statusCode,
                        LatencyMs = sw.ElapsedMilliseconds,
                        InputTokens = result.Usage.InputTokens, OutputTokens = result.Usage.OutputTokens,
                        RequestHeaders = redactedHeaders, RequestJson = bodyStr, ResponseJson = rawResp, SystemPrompt = system
                    });
                    return result;
                }
                finally { resp?.Dispose(); }
            }
            throw new Exception("Ollama request failed.");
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
        finally { gate.Release(); }
    }

    static UsageInfo BuildUsage(HttpResponseMessage resp, JsonNode u)
    {
        var info = new UsageInfo
        {
            InputTokens = (int?)u?["prompt_tokens"] ?? (int?)u?["input_tokens"] ?? 0,
            OutputTokens = (int?)u?["completion_tokens"] ?? (int?)u?["output_tokens"] ?? 0,
            CachedTokens = (int?)u?["prompt_tokens_details"]?["cached_tokens"] ?? 0,
            ProviderReportedCostUsd = (double?)u?["cost"]
        };
        FillRateLimits(resp, info);
        return info;
    }

    static void FillRateLimits(HttpResponseMessage resp, UsageInfo info)
    {
        info.RateLimitRequestsLimit = ModelLimits.HeaderInt(resp.Headers, "x-ratelimit-limit-requests");
        info.RateLimitRequestsRemaining = ModelLimits.HeaderInt(resp.Headers, "x-ratelimit-remaining-requests");
        info.RateLimitRequestsReset = ModelLimits.HeaderStr(resp.Headers, "x-ratelimit-reset-requests");
        info.RateLimitTokensLimit = ModelLimits.HeaderInt(resp.Headers, "x-ratelimit-limit-tokens");
        info.RateLimitTokensRemaining = ModelLimits.HeaderInt(resp.Headers, "x-ratelimit-remaining-tokens");
        info.RateLimitTokensReset = ModelLimits.HeaderStr(resp.Headers, "x-ratelimit-reset-tokens");
    }

    static string Trim(string s) => s.Length > 1200 ? s[..1200] + "…" : s;
}
