using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 逐字稿與字幕匯出工具：
/// - 產生標準 SRT 字幕檔（HH:MM:SS,mmm --> HH:MM:SS,mmm，UTF-8 BOM 避免 Windows 播放器亂碼）
/// - 產生 Markdown 完整逐字稿
/// - 打包「同名 Audio + SRT + Markdown」ZIP（VLC / PotPlayer 開啟音檔即自動載入字幕）
/// - 提供短期記憶體暫存下載（避免透過 Blazor SignalR 傳送幾十 MB 的音檔）
/// </summary>
public sealed class SubtitleExporter
{
    private sealed record ExportPayload(string FileName, string ContentType, byte[] Bytes, DateTimeOffset CreatedAt);

    private readonly ConcurrentDictionary<string, ExportPayload> _cache = new();

    public string RegisterDownload(string fileName, string contentType, byte[] bytes)
    {
        // 清理超過 30 分鐘的舊下載暫存，避免佔用記憶體
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-30);
        foreach (var kv in _cache)
            if (kv.Value.CreatedAt < cutoff) _cache.TryRemove(kv.Key, out _);

        var token = Guid.NewGuid().ToString("N");
        _cache[token] = new ExportPayload(fileName, contentType, bytes, DateTimeOffset.UtcNow);
        return token;
    }

    public bool TryGetDownload(string token, out string fileName, out string contentType, out byte[] bytes)
    {
        if (_cache.TryGetValue(token, out var payload))
        {
            fileName = payload.FileName;
            contentType = payload.ContentType;
            bytes = payload.Bytes;
            return true;
        }
        fileName = ""; contentType = ""; bytes = [];
        return false;
    }

    /// <summary>將逐字稿段落轉成標準 SubRip (.srt) 格式字串。</summary>
    public static string ToSrt(IReadOnlyList<TranscriptSegment> segments, bool includeSpeaker = true)
    {
        var sb = new StringBuilder();
        var ordered = segments.OrderBy(s => s.StartSeconds).ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            var cur = ordered[i];
            var start = Math.Max(0, cur.StartSeconds);

            // 推估結束時間：原則上接到下一句開頭，但限制在 2～12 秒內（避免靜音或漏段時字幕卡在畫面上）
            var estimated = Math.Clamp(cur.Text.Length * 0.28, 2.0, 12.0);
            var end = i + 1 < ordered.Count
                ? Math.Min(ordered[i + 1].StartSeconds, start + estimated)
                : start + estimated;
            if (end <= start + 0.5) end = start + 1.5;

            sb.AppendLine((i + 1).ToString());
            sb.AppendLine($"{FormatSrtTime(start)} --> {FormatSrtTime(end)}");
            sb.AppendLine(includeSpeaker && !string.IsNullOrWhiteSpace(cur.Speaker)
                ? $"[{cur.Speaker}] {cur.Text}"
                : cur.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>將逐字稿轉成乾淨的 Markdown 文件。</summary>
    public static string ToMarkdown(string title, string date, IReadOnlyList<TranscriptSegment> segments)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {title} 逐字稿");
        sb.AppendLine();
        sb.AppendLine($"- 日期：{date}");
        sb.AppendLine($"- 段落數：{segments.Count}");
        sb.AppendLine($"- 說話者：{string.Join("、", segments.Select(s => s.Speaker).Distinct())}");
        sb.AppendLine();
        sb.AppendLine("| 時間 | 說話者 | 內容 |");
        sb.AppendLine("|---|---|---|");
        foreach (var s in segments.OrderBy(x => x.StartSeconds))
        {
            var safeText = s.Text.Replace("|", "｜").Replace("\r", "").Replace("\n", " ");
            sb.AppendLine($"| {s.Start} | {s.Speaker} | {safeText} |");
        }
        return sb.ToString();
    }

    /// <summary>打包同名「Audio + SRT + Markdown」ZIP（VLC / PotPlayer 打開音檔會自動掛載同名 SRT）。</summary>
    public static byte[] BuildAudioAndSrtZip(
        string baseFileName,
        string title,
        string date,
        byte[] audioBytes,
        string audioExtension,
        IReadOnlyList<TranscriptSegment> segments,
        bool includeSpeaker = true)
    {
        var safeBase = SanitizeFileName(baseFileName);
        var ext = audioExtension.StartsWith('.') ? audioExtension : "." + audioExtension;

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            // 1. 原始音訊（MP3 已壓縮，用 NoCompression 打包更快）
            var audioEntry = zip.CreateEntry(safeBase + ext, CompressionLevel.NoCompression);
            using (var s = audioEntry.Open()) s.Write(audioBytes);

            // 2. 同名 SRT 字幕（UTF-8 with BOM，Windows 播放器與記事本不亂碼）
            var srtBytes = WithUtf8Bom(ToSrt(segments, includeSpeaker));
            var srtEntry = zip.CreateEntry(safeBase + ".srt", CompressionLevel.Optimal);
            using (var s = srtEntry.Open()) s.Write(srtBytes);

            // 3. 完整 Markdown 逐字稿
            var mdBytes = WithUtf8Bom(ToMarkdown(title, date, segments));
            var mdEntry = zip.CreateEntry(safeBase + "_transcript.md", CompressionLevel.Optimal);
            using (var s = mdEntry.Open()) s.Write(mdBytes);
        }
        return ms.ToArray();
    }

    public static byte[] WithUtf8Bom(string text)
    {
        var bom = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(text);
        var combined = new byte[bom.Length + body.Length];
        Buffer.BlockCopy(bom, 0, combined, 0, bom.Length);
        Buffer.BlockCopy(body, 0, combined, bom.Length, body.Length);
        return combined;
    }

    private static string FormatSrtTime(double totalSeconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, totalSeconds));
        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "meeting" : clean;
    }
}
