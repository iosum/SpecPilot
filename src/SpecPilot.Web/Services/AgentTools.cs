using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F7 / F8 Agent 可呼叫的 6 個 C# 工具（區分為「唯讀工具」與「需人工確認的寫入工具」）：
/// [唯讀 GET]
/// 1. search_meetings   — RAG 語意搜尋會議紀錄
/// 2. list_requirements — 依狀態／提出者／關鍵字篩選需求清單
/// 3. get_requirement   — 查詢單一需求編號（如 REQ-005）的詳細資料
/// 4. list_meetings     — 列出所有會議清單與版本狀態
/// 5. query_sql         — F8 Text-to-SQL：以四道安全鎖唯讀 SQLite 查詢統計、分組、月份與跨表 JOIN
/// [寫入 POST・需人工確認]
/// 6. add_requirement   — 新增正式需求至需求庫，並同步增量更新向量資料庫與 SQLite
/// </summary>
public sealed class AgentTools(
    DemoDataRepository repo,
    RequirementStore reqStore,
    JsonVectorStore vectorStore,
    SqlQueryService sqlService,
    IEmbeddingGenerator<string, Embedding<float>> embedder)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>標記為「寫入型」的工具清單：AgentService 執行前一定會暫停，要求人工核准（Human-in-the-loop）。</summary>
    public static readonly HashSet<string> WriteToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "add_requirement"
    };

    public IReadOnlyList<AIFunction> BuildFunctions() =>
    [
        AIFunctionFactory.Create(SearchMeetingsAsync, name: "search_meetings"),
        AIFunctionFactory.Create(ListRequirements, name: "list_requirements"),
        AIFunctionFactory.Create(GetRequirement, name: "get_requirement"),
        AIFunctionFactory.Create(ListMeetings, name: "list_meetings"),
        AIFunctionFactory.Create(QuerySqlAsync, name: "query_sql"),
        AIFunctionFactory.Create(AddRequirementAsync, name: "add_requirement"),
    ];

    [Description("【唯讀】用 RAG 語意搜尋專案會議紀錄與已同步的向量資料（適合查詢：某規定是誰提的、討論背景、會議決議原因）。")]
    public async Task<string> SearchMeetingsAsync(
        [Description("要搜尋的問題或語意關鍵詞，例如：匯出 Excel 是誰提的、LINE 通知討論背景")] string query,
        [Description("要取回最相近的段落數，預設 5")] int topK = 5,
        CancellationToken ct = default)
    {
        await vectorStore.EnsureIndexedAsync(ct);
        var vec = await embedder.GenerateVectorAsync(query, cancellationToken: ct);
        var hits = vectorStore.Search(vec.Span, Math.Clamp(topK, 1, 8));

        return JsonSerializer.Serialize(new
        {
            query,
            topScore = hits.FirstOrDefault()?.Score ?? 0f,
            results = hits.Select(h => new
            {
                rank = h.Rank,
                score = Math.Round(h.Score, 3),
                docId = h.Chunk.DocId,
                docTitle = h.Chunk.DocTitle,
                date = h.Chunk.DocDate,
                section = h.Chunk.Section,
                timestamp = h.Chunk.TimestampRange,
                isSuspicious = h.Chunk.IsSuspicious,
                content = h.Chunk.Content
            })
        }, JsonOpts);
    }

    [Description("【唯讀】查詢、篩選並統計專案需求清單（適合回答：有幾條需求、有哪些待確認 pending 需求、某位成員提了哪些需求）。")]
    public string ListRequirements(
        [Description("依狀態篩選：confirmed（已確認）、pending（待確認），不填代表全部")] string? status = null,
        [Description("依提出者姓名篩選，例如：王志明、林佩君、陳建宏、黃美玲，不填代表全部")] string? proposer = null,
        [Description("依標題關鍵字篩選，不填代表全部")] string? keyword = null)
    {
        var items = LoadUnifiedRequirements();

        if (!string.IsNullOrWhiteSpace(status))
            items = items.Where(r => r.Status.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(proposer))
            items = items.Where(r => r.Proposer?.Contains(proposer.Trim(), StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (!string.IsNullOrWhiteSpace(keyword))
            items = items.Where(r => r.Title.Contains(keyword.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        return JsonSerializer.Serialize(new
        {
            dataSource = reqStore.Requirements.Count > 0 ? "正式需求庫（requirements-store.json）" : "專案基準需求（21 條）",
            totalMatched = items.Count,
            requirements = items.Select(r => new { r.Id, r.Title, r.Proposer, r.Status, r.SourceDocs })
        }, JsonOpts);
    }

    [Description("【唯讀】查詢單一特定需求編號的完整資訊、來源文件與變更紀錄，例如 REQ-005、REQ-021。")]
    public string GetRequirement(
        [Description("需求編號，例如 REQ-005")] string requirementId)
    {
        var norm = requirementId.Trim().ToUpperInvariant();
        var item = LoadUnifiedRequirements().FirstOrDefault(r => r.Id.Equals(norm, StringComparison.OrdinalIgnoreCase));
        if (item is null)
            return JsonSerializer.Serialize(new { found = false, message = $"找不到需求編號 {norm}" }, JsonOpts);

        return JsonSerializer.Serialize(new { found = true, requirement = item }, JsonOpts);
    }

    [Description("【唯讀】列出專案目前所有的會議紀錄清單，包含會議編號、標題、日期、格式與是否已有新版本取代。")]
    public string ListMeetings()
    {
        var docs = repo.Documents.Select(d => new
        {
            id = d.Id,
            title = d.Title,
            date = d.Date,
            format = d.Format,
            supersededBy = d.SupersededBy,
            isLatestVersion = d.SupersededBy is null
        }).ToList();

        return JsonSerializer.Serialize(new { totalMeetings = docs.Count, meetings = docs }, JsonOpts);
    }

    [Description("""
        【唯讀・Text-to-SQL】對 SpecPilot SQLite 資料庫執行唯讀 SQL 查詢（受四道安全鎖保護：僅允許單一句 SELECT/WITH、唯讀連線、最多 50 筆、5 秒逾時）。
        適合用於：COUNT/GROUP BY 統計、依月份或日期篩選、跨表 JOIN（會議 × 需求 × 來源引用）、排序排行。
        資料表 Schema：
        - meetings(id, title, meeting_date, format, superseded_by, is_latest)
        - requirements(id, title, description, proposer, status, first_meeting_id, first_meeting_date, change_count)
        - requirement_sources(id, requirement_id, doc_id, quote)
        欄位值說明：status 為 'confirmed' 或 'pending'；日期格式為 'YYYY-MM-DD'（月份可用 substr(first_meeting_date,1,7) 或 LIKE '2026-03%'）；is_latest 為 1 或 0。
        """)]
    public async Task<string> QuerySqlAsync(
        [Description("要執行的 SQLite 唯讀 SELECT 查詢語句（不可含註解、不可含分號多語句、不可寫入）")] string sql,
        CancellationToken ct = default)
    {
        var result = await sqlService.ExecuteReadOnlyQueryAsync(sql, ct);
        return JsonSerializer.Serialize(new
        {
            succeeded = result.Succeeded,
            originalSql = result.OriginalSql,
            executedSql = result.ExecutedSql,
            dataSource = result.DataSource,
            columns = result.Columns,
            rows = result.Rows,
            rowCount = result.RowCount,
            truncated = result.Truncated,
            elapsedMs = result.ElapsedMs,
            blockedByLock = result.BlockedByLock,
            errorMessage = result.ErrorMessage,
            passedLocks = result.PassedLocks
        }, JsonOpts);
    }

    [Description("【寫入工具・需人工確認】新增一條正式需求寫入需求庫（requirements-store.json），並同步增量更新單筆向量至向量庫（vector-index.json）與 SQLite。寫入完成後可接著呼叫 list_requirements、query_sql 或 search_meetings 向使用者驗證結果。")]
    public async Task<string> AddRequirementAsync(
        [Description("簡短明確的需求標題")] string title,
        [Description("需求的詳細描述")] string description,
        [Description("提出者姓名（例如：王志明、林佩君），未指定則為 null")] string? proposer = null,
        [Description("來源備註，例如：使用者於 AI 助理新增")] string sourceNote = "AI 助理對話新增",
        CancellationToken ct = default)
    {
        // 若需求庫尚未初始化，先載入前置基準需求，確保新編號接續合理
        if (reqStore.Requirements.Count == 0)
            await reqStore.SeedFromBaselineAsync(["M01", "M02"], ct);

        var candidate = new CandidateRequirement
        {
            Title = title.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? title.Trim() : description.Trim(),
            Proposer = string.IsNullOrWhiteSpace(proposer) ? null : proposer.Trim(),
            SourceQuote = sourceNote
        };

        var added = await reqStore.AddNewAsync(candidate, "AGENT", ct);

        // 同步增量更新向量資料庫（只算這 1 筆的 Embedding，免整包重建！）
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var totalChunks = await vectorStore.UpsertChunkAsync(new DocumentChunk
        {
            Id = $"AGENT-{added.Id}",
            DocId = "AGENT",
            DocTitle = "AI 助理即時新增需求",
            DocDate = today,
            Section = $"{added.Id} {added.Title}",
            Content = $"【{added.Id}｜AI 助理新增需求（{today}）】\n需求標題：{added.Title}\n詳細說明：{added.Description}\n提出者：{added.Proposer ?? "未指定"}\n來源：{sourceNote}"
        }, ct);

        // 同步更新 SQLite 唯讀查詢庫
        sqlService.EnsureSynced(force: true);

        return JsonSerializer.Serialize(new
        {
            created = true,
            requirementId = added.Id,
            title = added.Title,
            proposer = added.Proposer,
            status = added.Status,
            vectorIndexUpdated = true,
            sqliteSynced = true,
            totalVectorChunks = totalChunks,
            totalRequirementsInStore = reqStore.Requirements.Count
        }, JsonOpts);
    }

    private sealed record UnifiedReq(string Id, string Title, string Description, string? Proposer, string Status, List<string> SourceDocs, List<string> Notes);

    private List<UnifiedReq> LoadUnifiedRequirements()
    {
        if (reqStore.Requirements.Count > 0)
        {
            return reqStore.Requirements.Select(r => new UnifiedReq(
                r.Id, r.Title, r.Description, r.Proposer, r.Status,
                r.Sources.Select(s => $"{s.DocId}: {s.Quote}").ToList(),
                r.History.Select(h => $"[{h.ChangeType}] {h.Summary}").ToList())).ToList();
        }

        return repo.GoldenRequirements.Select(g => new UnifiedReq(
            g.Id, g.Title, g.Title, g.Proposer, g.Status,
            g.Sources.Select(s => $"{s.Doc}: {s.Quote ?? s.Utterance}").ToList(),
            [])).ToList();
    }
}
