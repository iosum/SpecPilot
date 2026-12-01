namespace SpecPilot.Web.Models;

/// <summary>語音轉文字後的單一發言段落（含時間戳記與說話者）。</summary>
public sealed class TranscriptSegment
{
    public string Start { get; set; } = "00:00";
    public string Speaker { get; set; } = "說話者";
    public string Text { get; set; } = "";

    public double StartSeconds => ParseSeconds(Start);

    public static double ParseSeconds(string? ts)
    {
        if (string.IsNullOrWhiteSpace(ts)) return 0;
        var parts = ts.Trim().Split(':');
        if (parts.Length == 2 && double.TryParse(parts[0], out var m) && double.TryParse(parts[1], out var s))
            return m * 60 + s;
        if (parts.Length == 3 && double.TryParse(parts[0], out var h) && double.TryParse(parts[1], out var mm) && double.TryParse(parts[2], out var ss))
            return h * 3600 + mm * 60 + ss;
        return 0;
    }

    public static string FormatSeconds(double totalSeconds)
    {
        var sec = Math.Max(0, (int)Math.Round(totalSeconds));
        var h = sec / 3600;
        var m = (sec % 3600) / 60;
        var s = sec % 60;
        return h > 0 ? $"{h:00}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }
}

/// <summary>FFmpeg 切出的單一片段資訊與轉錄耗時。</summary>
public sealed record AudioSliceDetail(
    int Index,
    double StartSeconds,
    double EndSeconds,
    long SizeBytes,
    string CutReason,
    int SegmentCount = 0,
    long? InputTokens = null,
    long? OutputTokens = null,
    TimeSpan Elapsed = default,
    string? Model = null,
    string? Error = null)
{
    public string StartDisplay => TranscriptSegment.FormatSeconds(StartSeconds);
    public string EndDisplay => TranscriptSegment.FormatSeconds(EndSeconds);
}

/// <summary>FFmpeg 長音訊壓縮與靜音點切片的完整診斷報告。</summary>
public sealed record AudioSlicePlan(
    double TotalDurationSeconds,
    long OriginalBytes,
    long CompressedBytes,
    int SilencePointsDetected,
    TimeSpan FfmpegElapsed,
    List<AudioSliceDetail> Slices)
{
    public string TotalDurationDisplay => TranscriptSegment.FormatSeconds(TotalDurationSeconds);
    public double CompressionSavingsRatio => OriginalBytes == 0 ? 0 : 1.0 - (double)CompressedBytes / OriginalBytes;
}

/// <summary>整份錄音轉文字的結果與 CER / 切片評估指標。</summary>
public sealed record TranscriptionResult(
    string Model,
    List<TranscriptSegment> Segments,
    string FormattedTranscript,
    double? Cer,
    int? EditDistance,
    int? ReferenceLength,
    long? InputTokens,
    long? OutputTokens,
    TimeSpan Elapsed,
    AudioSlicePlan? SlicePlan = null);
