using SpecPilot.Web.Models;
using SpecPilot.Web.Services;

namespace SpecPilot.Web.Endpoints;

/// <summary>F9 MCP Server、F10 n8n Webhook、F14 可觀測性用量與 /health 健康檢查端點。</summary>
public static class IntegrationAndOpsEndpoints
{
    public static IEndpointRouteBuilder MapIntegrationAndOpsEndpoints(this IEndpointRouteBuilder app)
    {
        // F9 MCP Server（Streamable HTTP JSON-RPC 2.0）
        app.MapMcp("/mcp");

        // F10 n8n Workflow Webhook
        var webhooks = app.MapGroup("/api/webhooks").WithTags("Workflow & Webhooks");

        webhooks.MapPost("/ingest", async (
            HttpRequest httpReq,
            WebhookIngestRequest payload,
            WebhookLogStore logStore,
            WebhookIngestService ingestSvc,
            CancellationToken ct) =>
        {
            var providedSecret = httpReq.Headers["X-Webhook-Secret"].FirstOrDefault();
            if (!logStore.ValidateSecret(providedSecret))
                return Results.Json(new { error = "Unauthorized: 缺少或錯誤的 X-Webhook-Secret 標頭。" }, statusCode: 401);

            if (string.IsNullOrWhiteSpace(payload.Title) || string.IsNullOrWhiteSpace(payload.Content))
                return Results.BadRequest(new { error = "Title 與 Content 不可為空白。" });
            if (payload.Title.Length > 200 || payload.Content.Length > 20_000)
                return Results.BadRequest(new { error = "Title 上限 200 字、Content 上限 20,000 字，以控管 Token 成本與防範濫用。" });

            var receipt = await ingestSvc.IngestAsync(payload, ct);
            return Results.Ok(receipt);
        }).RequireRateLimiting("ai-api");

        webhooks.MapGet("/logs", (WebhookLogStore logStore) => Results.Ok(logStore.Receipts));

        webhooks.MapDelete("/logs", async (WebhookLogStore logStore, CancellationToken ct) =>
        {
            await logStore.ClearAsync(ct);
            return Results.Ok(new { cleared = true });
        });

        webhooks.MapGet("/n8n-workflow", (IWebHostEnvironment env) =>
        {
            var inApp = Path.GetFullPath(Path.Combine(env.ContentRootPath, "n8n", "specpilot-email-ingest.workflow.json"));
            var inRepo = Path.GetFullPath(Path.Combine(env.ContentRootPath, "..", "..", "n8n", "specpilot-email-ingest.workflow.json"));
            var path = File.Exists(inApp) ? inApp : inRepo;
            if (!File.Exists(path)) return Results.NotFound(new { error = "找不到 n8n workflow 檔案。" });
            return Results.File(path, "application/json; charset=utf-8", "specpilot-email-ingest.workflow.json");
        });

        // F14 可觀測性與維運探針
        app.MapGet("/health", (SystemHealthService health) =>
        {
            var report = health.Check();
            var code = report.Status == "Unhealthy" ? 503 : 200;
            return Results.Json(report, statusCode: code);
        }).WithTags("Observability & Health");

        var usage = app.MapGroup("/api/usage").WithTags("Observability & Health");
        usage.MapGet("", (UsageTracker tracker) => Results.Ok(tracker.GetSummary()));
        usage.MapDelete("", (UsageTracker tracker) =>
        {
            tracker.Clear();
            return Results.Ok(new { cleared = true });
        });

        return app;
    }
}
