using SpecPilot.Web.Services;

namespace SpecPilot.Web.Endpoints;

public sealed record AgentChatRequest(string Question);
public sealed record SqlQueryRequest(string Sql);

/// <summary>F7 AI Agent（Function Calling 與寫前人工核准）與 F8 Text-to-SQL 唯讀查詢端點。</summary>
public static class AgentAndSqlEndpoints
{
    public static IEndpointRouteBuilder MapAgentAndSqlEndpoints(this IEndpointRouteBuilder app)
    {
        var agent = app.MapGroup("/api/agent").WithTags("AI Agent");

        agent.MapGet("/tools", (AgentService svc) => svc.GetToolDefinitions());

        agent.MapPost("/chat", async (AgentChatRequest req, AgentService svc, CancellationToken ct) =>
        {
            var run = await svc.RunAsync(req.Question, ct: ct);
            return Results.Ok(new
            {
                run.Question, run.Model, run.Rounds,
                run.BlockedByGuardrail, run.GuardrailNote, run.PendingApproval,
                ToolCallCount = run.Steps.Count,
                ElapsedMs = (int)run.TotalElapsed.TotalMilliseconds,
                run.InputTokens, run.OutputTokens,
                Steps = run.Steps.Select(s => new { s.Round, s.ToolName, s.IsWriteTool, s.ArgumentsJson, s.ElapsedMs, s.IsError, s.ResultPreview }),
                run.Answer
            });
        }).RequireRateLimiting("ai-api");

        agent.MapPost("/approve/{token}", async (string token, bool approved, AgentService svc, CancellationToken ct) =>
        {
            var run = await svc.ResumeApprovalAsync(token, approved, ct: ct);
            return Results.Ok(new
            {
                run.Question, run.Model, run.Rounds, run.PendingApproval,
                ToolCallCount = run.Steps.Count,
                ElapsedMs = (int)run.TotalElapsed.TotalMilliseconds,
                Steps = run.Steps.Select(s => new { s.Round, s.ToolName, s.IsWriteTool, s.ArgumentsJson, s.ElapsedMs, s.IsError, s.ResultPreview }),
                run.Answer
            });
        }).RequireRateLimiting("ai-api");

        var sql = app.MapGroup("/api/sql").WithTags("Text-to-SQL");

        sql.MapGet("/schema", (SqlQueryService svc) => Results.Ok(svc.GetSchemaInfo()));

        sql.MapPost("/query", async (SqlQueryRequest req, SqlQueryService svc, CancellationToken ct) =>
        {
            var res = await svc.ExecuteReadOnlyQueryAsync(req.Sql, ct);
            return Results.Ok(res);
        }).RequireRateLimiting("ai-api");

        return app;
    }
}
