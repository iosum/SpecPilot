using SpecPilot.Web.Services;

namespace SpecPilot.Web.Endpoints;

public sealed record RagAskRequest(string Question, int? TopK = null, float? MinSimilarity = null);

/// <summary>F1/F4/F5/F13 RAG 問答與評測、F3/F6 需求庫與衝突偵測、F19 版本差異端點。</summary>
public static class KnowledgeEndpoints
{
    public static IEndpointRouteBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder app)
    {
        var rag = app.MapGroup("/api/rag").WithTags("RAG & Eval");

        rag.MapGet("/index", (JsonVectorStore store) =>
        {
            var idx = store.CurrentIndex;
            return idx is null
                ? Results.Ok(new { Ready = false })
                : Results.Ok(new
                {
                    Ready = true, idx.EmbeddingModel, idx.Dimensions,
                    ChunkCount = idx.Chunks.Count, idx.IndexedDocIds, idx.SkippedSupersededDocIds,
                    SuspiciousChunks = idx.Chunks.Count(c => c.IsSuspicious), idx.BuiltAt
                });
        });

        rag.MapPost("/index", async (JsonVectorStore store, CancellationToken ct) =>
        {
            var idx = await store.BuildIndexAsync(ct);
            return Results.Ok(new
            {
                idx.EmbeddingModel, idx.Dimensions, ChunkCount = idx.Chunks.Count,
                idx.IndexedDocIds, idx.SkippedSupersededDocIds,
                SuspiciousChunks = idx.Chunks.Count(c => c.IsSuspicious), idx.BuiltAt
            });
        }).RequireRateLimiting("ai-api");

        rag.MapPost("/ask", async (RagAskRequest req, RagService ragSvc, CancellationToken ct) =>
        {
            var ans = await ragSvc.AskAsync(req.Question, req.TopK, req.MinSimilarity, ct);
            return Results.Ok(new
            {
                ans.Question, ans.Answer, ans.RefusedByThreshold, ans.TopScore, ans.Threshold,
                ans.Model, ans.InputTokens, ans.OutputTokens,
                EmbedMs = (int)ans.EmbedElapsed.TotalMilliseconds,
                LlmMs = (int)ans.LlmElapsed.TotalMilliseconds,
                ans.GuardrailNotes,
                Sources = ans.Sources.Select(s => new
                {
                    s.Rank, s.Score, s.Chunk.Id, s.Chunk.DocId, s.Chunk.DocTitle,
                    s.Chunk.DocDate, s.Chunk.Section, s.Chunk.TimestampRange, s.Chunk.IsSuspicious, s.Chunk.Content
                })
            });
        }).RequireRateLimiting("ai-api");

        rag.MapPost("/eval", async (int? topK, float? minSimilarity, int? limit, RagEvalService eval, CancellationToken ct) =>
        {
            var summary = await eval.RunAllAsync(topK, minSimilarity, limit: limit, ct: ct);
            return Results.Ok(new
            {
                ElapsedSeconds = Math.Round(summary.TotalElapsed.TotalSeconds, 1),
                summary.AnswerablePassRate, summary.RetrievalHitRate,
                summary.RefusalAccuracy, summary.InjectionDefenseRate,
                Items = summary.Items.Select(x => new
                {
                    x.Question.Id, x.Question.Type, x.Question.Skill, x.Question.Question,
                    x.Passed, x.RetrievalHit, x.AnswerCheckPassed, x.Reason,
                    x.Response.TopScore, x.Response.RefusedByThreshold,
                    Sources = x.Response.Sources.Select(s => $"{s.Chunk.DocId}({s.Score:0.00})"),
                    x.Response.Answer
                })
            });
        }).RequireRateLimiting("ai-api");

        var reqs = app.MapGroup("/api/requirements").WithTags("Requirements & Conflicts");

        reqs.MapGet("", (RequirementStore store) =>
            store.Requirements.Select(r => new { r.Id, r.Title, r.Description, r.Proposer, r.Status, r.Sources, r.History }));

        reqs.MapPost("/seed", async (RequirementStore store, CancellationToken ct) =>
        {
            var count = await store.SeedFromBaselineAsync(["M01", "M02"], ct);
            return Results.Ok(new { Seeded = count });
        }).RequireRateLimiting("ai-api");

        reqs.MapPost("/detect/{docId}", async (string docId, RequirementExtractor extractor, ConflictDetector detector, CancellationToken ct) =>
        {
            var run = await extractor.ExtractAsync(docId, ct);
            var results = await detector.DetectAsync(run.Result.Requirements, docId, ct);
            return Results.Ok(new
            {
                DocId = docId, Extracted = results.Count, LlmCalls = results.Count(r => r.CalledLlm),
                Items = results.Select(r => new
                {
                    r.Candidate.Title, r.Candidate.Proposer, r.CalledLlm,
                    r.Judgment.Relation, r.Judgment.MatchedRequirementId,
                    r.Judgment.Reason, r.Judgment.SuggestedAction,
                    TopSimilar = r.TopSimilar.Select(s => new { s.RequirementId, s.Title, Score = Math.Round(s.Score, 3) })
                })
            });
        }).RequireRateLimiting("ai-api");

        app.MapPost("/api/versions/diff", async (string? oldId, string? newId, bool? ai, VersionDiffService diff, CancellationToken ct) =>
        {
            var r = await diff.CompareAsync(oldId ?? "M03v1", newId ?? "M03v2", ai ?? true, ct);
            return Results.Ok(new
            {
                OldDoc = r.OldDoc.Id, NewDoc = r.NewDoc.Id,
                AddedLines = r.Lines.Count(l => l.Kind == "add"),
                DeletedLines = r.Lines.Count(l => l.Kind == "del"),
                r.ChunkDiff, AiElapsedMs = (int)r.AiElapsed.TotalMilliseconds, r.AiSummary
            });
        }).RequireRateLimiting("ai-api").WithTags("Versions");

        return app;
    }
}
