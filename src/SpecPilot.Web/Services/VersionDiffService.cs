using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F19 文件版本管理：
/// 1. 純 C# LCS 演算法計算逐行差異（v1 → v2）
/// 2. 增量索引分析（Chunk Hash 比對）：算出哪些段落完全沒變（免重算 Embedding）、哪些需要重算
/// 3. 呼叫 LLM 產生結構化變更摘要
/// </summary>
public sealed class VersionDiffService(
    DemoDataRepository repo,
    DocumentChunker chunker,
    IChatClient chat,
    IWebHostEnvironment env)
{
    public async Task<VersionDiffReport> CompareAsync(
        string oldDocId = "M03v1",
        string newDocId = "M03v2",
        bool includeAiSummary = true,
        CancellationToken ct = default)
    {
        var oldDoc = repo.Get(oldDocId);
        var newDoc = repo.Get(newDocId);

        var lines = ComputeLineDiff(oldDoc.Text, newDoc.Text);
        var chunkDiff = ComputeIncrementalChunkDiff(oldDoc, newDoc);

        VersionDiffSummary? summary = null;
        var elapsed = TimeSpan.Zero;

        if (includeAiSummary)
        {
            var systemPrompt = await File.ReadAllTextAsync(
                Path.Combine(env.ContentRootPath, "Prompts", "version-diff.md"), ct);
            var userPrompt = $"""
                【舊版：{oldDoc.Id}（{oldDoc.Title}）】
                {oldDoc.Text}

                ---

                【新版：{newDoc.Id}（{newDoc.Title}）】
                {newDoc.Text}
                """;
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userPrompt),
            };

            var sw = Stopwatch.StartNew();
            var response = await chat.GetResponseAsync<VersionDiffSummary>(
                messages, new ChatOptions { Temperature = 0 }, cancellationToken: ct);
            sw.Stop();
            elapsed = sw.Elapsed;
            if (response.TryGetResult(out var parsed)) summary = parsed;
        }

        return new VersionDiffReport(oldDoc, newDoc, lines, chunkDiff, summary, elapsed);
    }

    /// <summary>
    /// 增量索引核心原理：把每塊段落正文（去掉檔案 ID 前綴）算 SHA-256 Hash，
    /// 只有 Hash 改變或新增的段落才需要重新呼叫 Embedding API！
    /// </summary>
    public IncrementalChunkDiff ComputeIncrementalChunkDiff(DemoDocument oldDoc, DemoDocument newDoc)
    {
        var oldChunks = chunker.Chunk(oldDoc);
        var newChunks = chunker.Chunk(newDoc);

        var oldHashes = oldChunks.Select(c => HashBody(c.Content)).ToHashSet();
        var newHashes = newChunks.Select(c => HashBody(c.Content)).ToHashSet();

        var unchanged = new List<string>();
        var changed = new List<string>();
        foreach (var c in newChunks)
        {
            if (oldHashes.Contains(HashBody(c.Content))) unchanged.Add(c.Section);
            else changed.Add(c.Section);
        }
        var removedCount = oldChunks.Count(c => !newHashes.Contains(HashBody(c.Content)));

        return new IncrementalChunkDiff(
            OldChunkCount: oldChunks.Count,
            NewChunkCount: newChunks.Count,
            UnchangedCount: unchanged.Count,
            AddedOrModifiedCount: changed.Count,
            RemovedCount: removedCount,
            ChangedSections: changed,
            UnchangedSections: unchanged);
    }

    private static string HashBody(string chunkContent)
    {
        // 去掉第一行【M03v1 ...】標頭，只比對實際內文，避免因為檔名從 v1 變 v2 就誤判整份都改過
        var nl = chunkContent.IndexOf('\n');
        var body = nl >= 0 ? chunkContent[(nl + 1)..].Trim() : chunkContent.Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
    }

    /// <summary>經典 LCS（最長共同子序列）逐行差異比對。</summary>
    public static IReadOnlyList<DiffLine> ComputeLineDiff(string oldText, string newText)
    {
        var a = oldText.Replace("\r", "").Split('\n');
        var b = newText.Replace("\r", "").Split('\n');
        var n = a.Length;
        var m = b.Length;

        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                dp[i, j] = a[i] == b[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);

        var outLines = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y]) { outLines.Add(new("same", a[x])); x++; y++; }
            else if (dp[x + 1, y] >= dp[x, y + 1]) { outLines.Add(new("del", a[x++])); }
            else { outLines.Add(new("add", b[y++])); }
        }
        while (x < n) outLines.Add(new("del", a[x++]));
        while (y < m) outLines.Add(new("add", b[y++]));
        return outLines;
    }
}
