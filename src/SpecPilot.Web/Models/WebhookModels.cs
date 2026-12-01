namespace SpecPilot.Web.Models;

/// <summary>外部 Workflow（如 n8n 收信／表單）打進 POST /api/webhooks/ingest 的請求格式。</summary>
public sealed record WebhookIngestRequest(
    string Source = "n8n-email",
    string? ExternalEventId = null,
    string? Sender = null,
    string Title = "",
    string? Date = null,
    string Content = "",
    bool AutoIndexVector = true,
    bool AutoExtract = true,
    bool AutoDetectConflicts = true);

/// <summary>Webhook 自動衝突偵測摘要（回傳給 n8n 決定是否發送 Teams / Slack 警示）。</summary>
public sealed record WebhookConflictAlert(
    string CandidateTitle,
    string Relation,
    string? MatchedRequirementId,
    string Reason,
    string? SuggestedAction);

/// <summary>單次 Webhook 自動匯入的執行收據與稽核紀錄。</summary>
public sealed record WebhookIngestReceipt(
    string ReceiptId,
    DateTimeOffset ReceivedAt,
    string Source,
    string? ExternalEventId,
    string? Sender,
    string Title,
    string Date,
    bool DuplicateSkipped,
    int PiiMaskedCount,
    int ChunksIndexed,
    int TotalVectorChunks,
    IReadOnlyList<string> Summary,
    int CandidateRequirementCount,
    int ConflictCount,
    int DuplicateCount,
    IReadOnlyList<WebhookConflictAlert> Alerts,
    string SuggestedNotification,
    long ElapsedMs);
