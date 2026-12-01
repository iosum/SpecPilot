using System.ComponentModel;
using ModelContextProtocol.Server;

namespace SpecPilot.Web.Services;

/// <summary>
/// F9 MCP Server 工具轉接層（Thin Adapter Pattern）：
/// 直接複用內部 F7/F8 的 AgentTools，透過官方 ModelContextProtocol SDK 包裝為標準 MCP Tools。
///
/// 安全設計（最小權限原則）：
/// 對外部 IDE / AI 助理（VS Code、Cursor、Claude Code）僅開放 5 個「唯讀工具」
/// （全部標記 ReadOnly = true, Destructive = false），刻意不對外部未驗證連線開放寫入工具 add_requirement。
/// </summary>
[McpServerToolType]
public sealed class SpecPilotMcpTools(AgentTools agentTools)
{
    [McpServerTool(Name = "search_meetings", Title = "RAG 語意搜尋會議紀錄", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("用 RAG 語意搜尋「禾豐生活用品・採購簽核系統」專案的會議紀錄（適合查詢某需求是誰提的、討論背景與決議原因）。")]
    public Task<string> SearchMeetingsAsync(
        [Description("要搜尋的問題或語意關鍵詞，例如：匯出 Excel 是誰提的、三層簽核")] string query,
        [Description("取回最相近的段落數（1～8，預設 5）")] int topK = 5,
        CancellationToken ct = default) =>
        agentTools.SearchMeetingsAsync(query, topK, ct);

    [McpServerTool(Name = "list_requirements", Title = "篩選專案需求清單", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("依狀態（confirmed / pending）、提出者姓名或標題關鍵字篩選專案需求清單。")]
    public string ListRequirements(
        [Description("狀態篩選：confirmed 或 pending，不填代表全部")] string? status = null,
        [Description("提出者姓名篩選，例如：王志明、林佩君、陳建宏、黃美玲")] string? proposer = null,
        [Description("需求標題關鍵字篩選")] string? keyword = null) =>
        agentTools.ListRequirements(status, proposer, keyword);

    [McpServerTool(Name = "get_requirement", Title = "查詢單一需求詳情", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查詢單一需求編號（例如 REQ-005）的完整說明、提出者、來源引用與變更紀錄。")]
    public string GetRequirement(
        [Description("需求編號，例如 REQ-005")] string requirementId) =>
        agentTools.GetRequirement(requirementId);

    [McpServerTool(Name = "list_meetings", Title = "列出專案會議與版本清單", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("列出專案所有會議紀錄清單，包含編號、標題、日期、格式與是否已被新版取代。")]
    public string ListMeetings() =>
        agentTools.ListMeetings();

    [McpServerTool(Name = "query_sql", Title = "唯讀 Text-to-SQL 統計查詢", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        對 SpecPilot SQLite 資料庫執行唯讀 SQL 查詢（四道安全鎖保護：僅允許單一句 SELECT/WITH、唯讀連線、最多 50 筆、5 秒逾時）。
        資料表 Schema：
        - meetings(id, title, meeting_date, format, superseded_by, is_latest)
        - requirements(id, title, description, proposer, status, first_meeting_id, first_meeting_date, change_count)
        - requirement_sources(id, requirement_id, doc_id, quote)
        """)]
    public Task<string> QuerySqlAsync(
        [Description("要執行的 SQLite 唯讀 SELECT 查詢語句")] string sql,
        CancellationToken ct = default) =>
        agentTools.QuerySqlAsync(sql, ct);
}
