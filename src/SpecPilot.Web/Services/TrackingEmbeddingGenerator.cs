using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace SpecPilot.Web.Services;

/// <summary>
/// Embedding 追蹤裝飾器（Decorator Pattern）：
/// 透明包覆 IEmbeddingGenerator，自動將每次向量化請求的 Token 數、耗時與預估費用寫入 UsageTracker。
/// </summary>
public sealed class TrackingEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> inner,
    string modelName,
    UsageTracker tracker) : IEmbeddingGenerator<string, Embedding<float>>
{
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = values as IList<string> ?? values.ToList();
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await inner.GenerateAsync(list, options, cancellationToken);
            sw.Stop();
            // 若部分供應商未回傳 Embedding usage，以中英混合約 1.5 字元 / token 估算
            var estTokens = result.Usage?.InputTokenCount
                            ?? Math.Max(1, list.Sum(s => (long)Math.Ceiling((s?.Length ?? 0) / 1.5)));
            tracker.Record(
                category: "Embedding",
                model: modelName,
                inputTokens: estTokens,
                outputTokens: 0,
                elapsedMs: sw.ElapsedMilliseconds,
                succeeded: true,
                statusNote: $"OK（{list.Count} 筆文字）");
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            tracker.Record(
                category: "Embedding",
                model: modelName,
                inputTokens: 0,
                outputTokens: 0,
                elapsedMs: sw.ElapsedMilliseconds,
                succeeded: false,
                statusNote: ex.Message.Length > 120 ? ex.Message[..120] : ex.Message);
            throw;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        inner.GetService(serviceType, serviceKey);

    public void Dispose() => inner.Dispose();
}
