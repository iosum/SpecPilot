namespace SpecPilot.Web.Models;

/// <summary>單次 AI 呼叫或 Guardrail 攔截的可觀測性追蹤紀錄（F14 LLMOps）。</summary>
public sealed record AiUsageEntry(
    string TraceId,
    DateTimeOffset Timestamp,
    string Category,
    string Model,
    long InputTokens,
    long OutputTokens,
    double? AudioSeconds,
    long ElapsedMs,
    decimal EstimatedCostUsd,
    bool Succeeded,
    bool UsedFallback,
    string StatusNote);

public sealed record UsageBreakdownRow(
    string Key,
    int CallCount,
    long InputTokens,
    long OutputTokens,
    long AvgElapsedMs,
    decimal EstimatedCostUsd);

public sealed record UsageSummary(
    int TotalCalls,
    int SucceededCalls,
    int FailedCalls,
    int FallbackCalls,
    int GuardrailSavedCalls,
    long TotalInputTokens,
    long TotalOutputTokens,
    double TotalAudioSeconds,
    long AvgElapsedMs,
    long P95ElapsedMs,
    decimal TotalEstimatedCostUsd,
    decimal TotalEstimatedCostTwd,
    IReadOnlyList<UsageBreakdownRow> ByCategory,
    IReadOnlyList<UsageBreakdownRow> ByModel,
    IReadOnlyList<AiUsageEntry> RecentEntries);

public sealed record SubsystemHealthItem(
    string Name,
    string Status,
    string Detail);

public sealed record HealthCheckReport(
    string Status,
    DateTimeOffset CheckedAt,
    string Uptime,
    string ActiveProvider,
    string PrimaryModel,
    string EmbeddingModel,
    IReadOnlyList<string> FallbackModels,
    IReadOnlyList<SubsystemHealthItem> Checks);
