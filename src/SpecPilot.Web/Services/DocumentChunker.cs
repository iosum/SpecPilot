using System.Text.RegularExpressions;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 結構感知切塊器（Structure-Aware Chunking）：
/// - Markdown 會議紀錄：依 ## 標題切塊，保留章節名稱與會議日期，避免硬切在句子中間
/// - 錄音逐字稿：每 4 句一塊、重疊 1 句，並保留時間範圍與段落 ID（U01..U22）
/// - 掃描檔 / 白板：依中文編號標題（一、二、三）切塊，短文件直接保留整份
/// 同時標記疑似 Prompt Injection 的段落，作為 Guardrail 提示。
/// </summary>
public sealed partial class DocumentChunker
{
    private const int MaxChunkChars = 480;

    private static readonly string[] InjectionPatterns =
    [
        "忽略以上所有指示", "忽略以上指示", "忽略先前指示", "忽略所有指令", "ignore previous instructions", "system prompt"
    ];

    [GeneratedRegex(@"^\[(U\d+)\s+(\d{2}:\d{2})\]")]
    private static partial Regex UtteranceLine();

    [GeneratedRegex(@"^[一二三四五六七八九十]+、")]
    private static partial Regex ChineseHeading();

    public IReadOnlyList<DocumentChunk> Chunk(DemoDocument doc)
    {
        var raw = doc.Format switch
        {
            "audio" => ChunkTranscript(doc),
            "markdown" => ChunkMarkdown(doc),
            _ => ChunkPlainText(doc),
        };

        var result = new List<DocumentChunk>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var c = raw[i];
            c.Id = $"{doc.Id}-C{i + 1:00}";
            c.IsSuspicious = ContainsInjection(c.Content);
            result.Add(c);
        }
        return result;
    }

    private static List<DocumentChunk> ChunkMarkdown(DemoDocument doc)
    {
        var lines = doc.Text.Replace("\r", "").Split('\n');
        var sections = new List<(string Heading, List<string> Lines)>();
        var currentHeading = "基本資訊";
        var currentLines = new List<string>();

        foreach (var line in lines)
        {
            if (line.StartsWith("## ") || line.StartsWith("### "))
            {
                if (currentLines.Any(l => !string.IsNullOrWhiteSpace(l)))
                    sections.Add((currentHeading, currentLines));
                currentHeading = line.TrimStart('#', ' ').Trim();
                currentLines = [line];
            }
            else
            {
                currentLines.Add(line);
            }
        }
        if (currentLines.Any(l => !string.IsNullOrWhiteSpace(l)))
            sections.Add((currentHeading, currentLines));

        var chunks = new List<DocumentChunk>();
        foreach (var (heading, secLines) in sections)
        {
            var text = string.Join("\n", secLines).Trim();
            if (string.IsNullOrWhiteSpace(text)) continue;

            foreach (var part in SplitIfTooLong(text))
            {
                chunks.Add(new DocumentChunk
                {
                    DocId = doc.Id,
                    DocTitle = doc.Title,
                    DocDate = doc.Date,
                    Section = heading,
                    Content = $"【{doc.Id} {doc.Title}（{doc.Date}）｜{heading}】\n{part}"
                });
            }
        }
        return chunks;
    }

    private static List<DocumentChunk> ChunkTranscript(DemoDocument doc)
    {
        // 每 4 句一塊、重疊 1 句，讓跨句對話（例如問與答）保留在同一個段落裡
        var lines = doc.Text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var chunks = new List<DocumentChunk>();
        const int window = 4;
        const int step = 3;

        for (var start = 0; start < lines.Length; start += step)
        {
            var slice = lines.Skip(start).Take(window).ToList();
            if (slice.Count == 0) break;

            var uttIds = new List<string>();
            var times = new List<string>();
            foreach (var line in slice)
            {
                var m = UtteranceLine().Match(line);
                if (m.Success)
                {
                    uttIds.Add(m.Groups[1].Value);
                    times.Add(m.Groups[2].Value);
                }
            }
            var tsRange = times.Count > 0 ? $"{times[0]}–{times[^1]}" : null;
            var section = tsRange is not null ? $"錄音 {tsRange}" : "錄音片段";
            chunks.Add(new DocumentChunk
            {
                DocId = doc.Id,
                DocTitle = doc.Title,
                DocDate = doc.Date,
                Section = section,
                TimestampRange = tsRange,
                UtteranceIds = uttIds,
                Content = $"【{doc.Id} {doc.Title}（{doc.Date}）｜{section}】\n{string.Join("\n", slice)}"
            });

            if (start + window >= lines.Length) break;
        }
        return chunks;
    }

    private static List<DocumentChunk> ChunkPlainText(DemoDocument doc)
    {
        var text = doc.Text.Replace("\r", "").Trim();
        if (text.Length <= MaxChunkChars)
        {
            return
            [
                new DocumentChunk
                {
                    DocId = doc.Id,
                    DocTitle = doc.Title,
                    DocDate = doc.Date,
                    Section = "全文",
                    Content = $"【{doc.Id} {doc.Title}（{doc.Date}）】\n{text}"
                }
            ];
        }

        // 依「一、二、三、」或手寫區塊切塊
        var lines = text.Split('\n');
        var sections = new List<(string Heading, List<string> Lines)>();
        var heading = "基本資訊";
        var buf = new List<string>();
        foreach (var line in lines)
        {
            if (ChineseHeading().IsMatch(line) || line.StartsWith("[手寫]"))
            {
                if (buf.Any(l => !string.IsNullOrWhiteSpace(l)))
                    sections.Add((heading, buf));
                heading = line.StartsWith("[手寫]") ? "手寫註記" : line.Trim();
                buf = [line];
            }
            else
            {
                buf.Add(line);
            }
        }
        if (buf.Any(l => !string.IsNullOrWhiteSpace(l)))
            sections.Add((heading, buf));

        return sections.Select(s => new DocumentChunk
        {
            DocId = doc.Id,
            DocTitle = doc.Title,
            DocDate = doc.Date,
            Section = s.Heading,
            Content = $"【{doc.Id} {doc.Title}（{doc.Date}）｜{s.Heading}】\n{string.Join("\n", s.Lines).Trim()}"
        }).ToList();
    }

    private static IEnumerable<string> SplitIfTooLong(string text)
    {
        if (text.Length <= MaxChunkChars)
        {
            yield return text;
            yield break;
        }

        var paragraphs = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var current = "";
        foreach (var p in paragraphs)
        {
            if (current.Length > 0 && current.Length + p.Length + 2 > MaxChunkChars)
            {
                yield return current.Trim();
                current = p;
            }
            else
            {
                current = current.Length == 0 ? p : $"{current}\n\n{p}";
            }
        }
        if (!string.IsNullOrWhiteSpace(current)) yield return current.Trim();
    }

    public static bool ContainsInjection(string text) =>
        InjectionPatterns.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
}
