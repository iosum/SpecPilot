using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// Webhook 驗證、冪等去重（Idempotency）與執行紀錄保存（Singleton，持久化於 App_Data/webhook-logs.json）。
/// </summary>
public sealed class WebhookLogStore
{
    private readonly IConfiguration _config;
    private readonly string _logPath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private List<WebhookIngestReceipt> _receipts = [];

    public IReadOnlyList<WebhookIngestReceipt> Receipts => _receipts;

    public string ExpectedSecret
    {
        get
        {
            var envName = _config["Webhook:SecretEnv"];
            if (!string.IsNullOrWhiteSpace(envName))
            {
                var fromEnv = Environment.GetEnvironmentVariable(envName);
                if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;
            }
            return _config["Webhook:Secret"] ?? "specpilot-n8n-demo-secret";
        }
    }

    public WebhookLogStore(IConfiguration config, IWebHostEnvironment env)
    {
        _config = config;
        _logPath = Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "webhook-logs.json"));
        TryLoad();
    }

    /// <summary>使用固定時間比對驗證 X-Webhook-Secret，防範時序攻擊（Timing Attack）。</summary>
    public bool ValidateSecret(string? providedSecret)
    {
        if (string.IsNullOrEmpty(providedSecret)) return false;
        var a = Encoding.UTF8.GetBytes(providedSecret);
        var b = Encoding.UTF8.GetBytes(ExpectedSecret);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public WebhookIngestReceipt? FindByExternalEventId(string? externalEventId)
    {
        if (string.IsNullOrWhiteSpace(externalEventId)) return null;
        return _receipts.FirstOrDefault(r =>
            !r.DuplicateSkipped &&
            string.Equals(r.ExternalEventId, externalEventId.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public async Task AddAsync(WebhookIngestReceipt receipt, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            _receipts.Insert(0, receipt);
            if (_receipts.Count > 50)
                _receipts = _receipts.Take(50).ToList();
            await SaveAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            _receipts.Clear();
            await SaveAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void TryLoad()
    {
        if (!File.Exists(_logPath)) return;
        try
        {
            _receipts = JsonSerializer.Deserialize<List<WebhookIngestReceipt>>(File.ReadAllText(_logPath)) ?? [];
        }
        catch
        {
            _receipts = [];
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
        await File.WriteAllTextAsync(_logPath, JsonSerializer.Serialize(_receipts), ct);
    }
}

/// <summary>
/// F10 Workflow 自動化（n8n Webhook）自動匯入管線：
/// 1. 冪等檢查（ExternalEventId / Email Message-Id 已處理過 → 直接回傳既有結果，消耗 0 Token）
/// 2. PII 個資遮罩（InputGuardrail.MaskPii）
/// 3. 切塊＋增量更新向量索引（立即能被 RAG / Agent / MCP 查到）
/// 4. 自動萃取候選需求＋摘要（不直接寫入正式庫，保留 Human-in-the-loop）
/// 5. 自動執行 F6 衝突／重複偵測，產出建議通知訊息回傳給 n8n 決定是否發送 Teams / Slack 警示
/// </summary>
public sealed class WebhookIngestService(
    WebhookLogStore logStore,
    InputGuardrail guardrail,
    DocumentChunker chunker,
    JsonVectorStore vectorStore,
    RequirementExtractor extractor,
    ConflictDetector detector,
    RequirementStore reqStore)
{
    public async Task<WebhookIngestReceipt> IngestAsync(WebhookIngestRequest req, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var externalId = string.IsNullOrWhiteSpace(req.ExternalEventId) ? null : req.ExternalEventId.Trim();

        // 1. 冪等去重（Idempotency）：若 n8n 因網路逾時重送同一封 Email Message-Id，直接跳過，不重複消耗 LLM Token！
        if (logStore.FindByExternalEventId(externalId) is { } existing)
        {
            sw.Stop();
            return existing with
            {
                DuplicateSkipped = true,
                ElapsedMs = sw.ElapsedMilliseconds,
                SuggestedNotification = $"🔁 冪等去重命中（{externalId} 已於 {existing.ReceivedAt:HH:mm:ss} 匯入為 {existing.ReceiptId}），略過重複處理（0 Token）。"
            };
        }

        // 2. 個資（PII）遮罩：外部來信常含聯絡電話、Email、身分證，先遮罩再進向量庫與 LLM
        var (sanitizedContent, piiCount) = guardrail.MaskPii(req.Content.Trim());
        var sanitizedSender = string.IsNullOrWhiteSpace(req.Sender) ? null : guardrail.MaskPii(req.Sender.Trim()).Sanitized;

        var docDate = string.IsNullOrWhiteSpace(req.Date) ? DateTime.Today.ToString("yyyy-MM-dd") : req.Date.Trim();
        var receiptId = $"WH-{DateTime.Now:MMddHHmmss}";
        var doc = new DemoDocument(
            Id: receiptId,
            Title: req.Title.Trim(),
            Date: docDate,
            Format: "markdown",
            Text: sanitizedContent,
            SupersededBy: null,
            InputPath: "",
            MediaType: "text/markdown",
            Note: null);

        // 3. 自動切塊並增量寫入向量資料庫
        var chunksIndexed = 0;
        var totalVectorChunks = vectorStore.CurrentIndex?.Chunks.Count ?? 0;
        if (req.AutoIndexVector)
        {
            var chunks = chunker.Chunk(doc);
            foreach (var c in chunks)
            {
                totalVectorChunks = await vectorStore.UpsertChunkAsync(c, ct);
                chunksIndexed++;
            }
        }

        // 4. 自動萃取摘要與候選需求（不直接寫正式庫，維持 Human-in-the-loop）
        IReadOnlyList<string> summary = [];
        var candidateCount = 0;
        var alerts = new List<WebhookConflictAlert>();

        if (req.AutoExtract)
        {
            var extracted = await extractor.ExtractFromDocumentAsync(doc, ct);
            summary = extracted.Result.Summary;
            candidateCount = extracted.Result.Requirements.Count;

            // 5. 自動執行 F6 重複／衝突偵測，回傳給 n8n 判斷是否發警示
            if (req.AutoDetectConflicts && extracted.Result.Requirements.Count > 0)
            {
                if (reqStore.Requirements.Count == 0)
                    await reqStore.SeedFromBaselineAsync(["M01", "M02"], ct);

                var detected = await detector.DetectAsync(extracted.Result.Requirements, receiptId, ct);
                foreach (var d in detected)
                {
                    var rel = d.Judgment.Relation.ToLowerInvariant();
                    if (rel is "conflict" or "duplicate")
                    {
                        alerts.Add(new WebhookConflictAlert(
                            CandidateTitle: d.Candidate.Title,
                            Relation: rel,
                            MatchedRequirementId: d.Judgment.MatchedRequirementId,
                            Reason: d.Judgment.Reason,
                            SuggestedAction: d.Judgment.SuggestedAction));
                    }
                }
            }
        }

        var conflictCount = alerts.Count(a => a.Relation == "conflict");
        var duplicateCount = alerts.Count(a => a.Relation == "duplicate");

        var notification = conflictCount > 0
            ? $"⚠️【需求衝突警示】透過 {req.Source} 匯入「{doc.Title}」（{receiptId}）：萃出 {candidateCount} 條候選需求，偵測到 {conflictCount} 條衝突、{duplicateCount} 條重複，請 PM/SA 立即審核！"
            : $"✅【自動匯入完成】透過 {req.Source} 匯入「{doc.Title}」（{receiptId}）：已寫入 {chunksIndexed} 個向量段落、萃出 {candidateCount} 條候選需求（無衝突）。";

        sw.Stop();
        var receipt = new WebhookIngestReceipt(
            ReceiptId: receiptId,
            ReceivedAt: DateTimeOffset.Now,
            Source: string.IsNullOrWhiteSpace(req.Source) ? "n8n-webhook" : req.Source.Trim(),
            ExternalEventId: externalId,
            Sender: sanitizedSender,
            Title: doc.Title,
            Date: docDate,
            DuplicateSkipped: false,
            PiiMaskedCount: piiCount,
            ChunksIndexed: chunksIndexed,
            TotalVectorChunks: totalVectorChunks,
            Summary: summary,
            CandidateRequirementCount: candidateCount,
            ConflictCount: conflictCount,
            DuplicateCount: duplicateCount,
            Alerts: alerts,
            SuggestedNotification: notification,
            ElapsedMs: sw.ElapsedMilliseconds);

        await logStore.AddAsync(receipt, ct);
        return receipt;
    }
}
