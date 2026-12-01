namespace SpecPilot.Web.Models;

/// <summary>SQL 靜態安全檢查結果（Lock 1）。</summary>
public sealed record SqlValidationResult(
    bool IsSafe,
    string? NormalizedSql,
    string? BlockedReason,
    string? BlockedLock);

/// <summary>唯讀 Text-to-SQL 執行結果（含實際執行 SQL、表格結果與四道安全鎖狀態）。</summary>
public sealed record SqlQueryResult(
    bool Succeeded,
    string OriginalSql,
    string? ExecutedSql,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    int RowCount,
    bool Truncated,
    long ElapsedMs,
    string? ErrorMessage,
    string? BlockedByLock,
    string DataSource,
    IReadOnlyList<string> PassedLocks);

/// <summary>SQLite 資料庫 Schema 與目前筆數概況。</summary>
public sealed record SqlSchemaInfo(
    string DatabasePath,
    string DataSource,
    int MeetingCount,
    int RequirementCount,
    int SourceRefCount,
    string SchemaDdl);
