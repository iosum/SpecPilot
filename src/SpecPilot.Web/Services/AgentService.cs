using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 暫存「暫停等待人工核准寫入工具」的 Agent 執行狀態（供 Blazor UI 或 REST API 接續執行）。
/// </summary>
public sealed class PendingApprovalStore
{
    private readonly ConcurrentDictionary<string, AgentPendingSession> _sessions = new();

    public void Save(AgentPendingSession session)
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-30);
        foreach (var kv in _sessions)
            if (kv.Value.CreatedAt < cutoff) _sessions.TryRemove(kv.Key, out _);
        _sessions[session.Token] = session;
    }

    public bool TryTake(string token, out AgentPendingSession? session) =>
        _sessions.TryRemove(token, out session);
}

/// <summary>
/// F7 AI Agent 核心（支援 Read/Write 分級與 Human-in-the-Loop Pause/Resume）：
/// - 第 1 關：0-Token Input Guardrail 擋亂碼／過長／Injection 並遮罩個資
/// - 唯讀工具（GET）：自動執行並進入下一輪
/// - 寫入工具（POST，例如 add_requirement）：自動暫停並回傳 PendingApproval，等使用者按「核准」後再執行寫入並接續迴圈（例如自動跑 GET 驗證）！
/// </summary>
public sealed class AgentService(
    IHttpClientFactory httpClientFactory,
    AgentTools agentTools,
    InputGuardrail guardrail,
    PendingApprovalStore pendingStore,
    UsageTracker usageTracker,
    IConfiguration config,
    IWebHostEnvironment env)
{
    public const int MaxRounds = 6;

    private readonly IReadOnlyList<AIFunction> _functions = agentTools.BuildFunctions();

    public IReadOnlyList<ToolDefinitionInfo> GetToolDefinitions() =>
        _functions.Select(f => new ToolDefinitionInfo(
            f.Name,
            f.Description,
            JsonSerializer.Serialize(f.JsonSchema, new JsonSerializerOptions { WriteIndented = true }),
            RequiresApproval: AgentTools.WriteToolNames.Contains(f.Name))).ToList();

    public async Task<AgentRunResult> RunAsync(
        string question,
        Action<AgentToolStep>? onToolStep = null,
        CancellationToken ct = default)
    {
        var swTotal = Stopwatch.StartNew();

        // ===== 第 1 關：0-Token Input Guardrail =====
        var check = guardrail.Inspect(question);
        if (!check.Allowed)
        {
            swTotal.Stop();
            usageTracker.Record("GuardrailBlock", "InputGuardrail (0-Token)", 0, 0, swTotal.ElapsedMilliseconds,
                succeeded: true, usedFallback: false, statusNote: check.BlockReason ?? "攔截無效輸入");
            var blockMsg = $"🛡️ 前置安全檢查已攔截（未呼叫 LLM，消耗 0 Token）：{check.BlockReason}";
            return new AgentRunResult(
                Question: question,
                Answer: blockMsg,
                Model: "InputGuardrail（本機規則・0 Token）",
                Steps: [],
                Rounds: 0,
                InputTokens: 0,
                OutputTokens: 0,
                TotalElapsed: swTotal.Elapsed,
                BlockedByGuardrail: true,
                GuardrailNote: check.BlockReason);
        }

        var systemPrompt = await File.ReadAllTextAsync(
            Path.Combine(env.ContentRootPath, "Prompts", "agent-system.md"), ct);

        var toolsNode = new JsonArray();
        foreach (var fn in _functions)
        {
            toolsNode.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = fn.Name,
                    ["description"] = fn.Description,
                    ["parameters"] = JsonNode.Parse(fn.JsonSchema.GetRawText())
                }
            });
        }

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemPrompt },
            new JsonObject { ["role"] = "user", ["content"] = check.SanitizedInput }
        };

        return await ContinueLoopAsync(
            question, check.Note, messages, toolsNode,
            steps: [], startRound: 1, totalIn: 0, totalOut: 0, modelUsed: "",
            swTotal, onToolStep, ct);
    }

    /// <summary>使用者在畫面上點「核准」或「拒絕」寫入工具後，接續執行原本的 Agent 迴圈（例如寫完接著自動 GET 驗證）。</summary>
    public async Task<AgentRunResult> ResumeApprovalAsync(
        string approvalToken,
        bool approved,
        Action<AgentToolStep>? onToolStep = null,
        CancellationToken ct = default)
    {
        if (!pendingStore.TryTake(approvalToken, out var session) || session is null)
            throw new InvalidOperationException("找不到待核准的請求（可能已處理或已過期）。");

        var swTotal = Stopwatch.StartNew();
        var pending = session.Pending;
        var fnMap = _functions.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);

        string toolResult;
        var isErr = false;
        var swTool = Stopwatch.StartNew();

        if (approved)
        {
            try
            {
                var fn = fnMap[pending.ToolName];
                var argsDict = ParseArguments(pending.ArgumentsJson);
                var rawRes = await fn.InvokeAsync(new AIFunctionArguments(argsDict), ct);
                toolResult = rawRes?.ToString() ?? "{}";
            }
            catch (Exception ex)
            {
                isErr = true;
                toolResult = JsonSerializer.Serialize(new { error = ex.Message });
            }
        }
        else
        {
            toolResult = JsonSerializer.Serialize(new { approved = false, message = "使用者已拒絕此次寫入操作，未修改資料庫或向量索引。" });
        }
        swTool.Stop();

        var preview = toolResult.Length > 200 ? toolResult[..200] + "…" : toolResult;
        var step = new AgentToolStep(pending.Round, pending.ToolName, pending.ArgumentsJson, preview, toolResult,
                                     swTool.ElapsedMilliseconds, isErr, IsWriteTool: true);
        session.Steps.Add(step);
        onToolStep?.Invoke(step);

        session.Messages.Add(new JsonObject
        {
            ["role"] = "tool",
            ["tool_call_id"] = pending.CallId,
            ["content"] = toolResult
        });

        // 寫入結果送回 LLM，讓 Agent 決定下一步（例如接著自動跑 GET list_requirements 驗證！）
        return await ContinueLoopAsync(
            session.Question, session.GuardrailNote, session.Messages, session.ToolsNode,
            session.Steps, startRound: pending.Round + 1, session.TotalInTokens, session.TotalOutTokens, session.ModelUsed,
            swTotal, onToolStep, ct);
    }

    private async Task<AgentRunResult> ContinueLoopAsync(
        string question,
        string? guardrailNote,
        JsonArray messages,
        JsonArray toolsNode,
        List<AgentToolStep> steps,
        int startRound,
        long totalIn,
        long totalOut,
        string modelUsed,
        Stopwatch swTotal,
        Action<AgentToolStep>? onToolStep,
        CancellationToken ct)
    {
        var fnMap = _functions.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var rounds = startRound;

        for (var round = startRound; round <= MaxRounds; round++)
        {
            rounds = round;
            var (assistantMsg, model, inTok, outTok) = await CallChatCompletionsAsync(messages, toolsNode, ct);
            modelUsed = model;
            totalIn += inTok;
            totalOut += outTok;

            messages.Add(assistantMsg.DeepClone());

            var toolCalls = assistantMsg["tool_calls"]?.AsArray();
            if (toolCalls is null || toolCalls.Count == 0)
            {
                swTotal.Stop();
                var answer = assistantMsg["content"]?.GetValue<string>()?.Trim() ?? "（模型未回傳文字內容）";
                return new AgentRunResult(question, answer, modelUsed, steps, rounds, totalIn, totalOut, swTotal.Elapsed,
                                          BlockedByGuardrail: false, GuardrailNote: guardrailNote);
            }

            // 若這一輪包含寫入型工具（POST），先執行完任何前置唯讀工具後，對寫入工具「暫停並請求人工確認」
            foreach (var callNode in toolCalls)
            {
                var callId = callNode?["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                var fnName = callNode?["function"]?["name"]?.GetValue<string>() ?? "";
                var argsJson = callNode?["function"]?["arguments"]?.GetValue<string>() ?? "{}";

                if (AgentTools.WriteToolNames.Contains(fnName))
                {
                    var token = Guid.NewGuid().ToString("N");
                    var pending = new PendingToolApproval(token, callId, round, fnName, argsJson);
                    pendingStore.Save(new AgentPendingSession
                    {
                        Token = token,
                        Question = question,
                        ModelUsed = modelUsed,
                        GuardrailNote = guardrailNote,
                        Messages = messages,
                        ToolsNode = toolsNode,
                        Steps = steps,
                        CurrentRound = round,
                        TotalInTokens = totalIn,
                        TotalOutTokens = totalOut,
                        Pending = pending
                    });

                    swTotal.Stop();
                    return new AgentRunResult(
                        question,
                        $"⏸️ Agent 請求執行寫入操作（`{fnName}`），依據 To B 安全原則需先經人工核准才會寫入資料庫與向量庫。請於下方核准或拒絕。",
                        modelUsed, steps, rounds, totalIn, totalOut, swTotal.Elapsed,
                        BlockedByGuardrail: false, GuardrailNote: guardrailNote, PendingApproval: pending);
                }

                var swTool = Stopwatch.StartNew();
                string toolResult;
                var isErr = false;
                try
                {
                    if (!fnMap.TryGetValue(fnName, out var fn))
                        throw new InvalidOperationException($"未知的工具名稱：{fnName}");

                    var argsDict = ParseArguments(argsJson);
                    var rawRes = await fn.InvokeAsync(new AIFunctionArguments(argsDict), ct);
                    toolResult = rawRes?.ToString() ?? "{}";
                }
                catch (Exception ex)
                {
                    isErr = true;
                    toolResult = JsonSerializer.Serialize(new { error = ex.Message });
                }
                swTool.Stop();

                var preview = toolResult.Length > 200 ? toolResult[..200] + "…" : toolResult;
                var step = new AgentToolStep(round, fnName, argsJson, preview, toolResult, swTool.ElapsedMilliseconds, isErr);
                steps.Add(step);
                onToolStep?.Invoke(step);

                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["content"] = toolResult
                });
            }
        }

        swTotal.Stop();
        return new AgentRunResult(
            question,
            $"（已達工具呼叫上限 {MaxRounds} 輪，已停止以避免無限迴圈，請縮小問題範圍後再試。）",
            modelUsed, steps, rounds, totalIn, totalOut, swTotal.Elapsed,
            BlockedByGuardrail: false, GuardrailNote: guardrailNote);
    }

    private async Task<(JsonObject AssistantMessage, string ModelUsed, long InTokens, long OutTokens)> CallChatCompletionsAsync(
        JsonArray messages, JsonArray tools, CancellationToken ct)
    {
        var provider = config["AI:Provider"] ?? "Gemini";
        var section = config.GetSection($"AI:{provider}");
        var keyName = section["ApiKeyEnv"]!;
        var apiKey = Environment.GetEnvironmentVariable(keyName)
                     ?? throw new InvalidOperationException($"找不到環境變數 {keyName}");

        var baseUrl = section["Endpoint"];
        var endpoint = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://api.openai.com/v1/chat/completions"
            : baseUrl.TrimEnd('/') + "/chat/completions";

        var models = new List<string> { section["Model"]! };
        models.AddRange(section.GetSection("FallbackModels").Get<string[]>() ?? []);
        var uniqueModels = models.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();

        var http = httpClientFactory.CreateClient("AgentApi");
        Exception? lastError = null;
        var swCall = Stopwatch.StartNew();

        for (var i = 0; i < uniqueModels.Count; i++)
        {
            var model = uniqueModels[i];
            var payload = new JsonObject
            {
                ["model"] = model,
                ["temperature"] = 0,
                ["messages"] = messages.DeepClone(),
                ["tools"] = tools.DeepClone(),
                ["tool_choice"] = "auto"
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            req.Headers.Authorization = new("Bearer", apiKey);
            req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await http.SendAsync(req, ct);
            if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                lastError = new HttpRequestException($"模型 {model} 暫時不可用（{(int)resp.StatusCode}）");
                continue;
            }

            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                swCall.Stop();
                usageTracker.Record("Agent", model, 0, 0, swCall.ElapsedMilliseconds, succeeded: false, usedFallback: i > 0,
                    statusNote: $"HTTP {(int)resp.StatusCode}");
                throw new InvalidOperationException($"Agent API 錯誤（{(int)resp.StatusCode}）：{raw}");
            }

            swCall.Stop();
            var root = JsonNode.Parse(raw)!;
            var msg = root["choices"]![0]!["message"]!.AsObject();
            var inTok = root["usage"]?["prompt_tokens"]?.GetValue<long>() ?? 0;
            var outTok = root["usage"]?["completion_tokens"]?.GetValue<long>() ?? 0;
            usageTracker.Record("Agent", model, inTok, outTok, swCall.ElapsedMilliseconds, succeeded: true, usedFallback: i > 0,
                statusNote: i > 0 ? $"Fallback（改用 {model}）" : "OK");
            return (msg, $"{provider} / {model}", inTok, outTok);
        }

        swCall.Stop();
        usageTracker.Record("Agent", uniqueModels.FirstOrDefault() ?? "unknown", 0, 0, swCall.ElapsedMilliseconds,
            succeeded: false, usedFallback: uniqueModels.Count > 1, statusNote: lastError?.Message ?? "全部模型不可用");
        throw lastError ?? new InvalidOperationException("所有 AI 模型目前皆暫時不可用。");
    }

    private static Dictionary<string, object?> ParseArguments(string argsJson)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(argsJson)) return dict;
        using var doc = JsonDocument.Parse(argsJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            dict[prop.Name] = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number when prop.Value.TryGetInt32(out var i) => i,
                JsonValueKind.Number => prop.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => prop.Value.GetRawText()
            };
        }
        return dict;
    }
}
