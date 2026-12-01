using System.ClientModel;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.AI;
using OpenAI;
using SpecPilot.Web.Components;
using SpecPilot.Web.Endpoints;
using SpecPilot.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

// ===== 生產防護：API 頻率限制（防止惡意刷請求燒爆外部 LLM 額度）=====
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (ctx, ct) =>
    {
        ctx.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await ctx.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "Too Many Requests",
            detail = "請求頻率超過限制（每分鐘上限 60 次 AI API 呼叫），請稍後再試。",
            traceId = ctx.HttpContext.TraceIdentifier
        }, ct);
    };
    options.AddFixedWindowLimiter("ai-api", o =>
    {
        o.PermitLimit = 60;
        o.Window = TimeSpan.FromMinutes(1);
        o.QueueLimit = 0;
    });
});

// ===== AI 模型設定（Chat + Embedding 共用 OpenAI 相容端點，支援 429/503 降級與集中用量追蹤）=====
static OpenAIClient CreateOpenAiClient(IConfiguration config, out IConfigurationSection section)
{
    var provider = config["AI:Provider"] ?? "Gemini";
    section = config.GetSection($"AI:{provider}");
    var keyName = section["ApiKeyEnv"]!;
    var apiKey = Environment.GetEnvironmentVariable(keyName)
                 ?? throw new InvalidOperationException($"找不到環境變數 {keyName}，請先設定 API Key。");

    var options = new OpenAIClientOptions();
    if (!string.IsNullOrWhiteSpace(section["Endpoint"]))
        options.Endpoint = new Uri(section["Endpoint"]!);

    return new OpenAIClient(new ApiKeyCredential(apiKey), options);
}

builder.Services.AddSingleton<UsageTracker>();

builder.Services.AddChatClient(sp =>
{
    var tracker = sp.GetRequiredService<UsageTracker>();
    var client = CreateOpenAiClient(builder.Configuration, out var section);
    var models = new List<string> { section["Model"]! };
    models.AddRange(section.GetSection("FallbackModels").Get<string[]>() ?? []);
    var chain = models
        .Where(m => !string.IsNullOrWhiteSpace(m))
        .Distinct()
        .Select(m => (m, client.GetChatClient(m).AsIChatClient()))
        .ToList();
    return new FallbackChatClient(chain, tracker);
});

builder.Services.AddEmbeddingGenerator(sp =>
{
    var tracker = sp.GetRequiredService<UsageTracker>();
    var client = CreateOpenAiClient(builder.Configuration, out var section);
    var embModel = section["EmbeddingModel"]!;
    var inner = client.GetEmbeddingClient(embModel).AsIEmbeddingGenerator();
    return new TrackingEmbeddingGenerator(inner, embModel, tracker);
});

// ===== 應用程式服務註冊 =====
builder.Services.AddHttpClient("GeminiAudio", c => c.Timeout = TimeSpan.FromMinutes(3));
builder.Services.AddHttpClient("AgentApi", c => c.Timeout = TimeSpan.FromSeconds(60));
builder.Services.AddSingleton<DemoDataRepository>();
builder.Services.AddSingleton<GoldenEvaluator>();
builder.Services.AddSingleton<PdfImageRenderer>();
builder.Services.AddSingleton<IOcrService, WindowsOcrService>();
builder.Services.AddSingleton<IOcrService, VisionOcrService>();
builder.Services.AddSingleton<OcrPipeline>();
builder.Services.AddSingleton<AudioSlicer>();
builder.Services.AddSingleton<SubtitleExporter>();
builder.Services.AddSingleton<AudioTranscriber>();
builder.Services.AddSingleton<DocumentChunker>();
builder.Services.AddSingleton<JsonVectorStore>();
builder.Services.AddSingleton<RequirementStore>();
builder.Services.AddSingleton<SqlQueryService>();
builder.Services.AddSingleton<InputGuardrail>();
builder.Services.AddSingleton<PendingApprovalStore>();
builder.Services.AddSingleton<WebhookLogStore>();
builder.Services.AddSingleton<SystemHealthService>();
builder.Services.AddScoped<RequirementExtractor>();
builder.Services.AddScoped<ConflictDetector>();
builder.Services.AddScoped<VersionDiffService>();
builder.Services.AddScoped<RagService>();
builder.Services.AddScoped<RagEvalService>();
builder.Services.AddScoped<WebhookIngestService>();
builder.Services.AddScoped<AgentTools>();
builder.Services.AddScoped<AgentService>();

// ===== F9 MCP Server（Streamable HTTP /mcp，唯讀 5 工具）=====
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "SpecPilot", Version = "1.0.0" };
        options.ServerInstructions = "SpecPilot 專案知識庫唯讀 MCP Server：提供「禾豐生活用品・採購簽核系統」會議紀錄 RAG 搜尋、需求查詢與唯讀 Text-to-SQL 工具。";
    })
    .WithHttpTransport(http => http.Stateless = true)
    .WithTools<SpecPilotMcpTools>();

var app = builder.Build();

// ===== HTTP 安全標頭（防 MIME 嗅探、Clickjacking 與 Referrer 外洩）=====
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});

// ===== 全域 API 例外保護（/api/* 統一回傳含 TraceId 的 ProblemDetails，不外洩內部 StackTrace）=====
app.Use(async (ctx, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex) when (ctx.Request.Path.StartsWithSegments("/api") && !ctx.Response.HasStarted)
    {
        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ApiExceptionHandler");
        logger.LogError(ex, "Unhandled API exception on {Method} {Path} TraceId={TraceId}",
            ctx.Request.Method, ctx.Request.Path, ctx.TraceIdentifier);

        var statusCode = ex is KeyNotFoundException or FileNotFoundException
            ? StatusCodes.Status404NotFound
            : ex is ArgumentException or InvalidOperationException
                ? StatusCodes.Status400BadRequest
                : StatusCodes.Status500InternalServerError;

        ctx.Response.StatusCode = statusCode;
        await ctx.Response.WriteAsJsonAsync(new
        {
            type = $"https://httpstatuses.com/{statusCode}",
            title = statusCode == 500 ? "伺服器處理請求時發生內部錯誤" : "請求無法處理",
            status = statusCode,
            detail = statusCode == 500 ? "請提供 TraceId 給維運團隊排查（不對外顯示內部堆疊）。" : ex.Message,
            traceId = ctx.TraceIdentifier
        });
    }
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapOpenApi();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// ===== 模組化 REST / MCP / Webhook / Ops 端點註冊 =====
app.MapDocumentAndMediaEndpoints();
app.MapKnowledgeEndpoints();
app.MapAgentAndSqlEndpoints();
app.MapIntegrationAndOpsEndpoints();

app.Run();
