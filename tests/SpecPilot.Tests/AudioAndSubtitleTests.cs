using SpecPilot.Web.Models;
using SpecPilot.Web.Services;

namespace SpecPilot.Tests;

/// <summary>F18 FFmpeg 靜音點切片演算法與 SRT 字幕匯出單元測試。</summary>
public sealed class AudioAndSubtitleTests
{
    [Fact]
    public void ComputeSliceBoundaries_PrefersSilencePointNearTarget()
    {
        // 總長 900 秒，目標每 300 秒切一段；在 292.5 秒和 608.0 秒有自然停頓
        var silences = new List<double> { 50.0, 292.5, 608.0, 880.0 };
        var slices = AudioSlicer.ComputeSliceBoundaries(900, silences, targetSliceSeconds: 300, searchWindowSeconds: 45);

        Assert.Equal(3, slices.Count);
        Assert.Equal(0, slices[0].Start);
        Assert.Equal(292.5, slices[0].End);
        Assert.Contains("靜音點", slices[0].CutReason);
        Assert.Equal(292.5, slices[1].Start);
        Assert.Equal(608.0, slices[1].End);
        Assert.Equal(900, slices[2].End);
    }

    [Fact]
    public void ComputeSliceBoundaries_FallsBackToFixedCutWhenNoSilence()
    {
        // 700s 目標 300s：0→300 (剩 400 > 360) → 300→600 (剩 100 <= 360) → 600→700
        var slices = AudioSlicer.ComputeSliceBoundaries(700, [], targetSliceSeconds: 300, searchWindowSeconds: 45);

        Assert.Equal(3, slices.Count);
        Assert.Equal(300, slices[0].End);
        Assert.Contains("固定時間", slices[0].CutReason);
        Assert.Equal(600, slices[1].End);
        Assert.Equal(700, slices[2].End);
    }

    [Fact]
    public void ComputeSliceBoundaries_MergesShortTailWithin120PercentRule()
    {
        // 650s 目標 300s：0→300 後剩 350s <= 360s (1.2x)，直接併入結尾段避免產生碎段
        var slices = AudioSlicer.ComputeSliceBoundaries(650, [], targetSliceSeconds: 300, searchWindowSeconds: 45);
        Assert.Equal(2, slices.Count);
        Assert.Equal(300, slices[0].End);
        Assert.Equal(650, slices[1].End);
    }

    [Fact]
    public void ToSrt_FormatsStandardTimestampsWithSpeakerAndUtf8Bom()
    {
        var segments = new List<TranscriptSegment>
        {
            new() { Start = "00:05", Speaker = "王志明", Text = "請購單改為三層簽核。" },
            new() { Start = "01:12", Speaker = "林佩君", Text = "好的，我記錄下來。" }
        };

        var srt = SubtitleExporter.ToSrt(segments, includeSpeaker: true);
        Assert.Contains("00:00:05,000 -->", srt);
        Assert.Contains("[王志明] 請購單改為三層簽核。", srt);
        Assert.Contains("00:01:12,000 -->", srt);
        Assert.Contains("[林佩君] 好的，我記錄下來。", srt);

        var bytes = SubtitleExporter.WithUtf8Bom(srt);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
    }
}
