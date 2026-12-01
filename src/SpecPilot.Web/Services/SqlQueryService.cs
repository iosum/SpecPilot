using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F8 Text-to-SQL 唯讀查詢引擎（SQLite + 四道安全鎖）：
/// 1. 自動把 DemoDataRepository（會議）與 RequirementStore（正式需求庫／基準需求）同步進 App_Data/specpilot.db
/// 2. 執行任何自然語言產生的 SQL 前，強制通過四道安全鎖：
///    - Lock 1：SqlSafetyGuard（只允許單一句 SELECT/WITH，禁止寫入/DDL/註解/多語句/系統表）
///    - Lock 2：SQLite 引擎層級唯讀連線（Mode=ReadOnly）
///    - Lock 3：強制最多回傳 50 筆（LIMIT 50 + DataReader 上限）與 5 秒逾時
///    - Lock 4：完整回傳實際執行的 SQL、耗時與通過的安全鎖清單供 UI 透明呈現
/// </summary>
public sealed class SqlQueryService
{
    public const int CommandTimeoutSeconds = 5;

    public const string SchemaDdl = """
        CREATE TABLE meetings (
            id TEXT PRIMARY KEY,              -- 會議編號，如 M01, M02, M03v1, M03v2, M04, M05, W01
            title TEXT NOT NULL,              -- 會議標題
            meeting_date TEXT NOT NULL,       -- 會議日期 YYYY-MM-DD（可用 LIKE '2026-03%' 做月份統計）
            format TEXT NOT NULL,             -- 格式：markdown, ocr_pdf, ocr_whiteboard, audio
            superseded_by TEXT NULL,          -- 若已被新版取代，填入新版 ID（如 M03v2）；最新版為 NULL
            is_latest INTEGER NOT NULL        -- 1 = 最新版，0 = 舊版
        );

        CREATE TABLE requirements (
            id TEXT PRIMARY KEY,              -- 需求編號，如 REQ-001
            title TEXT NOT NULL,              -- 需求標題
            description TEXT NOT NULL,        -- 詳細說明
            proposer TEXT NULL,               -- 提出者姓名（如 王志明、林佩君、陳建宏、黃美玲）
            status TEXT NOT NULL,             -- 狀態：confirmed（已確認）或 pending（待確認）
            first_meeting_id TEXT NULL,       -- 首次提出會議編號（如 M01, M02, AGENT）
            first_meeting_date TEXT NULL,     -- 首次提出日期 YYYY-MM-DD（可做月份與時序統計）
            change_count INTEGER NOT NULL     -- 變更／合併歷史次數
        );

        CREATE TABLE requirement_sources (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            requirement_id TEXT NOT NULL,     -- 對應 requirements.id
            doc_id TEXT NOT NULL,             -- 來源會議編號（對應 meetings.id 或 AGENT）
            quote TEXT NOT NULL               -- 原文引用片段
        );
        """;

    private static readonly string[] AllLocks =
    [
        "Lock 1: SELECT 白名單與危險關鍵字攔截",
        "Lock 2: SQLite 引擎層級唯讀連線 (Mode=ReadOnly)",
        $"Lock 3: 最多 {SqlSafetyGuard.MaxRows} 筆上限與 {CommandTimeoutSeconds} 秒逾時",
        "Lock 4: 實際執行 SQL 與表格結果透明呈現"
    ];

    private readonly DemoDataRepository _repo;
    private readonly RequirementStore _reqStore;
    private readonly string _dbPath;
    private readonly object _syncLock = new();

    private DateTimeOffset _lastSyncedAt = DateTimeOffset.MinValue;
    private int _lastSyncedReqCount = -1;
    private string _currentDataSource = "";

