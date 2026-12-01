using System.Text.Json;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F14 可觀測性與用量追蹤帳本（LLMOps Observability）：
/// - 自動集中記錄全站每一次 Chat、Streaming、Embedding、Agent、Audio STT 與 0-Token Guardrail 攔截
/// - 計算預估費用（USD / TWD）、平均與 P95 延遲、備援模型降級次數
/// - 同時輸出結構化日誌（TraceId / Model / Tokens / ElapsedMs / CostUsd）供生產環境問題診斷
/// - 持久化於 App_Data/usage-ledger.json（最多保留最近 500 筆）
/// </summary>
public sealed class UsageTracker
{
    public const decimal UsdToTwdRate = 32.0m;
    private const int MaxEntries = 500;

    private readonly string _ledgerPath;
    private readonly ILogger<UsageTracker> _logger;
    private readonly object _sync = new();
    private List<AiUsageEntry> _entries = [];

    public UsageTracker(IWebHostEnvironment env, ILogger<UsageTracker> logger)
    {
        _logger = logger;
        _ledgerPath = Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "usage-ledger.json"));
        TryLoad();
    }

    public AiUsageEntry Record(
        string category,
        string model,
        long inputTokens,
        long outputTokens,
        long elapsedMs,
        bool succeeded = true,
        bool usedFallback = false,
        string statusNote = "OK",
        double? audioSeconds = null)
    {
        var cost = EstimateCostUsd(model, inputTokens, outputTokens);
        var entry = new AiUsageEntry(
            TraceId: $"TRC-{DateTime.Now:HHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            Timestamp: DateTimeOffset.Now,
            Category: category,
            Model: model,
            InputTokens: Math.Max(0, inputTokens),
            OutputTokens: Math.Max(0, outputTokens),
            AudioSeconds: audioSeconds,
            ElapsedMs: Math.Max(0, elapsedMs),
            EstimatedCostUsd: cost,
            Succeeded: succeeded,
            UsedFallback: usedFallback,
            StatusNote: statusNote);

        lock (_sync)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > MaxEntries)
                _entries = _entries.Take(MaxEntries).ToList();
            TrySaveNoThrow();
        }

        _logger.LogInformation(
            "AI_USAGE TraceId={TraceId} Category={Category} Model={Model} InTok={InTok} OutTok={OutTok} ElapsedMs={ElapsedMs} CostUsd={CostUsd:0.000000} Fallback={Fallback} Succeeded={Succeeded} Note={Note}",
            entry.TraceId, entry.Category, entry.Model, entry.InputTokens, entry.OutputTokens,
            entry.ElapsedMs, entry.EstimatedCostUsd, entry.UsedFallback, entry.Succeeded, entry.StatusNote);

        return entry;
    }

    public UsageSummary GetSummary(int recentLimit = 50)
    {
        List<AiUsageEntry> snap;
        lock (_sync) snap = [.. _entries];

        var totalCalls = snap.Count;
        var guardrailSaved = snap.Count(e => e.Category == "GuardrailBlock");
        var aiCalls = snap.Where(e => e.Category != "GuardrailBlock").ToList();
        var succeeded = snap.Count(e => e.Succeeded);
        var failed = snap.Count(e => !e.Succeeded);
        var fallbacks = snap.Count(e => e.UsedFallback);

        var totalIn = snap.Sum(e => e.InputTokens);
        var totalOut = snap.Sum(e => e.OutputTokens);
        var totalAudio = snap.Sum(e => e.AudioSeconds ?? 0);
        var totalUsd = snap.Sum(e => e.EstimatedCostUsd);

        var latencies = aiCalls.Select(e => e.ElapsedMs).OrderBy(x => x).ToList();
        var avgMs = latencies.Count > 0 ? (long)Math.Round(latencies.Average()) : 0;
        var p95Index = latencies.Count > 0 ? Math.Clamp((int)Math.Ceiling(latencies.Count * 0.95) - 1, 0, latencies.Count - 1) : 0;
        var p95Ms = latencies.Count > 0 ? latencies[p95Index] : 0;

        var byCategory = snap
            .GroupBy(e => e.Category)
            .Select(g => new UsageBreakdownRow(
                g.Key,
                g.Count(),
                g.Sum(x => x.InputTokens),
                g.Sum(x => x.OutputTokens),
                (long)Math.Round(g.Average(x => x.ElapsedMs)),
                g.Sum(x => x.EstimatedCostUsd)))
            .OrderByDescending(r => r.CallCount)
            .ToList();

        var byModel = snap
            .GroupBy(e => e.Model)
            .Select(g => new UsageBreakdownRow(
                g.Key,
                g.Count(),
                g.Sum(x => x.InputTokens),
                g.Sum(x => x.OutputTokens),
                (long)Math.Round(g.Average(x => x.ElapsedMs)),
                g.Sum(x => x.EstimatedCostUsd)))
            .OrderByDescending(r => r.InputTokens + r.OutputTokens)
            .ToList();

        return new UsageSummary(
            TotalCalls: totalCalls,
            SucceededCalls: succeeded,
            FailedCalls: failed,
            FallbackCalls: fallbacks,
            GuardrailSavedCalls: guardrailSaved,
            TotalInputTokens: totalIn,
            TotalOutputTokens: totalOut,
            TotalAudioSeconds: Math.Round(totalAudio, 1),
            AvgElapsedMs: avgMs,
            P95ElapsedMs: p95Ms,
            TotalEstimatedCostUsd: Math.Round(totalUsd, 6),
            TotalEstimatedCostTwd: Math.Round(totalUsd * UsdToTwdRate, 4),
            ByCategory: byCategory,
            ByModel: byModel,
            RecentEntries: snap.Take(recentLimit).ToList());
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            TrySaveNoThrow();
        }
    }

    /// <summary>
    /// 依各模型每百萬 Token 參考定價（USD / 1M tokens）估算單次呼叫費用（純邏輯，可單元測試）。
    /// </summary>
    public static decimal EstimateCostUsd(string model, long inputTokens, long outputTokens)
    {
        if (inputTokens <= 0 && outputTokens <= 0) return 0m;
        var m = (model ?? "").ToLowerInvariant();

        // (Input USD per 1M tokens, Output USD per 1M tokens)
        var (inRate, outRate) = m switch
        {
            var s when s.Contains("embedding") => (0.15m, 0.00m),
            var s when s.Contains("flash-lite") => (0.10m, 0.40m),
            var s when s.Contains("flash") => (0.30m, 2.50m),
            var s when s.Contains("gpt-4.1-mini") => (0.40m, 1.60m),
            var s when s.Contains("gpt-4o-mini") => (0.15m, 0.60m),
            var s when s.Contains("guardrail") => (0.00m, 0.00m),
            _ => (0.30m, 2.50m)
        };

        return (inputTokens / 1_000_000m) * inRate + (outputTokens / 1_000_000m) * outRate;
    }

    private void TryLoad()
    {
        if (!File.Exists(_ledgerPath)) return;
        try
        {
            _entries = JsonSerializer.Deserialize<List<AiUsageEntry>>(File.ReadAllText(_ledgerPath)) ?? [];
        }
        catch
        {
            _entries = [];
        }
    }

    private void TrySaveNoThrow()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ledgerPath)!);
            File.WriteAllText(_ledgerPath, JsonSerializer.Serialize(_entries));
        }
        catch
        {
            // 記錄用量失敗不應中斷主流程
        }
    }
}
