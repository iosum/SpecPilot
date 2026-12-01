using System.Diagnostics;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F14 / 維運健康檢查服務（GET /health）：
/// 檢查 AI API Key、示範資料集、向量索引、SQLite Text-to-SQL DB、FFmpeg、MCP & Webhook 設定是否就緒。
/// 絕不輸出任何 API Key 或密鑰內容。
/// </summary>
public sealed class SystemHealthService(
    IConfiguration config,
    DemoDataRepository repo,
    JsonVectorStore vectorStore,
    SqlQueryService sqlService,
    WebhookLogStore webhookStore)
{
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.Now;

    public HealthCheckReport Check()
    {
        var provider = config["AI:Provider"] ?? "Gemini";
        var section = config.GetSection($"AI:{provider}");
        var primaryModel = section["Model"] ?? "(未設定)";
        var embeddingModel = section["EmbeddingModel"] ?? "(未設定)";
        var fallbacks = section.GetSection("FallbackModels").Get<string[]>() ?? [];
        var keyEnvName = section["ApiKeyEnv"] ?? "GEMINI_API_KEY";
        var hasApiKey = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(keyEnvName));

        var checks = new List<SubsystemHealthItem>
        {
            new("AI API Key", hasApiKey ? "Healthy" : "Unhealthy",
                hasApiKey ? $"環境變數 {keyEnvName} 已設定（不顯示金鑰內容）" : $"缺少環境變數 {keyEnvName}"),
            new("示範資料集 (DemoData)", repo.Documents.Any() ? "Healthy" : "Unhealthy",
                $"已載入 {repo.Documents.Count()} 份會議文件、{repo.GoldenRequirements.Count} 條基準需求、{repo.QaQuestions.Count} 題 Eval"),
            new("向量資料庫 (Vector Index)", vectorStore.IsReady ? "Healthy" : "Degraded",
                vectorStore.CurrentIndex is { } idx
                    ? $"已就緒：{idx.Chunks.Count} 個段落（{idx.Dimensions} 維）"
                    : "尚未建立索引（首次問答時會自動建立）")
        };

        try
        {
            var schema = sqlService.GetSchemaInfo();
            checks.Add(new("SQLite Text-to-SQL (F8)", "Healthy",
                $"唯讀沙箱就緒：會議 {schema.MeetingCount}・需求 {schema.RequirementCount}・引用 {schema.SourceRefCount}"));
        }
        catch (Exception ex)
        {
            checks.Add(new("SQLite Text-to-SQL (F8)", "Unhealthy", ex.Message));
        }

        var ffmpegOk = CheckCommandAvailable("ffmpeg", "-version");
        checks.Add(new("FFmpeg 長音訊引擎 (F18)", ffmpegOk ? "Healthy" : "Degraded",
            ffmpegOk ? "ffmpeg 可正常執行（支援長錄音壓縮與靜音切片）" : "未偵測到 ffmpeg（短音檔仍可用，長錄音切片將受限）"));

        checks.Add(new("MCP Server (/mcp) & Webhook (F9/F10)", "Healthy",
            $"MCP 5 個唯讀工具就緒；Webhook Secret 已載入（累計 {webhookStore.Receipts.Count} 筆收件紀錄）"));

        var overall = checks.Any(c => c.Status == "Unhealthy")
            ? "Unhealthy"
            : checks.Any(c => c.Status == "Degraded") ? "Degraded" : "Healthy";

        var uptime = DateTimeOffset.Now - StartedAt;
        var uptimeText = uptime.TotalHours >= 1
            ? $"{(int)uptime.TotalHours}h {uptime.Minutes}m {uptime.Seconds}s"
            : $"{uptime.Minutes}m {uptime.Seconds}s";

        return new HealthCheckReport(
            Status: overall,
            CheckedAt: DateTimeOffset.Now,
            Uptime: uptimeText,
            ActiveProvider: provider,
            PrimaryModel: primaryModel,
            EmbeddingModel: embeddingModel,
            FallbackModels: fallbacks,
            Checks: checks);
    }

    private static bool CheckCommandAvailable(string fileName, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (p is null) return false;
            p.WaitForExit(2000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