    public SqlQueryService(DemoDataRepository repo, RequirementStore reqStore, IWebHostEnvironment env)
    {
        _repo = repo;
        _reqStore = reqStore;
        _dbPath = Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "specpilot.db"));
    }

    /// <summary>確保 SQLite 檔案已建立並與最新需求庫保持同步。</summary>
    public void EnsureSynced(bool force = false)
    {
        lock (_syncLock)
        {
            var reqCount = _reqStore.Requirements.Count;
            var updatedAt = _reqStore.UpdatedAt;

            if (!force && File.Exists(_dbPath) &&
                _lastSyncedReqCount == reqCount &&
                _lastSyncedAt == updatedAt)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
            using var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadWriteCreate");
            conn.Open();

            using var tx = conn.BeginTransaction();

            ExecNonQuery(conn, tx, """
                DROP TABLE IF EXISTS requirement_sources;
                DROP TABLE IF EXISTS requirements;
                DROP TABLE IF EXISTS meetings;
                """);
            ExecNonQuery(conn, tx, SchemaDdl);

            // 1. 匯入會議清單
            var docDateMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO meetings (id, title, meeting_date, format, superseded_by, is_latest)
                    VALUES ($id, $title, $date, $format, $sup, $latest)
                    """;
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pTitle = cmd.Parameters.Add("$title", SqliteType.Text);
                var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
                var pFormat = cmd.Parameters.Add("$format", SqliteType.Text);
                var pSup = cmd.Parameters.Add("$sup", SqliteType.Text);
                var pLatest = cmd.Parameters.Add("$latest", SqliteType.Integer);

                foreach (var d in _repo.Documents)
                {
                    pId.Value = d.Id;
                    pTitle.Value = d.Title;
                    pDate.Value = d.Date;
                    pFormat.Value = d.Format;
                    pSup.Value = (object?)d.SupersededBy ?? DBNull.Value;
                    pLatest.Value = d.SupersededBy is null ? 1 : 0;
                    cmd.ExecuteNonQuery();

                    docDateMap[d.Id] = d.Date;
                    if (d.Id.StartsWith("M03", StringComparison.OrdinalIgnoreCase) && !docDateMap.ContainsKey("M03"))
                        docDateMap["M03"] = d.Date;
                }
            }

            // 2. 匯入需求與來源引用（優先使用正式需求庫，否則使用 21 條基準需求）
            var useStore = _reqStore.Requirements.Count > 0;
            _currentDataSource = useStore
                ? $"正式需求庫（requirements-store.json，共 {_reqStore.Requirements.Count} 條）"
                : $"專案基準需求（Golden Baseline，共 {_repo.GoldenRequirements.Count} 條）";

            var reqRows = useStore
                ? _reqStore.Requirements.Select(r => (
                    r.Id,
                    r.Title,
                    r.Description,
                    r.Proposer,
                    r.Status,
                    ChangeCount: r.History.Count,
                    Sources: r.Sources.Select(s => (s.DocId, s.Quote)).ToList()
                )).ToList()
                : _repo.GoldenRequirements.Select(g => (
                    g.Id,
                    g.Title,
                    Description: g.Title,
                    g.Proposer,
                    g.Status,
                    ChangeCount: 0,
                    Sources: g.Sources.Select(s => (DocId: s.Doc, Quote: s.Quote ?? s.Utterance ?? "")).ToList()
                )).ToList();

            using var reqCmd = conn.CreateCommand();
            reqCmd.Transaction = tx;
            reqCmd.CommandText = """
                INSERT INTO requirements (id, title, description, proposer, status, first_meeting_id, first_meeting_date, change_count)
                VALUES ($id, $title, $desc, $proposer, $status, $firstDoc, $firstDate, $changes)
                """;
            var rId = reqCmd.Parameters.Add("$id", SqliteType.Text);
            var rTitle = reqCmd.Parameters.Add("$title", SqliteType.Text);
            var rDesc = reqCmd.Parameters.Add("$desc", SqliteType.Text);
            var rProp = reqCmd.Parameters.Add("$proposer", SqliteType.Text);
            var rStatus = reqCmd.Parameters.Add("$status", SqliteType.Text);
            var rFirstDoc = reqCmd.Parameters.Add("$firstDoc", SqliteType.Text);
            var rFirstDate = reqCmd.Parameters.Add("$firstDate", SqliteType.Text);
            var rChanges = reqCmd.Parameters.Add("$changes", SqliteType.Integer);

            using var srcCmd = conn.CreateCommand();
            srcCmd.Transaction = tx;
            srcCmd.CommandText = """
                INSERT INTO requirement_sources (requirement_id, doc_id, quote)
                VALUES ($reqId, $docId, $quote)
                """;
            var sReqId = srcCmd.Parameters.Add("$reqId", SqliteType.Text);
            var sDocId = srcCmd.Parameters.Add("$docId", SqliteType.Text);
            var sQuote = srcCmd.Parameters.Add("$quote", SqliteType.Text);

            var today = DateTime.Today.ToString("yyyy-MM-dd");
            foreach (var r in reqRows)
            {
                var firstDoc = r.Sources.FirstOrDefault().DocId;
                string? firstDate = null;
                if (!string.IsNullOrWhiteSpace(firstDoc))
                {
                    if (docDateMap.TryGetValue(firstDoc, out var mapped)) firstDate = mapped;
                    else if (firstDoc.Equals("AGENT", StringComparison.OrdinalIgnoreCase)) firstDate = today;
                }

                rId.Value = r.Id;
                rTitle.Value = r.Title;
                rDesc.Value = r.Description;
                rProp.Value = (object?)r.Proposer ?? DBNull.Value;
                rStatus.Value = r.Status;
                rFirstDoc.Value = (object?)firstDoc ?? DBNull.Value;
                rFirstDate.Value = (object?)firstDate ?? DBNull.Value;
                rChanges.Value = r.ChangeCount;
                reqCmd.ExecuteNonQuery();

                foreach (var (docId, quote) in r.Sources)
                {
                    sReqId.Value = r.Id;
                    sDocId.Value = docId;
                    sQuote.Value = quote;
                    srcCmd.ExecuteNonQuery();
                }
            }

            tx.Commit();
            _lastSyncedReqCount = reqCount;
            _lastSyncedAt = updatedAt;
        }
    }

    public SqlSchemaInfo GetSchemaInfo()
    {
        EnsureSynced();
        using var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadOnly");
        conn.Open();

        return new SqlSchemaInfo(
            DatabasePath: Path.GetFileName(_dbPath),
            DataSource: _currentDataSource,
            MeetingCount: ScalarInt(conn, "SELECT COUNT(*) FROM meetings"),
            RequirementCount: ScalarInt(conn, "SELECT COUNT(*) FROM requirements"),
            SourceRefCount: ScalarInt(conn, "SELECT COUNT(*) FROM requirement_sources"),
            SchemaDdl: SchemaDdl);
    }

    /// <summary>在四道安全鎖保護下執行唯讀 SQL 查詢。</summary>
    public async Task<SqlQueryResult> ExecuteReadOnlyQueryAsync(string sql, CancellationToken ct = default)
    {
        EnsureSynced();
        var sw = Stopwatch.StartNew();

        // ===== Lock 1：語法白名單與危險關鍵字檢查 =====
        var check = SqlSafetyGuard.Validate(sql);
        if (!check.IsSafe)
        {
            sw.Stop();
            return new SqlQueryResult(
                Succeeded: false,
                OriginalSql: sql,
                ExecutedSql: null,
                Columns: [],
                Rows: [],
                RowCount: 0,
                Truncated: false,
                ElapsedMs: sw.ElapsedMilliseconds,
                ErrorMessage: check.BlockedReason,
                BlockedByLock: check.BlockedLock,
                DataSource: _currentDataSource,
                PassedLocks: []);
        }

        var executedSql = check.NormalizedSql!;
        try
        {
            // ===== Lock 2：SQLite 引擎層級唯讀連線（Mode=ReadOnly）=====
            await using var conn = new SqliteConnection($"Data Source={_dbPath};Mode=ReadOnly");
            await conn.OpenAsync(ct);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = executedSql;
            // ===== Lock 3a：查詢逾時上限 =====
            cmd.CommandTimeout = CommandTimeoutSeconds;

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<IReadOnlyList<string?>>();
            var truncated = false;

            while (await reader.ReadAsync(ct))
            {
                // ===== Lock 3b：強制最多讀取 50 筆 =====
                if (rows.Count >= SqlSafetyGuard.MaxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new string?[reader.FieldCount];
                for (var i = 0; i < reader.FieldCount; i++)
                    row[i] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i));
                rows.Add(row);
            }

            sw.Stop();
            return new SqlQueryResult(
                Succeeded: true,
                OriginalSql: sql,
                ExecutedSql: executedSql,
                Columns: columns,
                Rows: rows,
                RowCount: rows.Count,
                Truncated: truncated,
                ElapsedMs: sw.ElapsedMilliseconds,
                ErrorMessage: null,
                BlockedByLock: null,
                DataSource: _currentDataSource,
                PassedLocks: AllLocks);
        }
        catch (SqliteException ex)
        {
            sw.Stop();
            var lockLabel = ex.SqliteErrorCode == 8
                ? "Lock 2（SQLite 唯讀連線拒絕寫入）"
                : "SQL 執行錯誤";
            return new SqlQueryResult(
                Succeeded: false,
                OriginalSql: sql,
                ExecutedSql: executedSql,
                Columns: [],
                Rows: [],
                RowCount: 0,
                Truncated: false,
                ElapsedMs: sw.ElapsedMilliseconds,
                ErrorMessage: ex.Message,
                BlockedByLock: lockLabel,
                DataSource: _currentDataSource,
                PassedLocks: []);
        }
    }

    private static void ExecNonQuery(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static int ScalarInt(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
