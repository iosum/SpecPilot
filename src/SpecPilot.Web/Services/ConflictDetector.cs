using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F6 重複／變更偵測（兩階段 AI 管線）：
/// - 階段 1（粗篩，幾乎免費）：用 Embedding + Cosine 相似度，從既有需求庫挑出最相近的 Top-3
/// - 階段 2（精判，只針對高相似度候選）：呼叫 LLM Structured Output 判斷是 conflict（衝突）、duplicate（重複）還是 unrelated（無關）
/// </summary>
public sealed class ConflictDetector(
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    IChatClient chat,
    RequirementStore store,
    IWebHostEnvironment env)
{
    /// <summary>最高相似度達到此門檻才送交 LLM 精判，避免對完全無關的新需求浪費 Token。</summary>
    public const float CandidateSimilarityThreshold = 0.65f;

    public async Task<IReadOnlyList<DetectedCandidate>> DetectAsync(
        IReadOnlyList<CandidateRequirement> candidates,
        string sourceDocId,
        CancellationToken ct = default)
    {
        if (candidates.Count == 0) return [];

        // 需求庫為空：全部直接視為全新需求，省下所有 API 呼叫
        if (store.Requirements.Count == 0)
        {
            return candidates.Select(c => new DetectedCandidate(
                c, sourceDocId, [],
                new ConflictJudgment { Relation = "unrelated", Reason = "需求庫目前為空，視為全新需求。", SuggestedAction = "確認入庫" },
                CalledLlm: false)).ToList();
        }

        // 階段 1：批次產生所有候選需求的向量
        var texts = candidates.Select(c => $"{c.Title}：{c.Description}").ToList();
        var embeddings = await embedder.GenerateAsync(texts, cancellationToken: ct);
        var systemPrompt = await File.ReadAllTextAsync(
            Path.Combine(env.ContentRootPath, "Prompts", "detect-conflict.md"), ct);

        var results = new List<DetectedCandidate>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var cand = candidates[i];
            var topSimilar = store.FindSimilar(embeddings[i].Vector.Span, topK: 3);
            var bestScore = topSimilar.FirstOrDefault()?.Score ?? 0f;

            // 低於粗篩門檻：不呼叫 LLM，直接判定為全新需求
            if (bestScore < CandidateSimilarityThreshold)
            {
                results.Add(new DetectedCandidate(
                    cand, sourceDocId, topSimilar,
                    new ConflictJudgment
                    {
                        Relation = "unrelated",
                        Reason = $"與既有需求最高相似度僅 {bestScore:0.00}（低於門檻 {CandidateSimilarityThreshold:0.00}），未呼叫 LLM，判定為新需求。",
                        SuggestedAction = "確認入庫"
                    },
                    CalledLlm: false));
                continue;
            }

            // 階段 2：把 Top-3 疑似相近的既有需求送交 LLM 精準判斷
            var existingLines = string.Join("\n", topSimilar.Select(s =>
            {
                var full = store.Requirements.FirstOrDefault(r => r.Id == s.RequirementId);
                return $"- {s.RequirementId}（相似度 {s.Score:0.00}）：{s.Title}｜描述：{full?.Description}";
            }));

            var userPrompt = $"""
                【新候選需求（來自 {sourceDocId}）】
                - 標題：{cand.Title}
                - 描述：{cand.Description}
                - 原文引用：{cand.SourceQuote}

                【需求庫中最相近的既有需求（Top-3）】
                {existingLines}
                """;

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userPrompt),
            };

            var response = await chat.GetResponseAsync<ConflictJudgment>(
                messages, new ChatOptions { Temperature = 0 }, cancellationToken: ct);

            var judgment = response.TryGetResult(out var parsed) && parsed is not null
                ? parsed
                : new ConflictJudgment { Relation = "unrelated", Reason = "無法解析判斷結果，請人工確認。", SuggestedAction = "人工審核" };

            results.Add(new DetectedCandidate(cand, sourceDocId, topSimilar, judgment, CalledLlm: true));
        }

        return results;
    }
}
