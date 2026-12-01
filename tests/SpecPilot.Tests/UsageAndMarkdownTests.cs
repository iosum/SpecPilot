using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using SpecPilot.Web.Services;

namespace SpecPilot.Tests;

/// <summary>F14 費用估算與 P95 延遲計算，以及全站 MarkdownRenderer 防 XSS 單元測試。</summary>
public sealed class UsageAndMarkdownTests
{
    [Fact]
    public void EstimateCostUsd_CalculatesModelPricingAccurately()
    {
        // Gemini Flash: $0.30 / 1M input, $2.50 / 1M output
        Assert.Equal(2.80m, UsageTracker.EstimateCostUsd("gemini-3-flash-preview", 1_000_000, 1_000_000));
        // Embedding: $0.15 / 1M input, $0 output
        Assert.Equal(0.15m, UsageTracker.EstimateCostUsd("gemini-embedding-001", 1_000_000, 0));
        // Guardrail: $0
        Assert.Equal(0m, UsageTracker.EstimateCostUsd("InputGuardrail (0-Token)", 0, 0));
    }

    [Fact]
    public void UsageTracker_ComputesNearestRankP95LatencyCorrectly()
    {
        var tempRoot = Directory.CreateTempSubdirectory("specpilot_usage_test_");
        try
        {
            var tracker = new UsageTracker(new FakeEnv(tempRoot.FullName), NullLogger<UsageTracker>.Instance);
            tracker.Record("Embedding", "gemini-embedding-001", 10, 0, elapsedMs: 800);
            tracker.Record("ChatStream", "gemini-3-flash-preview", 1000, 200, elapsedMs: 3600);
            tracker.Record("GuardrailBlock", "InputGuardrail (0-Token)", 0, 0, elapsedMs: 1);

            var summary = tracker.GetSummary();
            Assert.Equal(3, summary.TotalCalls);
            Assert.Equal(1, summary.GuardrailSavedCalls);
            Assert.Equal(2200, summary.AvgElapsedMs);
            Assert.Equal(3600, summary.P95ElapsedMs);
        }
        finally
        {
            try { tempRoot.Delete(recursive: true); } catch { }
        }
    }

    [Fact]
    public void MarkdownRenderer_RendersFormattingAndPreventsXss()
    {
        var md = """
            ### 標題
            這是 **粗體** 與 `REQ-005`
            <script>alert('xss')</script>
            """;

        var html = MarkdownRenderer.ToSafeHtml(md);

        Assert.Contains("<strong>粗體</strong>", html);
        Assert.Contains("<code class=\"md-inline-code\">REQ-005</code>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    private sealed class FakeEnv(string root) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "SpecPilot.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = root;
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
