using System.Text.Json.Nodes;

namespace SpecPilot.Web.Models;

/// <summary>Agent 單次工具呼叫的完整追蹤紀錄（用於右側透明顯示思考與執行過程）。</summary>
public sealed record AgentToolStep(
    int Round,
    string ToolName,
    string ArgumentsJson,
    string ResultPreview,
    string FullResultJson,
    long ElapsedMs,
    bool IsError = false,
    bool IsWriteTool = false);

/// <summary>等待人工核准的寫入工具請求（Human-in-the-Loop Tool Approval）。</summary>
public sealed record PendingToolApproval(
    string ApprovalToken,
    string CallId,
    int Round,
    string ToolName,
    string ArgumentsJson);

/// <summary>暫停中的 Agent 執行狀態，等待使用者按下「核准」或「拒絕」後接續跑完後續輪次。</summary>
public sealed class AgentPendingSession
{
    public required string Token { get; init; }
    public required string Question { get; init; }
    public required string ModelUsed { get; init; }
    public string? GuardrailNote { get; init; }
    public required JsonArray Messages { get; init; }
    public required JsonArray ToolsNode { get; init; }
    public required List<AgentToolStep> Steps { get; init; }
    public required int CurrentRound { get; init; }
    public required long TotalInTokens { get; set; }
    public required long TotalOutTokens { get; set; }
    public required PendingToolApproval Pending { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Agent 一次完整（或暫停待核准）問答的結果。</summary>
public sealed record AgentRunResult(
    string Question,
    string Answer,
    string Model,
    IReadOnlyList<AgentToolStep> Steps,
    int Rounds,
    long? InputTokens,
    long? OutputTokens,
    TimeSpan TotalElapsed,
    bool BlockedByGuardrail = false,
    string? GuardrailNote = null,
    PendingToolApproval? PendingApproval = null);

/// <summary>單一工具的名稱、說明、讀寫等級與 JSON Schema。</summary>
public sealed record ToolDefinitionInfo(string Name, string Description, string ParametersSchemaJson, bool RequiresApproval = false);
