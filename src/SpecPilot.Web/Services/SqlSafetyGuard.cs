using System.Text.RegularExpressions;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F8 / F12 Text-to-SQL 安全守門員（純邏輯、無外部依賴，可直接進行單元測試）：
/// - Lock 1：只允許單一句 SELECT / WITH 查詢，禁用註解、多語句分號、任何寫入／DDL／系統表關鍵字
/// - Lock 3（部分）：若未指定 LIMIT，自動補上 LIMIT 50 避免撈爆記憶體
/// （Lock 2 唯讀連線 Mode=ReadOnly 與 Lock 3 5秒逾時由 SqlQueryService 強制執行）
/// </summary>
public static partial class SqlSafetyGuard
{
    public const int MaxRows = 50;
    private const int MaxSqlLength = 2000;

    private static readonly string[] ForbiddenKeywords =
    [
        "INSERT", "UPDATE", "DELETE", "DROP", "ALTER", "CREATE", "REPLACE", "TRUNCATE",
        "ATTACH", "DETACH", "PRAGMA", "VACUUM", "REINDEX",
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT", "RELEASE",
        "TRIGGER", "EXPLAIN", "LOAD_EXTENSION", "EXEC", "EXECUTE", "INTO"
    ];

    private static readonly string[] ForbiddenSystemTables =
    [
        "sqlite_master", "sqlite_schema", "sqlite_temp_master", "sqlite_temp_schema"
    ];

    [GeneratedRegex(@"^\s*(SELECT|WITH)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AllowedStartRegex();

    [GeneratedRegex(@"'(?:''|[^'])*'")]
    private static partial Regex SingleQuotedLiteralRegex();

    [GeneratedRegex(@"\bLIMIT\b", RegexOptions.IgnoreCase)]
    private static partial Regex HasLimitRegex();

    public static SqlValidationResult Validate(string? rawSql)
    {
        if (string.IsNullOrWhiteSpace(rawSql))
            return Block("Lock 1（白名單檢查）", "SQL 查詢不可為空白。");

        var trimmed = rawSql.Trim();
        if (trimmed.Length > MaxSqlLength)
            return Block("Lock 1（長度限制）", $"SQL 長度超過上限（{MaxSqlLength} 字元）。");

        // 禁止註解符號，防止在註解內藏匿或切斷指令
        if (trimmed.Contains("--", StringComparison.Ordinal) ||
            trimmed.Contains("/*", StringComparison.Ordinal) ||
            trimmed.Contains("*/", StringComparison.Ordinal))
        {
            return Block("Lock 1（防註解注入）", "禁止在查詢中使用 SQL 註解（-- 或 /* */）。");
        }

        // 允許結尾有單一分號並移除；若中間仍有分號則視為多語句注入（如 SELECT 1; DROP TABLE ...）
        if (trimmed.EndsWith(';'))
            trimmed = trimmed[..^1].TrimEnd();

        if (trimmed.Contains(';'))
            return Block("Lock 1（防多語句注入）", "僅允許執行單一 SQL 查詢，禁止使用分號串接多道指令。");

        // 必須以 SELECT 或 WITH（CTE）開頭
        if (!AllowedStartRegex().IsMatch(trimmed))
            return Block("Lock 1（SELECT 白名單）", "僅允許唯讀查詢（必須以 SELECT 或 WITH 開頭）。");

        // 移除單引號字串常值後再掃描危險關鍵字，避免誤殺如 WHERE title LIKE '%更新%'
        var stripped = SingleQuotedLiteralRegex().Replace(trimmed, "''");

        foreach (var kw in ForbiddenKeywords)
        {
            if (Regex.IsMatch(stripped, $@"\b{kw}\b", RegexOptions.IgnoreCase))
                return Block("Lock 1（禁止寫入／DDL 關鍵字）", $"偵測到禁止使用的 SQL 關鍵字：{kw}。");
        }

        foreach (var sys in ForbiddenSystemTables)
        {
            if (Regex.IsMatch(stripped, $@"\b{sys}\b", RegexOptions.IgnoreCase))
                return Block("Lock 1（禁止存取系統表）", $"禁止查詢內部系統資料表：{sys}。");
        }

        // Lock 3：若未指定 LIMIT，自動補上 LIMIT 50
        var normalized = HasLimitRegex().IsMatch(stripped)
            ? trimmed
            : $"{trimmed} LIMIT {MaxRows}";

        return new SqlValidationResult(true, normalized, null, null);
    }

    private static SqlValidationResult Block(string lockName, string reason) =>
        new(false, null, reason, lockName);
}
