using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace SpecPilot.Web.Services;

/// <summary>
/// 具備韌性（Resilience）與可觀測性（Observability）的 ChatClient 中介層：
/// 1. 當主力模型遇到 429（限流）或 503（過載）時，自動切換到備援模型清單
/// 2. 集中將每一次 Chat / Streaming 呼叫的模型、Token、耗時、降級狀態寫入 UsageTracker（F14）
/// </summary>
public sealed class FallbackChatClient(
    IReadOnlyList<(string Model, IChatClient Client)> clients,
    UsageTracker? tracker = null) : IChatClient
{
    public ChatClientMetadata Metadata => clients[0].Client.GetService<ChatClientMetadata>() ?? new ChatClientMetadata("FallbackChatClient");

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Exception? lastError = null;
        var msgList = messages.ToList();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < clients.Count; i++)
        {
            var (model, client) = clients[i];
            try
            {
                var resp = await client.GetResponseAsync(msgList, options, cancellationToken);
                sw.Stop();
                tracker?.Record(
                    category: "Chat",
                    model: resp.ModelId ?? model,
                    inputTokens: resp.Usage?.InputTokenCount ?? 0,
                    outputTokens: resp.Usage?.OutputTokenCount ?? 0,
                    elapsedMs: sw.ElapsedMilliseconds,
                    succeeded: true,
                    usedFallback: i > 0,
                    statusNote: i > 0 ? $"Fallback（主力 429/503 後改用 {model}）" : "OK");
                return resp;
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                lastError = ex;
            }
        }

        sw.Stop();
        tracker?.Record("Chat", clients[0].Model, 0, 0, sw.ElapsedMilliseconds, succeeded: false, usedFallback: clients.Count > 1,
            statusNote: Truncate(lastError?.Message ?? "沒有可用的 AI 模型"));
        throw lastError ?? new InvalidOperationException("沒有可用的 AI 模型。");
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Exception? lastError = null;
        var msgList = messages.ToList();
        var sw = Stopwatch.StartNew();

        for (var i = 0; i < clients.Count; i++)
        {
            var (model, client) = clients[i];
            IAsyncEnumerator<ChatResponseUpdate>? enumerator = null;
            bool hasFirst;
            try
            {
                enumerator = client.GetStreamingResponseAsync(msgList, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
                hasFirst = await enumerator.MoveNextAsync();
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                lastError = ex;
                if (enumerator is not null) await enumerator.DisposeAsync();
                continue;
            }

            long inTok = 0, outTok = 0;
            try
            {
                if (hasFirst)
                {
                    CaptureUsage(enumerator.Current, ref inTok, ref outTok);
                    yield return enumerator.Current;
                    while (await enumerator.MoveNextAsync())
                    {
                        CaptureUsage(enumerator.Current, ref inTok, ref outTok);
                        yield return enumerator.Current;
                    }
                }
                sw.Stop();
                tracker?.Record(
                    category: "ChatStream",
                    model: model,
                    inputTokens: inTok,
                    outputTokens: outTok,
                    elapsedMs: sw.ElapsedMilliseconds,
                    succeeded: true,
                    usedFallback: i > 0,
                    statusNote: i > 0 ? $"Fallback 串流（改用 {model}）" : "OK");
                yield break;
            }
            finally
            {
                await enumerator.DisposeAsync();
            }
        }

        sw.Stop();
        tracker?.Record("ChatStream", clients[0].Model, 0, 0, sw.ElapsedMilliseconds, succeeded: false, usedFallback: clients.Count > 1,
            statusNote: Truncate(lastError?.Message ?? "沒有可用的 AI 模型"));
        throw lastError ?? new InvalidOperationException("沒有可用的 AI 模型。");
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        clients[0].Client.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        foreach (var (_, client) in clients) client.Dispose();
    }

    private static void CaptureUsage(ChatResponseUpdate update, ref long inTok, ref long outTok)
    {
        foreach (var c in update.Contents.OfType<UsageContent>())
        {
            if (c.Details.InputTokenCount is { } it) inTok = it;
            if (c.Details.OutputTokenCount is { } ot) outTok = ot;
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex.Message.Contains("429") || ex.Message.Contains("503") || ex.Message.Contains("Too Many Requests") || ex.Message.Contains("Service Unavailable");

    private static string Truncate(string s) => s.Length > 120 ? s[..120] : s;
}
