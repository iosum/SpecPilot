using SpecPilot.Web.Services;

namespace SpecPilot.Tests;

/// <summary>F19 LCS 逐行差異演算法與 F17/F18 Levenshtein CER 錯誤率單元測試。</summary>
public sealed class VersionDiffAndTextMatchTests
{
    [Fact]
    public void ComputeLineDiff_DetectsSameDeletedAndAddedLines()
    {
        var oldText = "第一行\n舊金額：5 萬元\n最後一行";
        var newText = "第一行\n新金額：10 萬元\n補充條款\n最後一行";

        var lines = VersionDiffService.ComputeLineDiff(oldText, newText);

        Assert.Equal(2, lines.Count(l => l.Kind == "same"));
        Assert.Single(lines, l => l.Kind == "del" && l.Text == "舊金額：5 萬元");
        Assert.Contains(lines, l => l.Kind == "add" && l.Text == "新金額：10 萬元");
        Assert.Contains(lines, l => l.Kind == "add" && l.Text == "補充條款");
    }

    [Fact]
    public void CharacterErrorRate_IdenticalIgnoringPunctuation_IsZero()
    {
        var (cer, dist, refLen) = TextMatch.CharacterErrorRate("一般請購：兩層簽核！", "一般請購 兩層簽核");
        Assert.Equal(0, dist);
        Assert.Equal(0.0, cer);
        Assert.Equal(8, refLen);
    }

    [Fact]
    public void CharacterErrorRate_OneCharWrongOutOfFour_Is25Percent()
    {
        var (cer, dist, refLen) = TextMatch.CharacterErrorRate("採購簽核", "採購審核");
        Assert.Equal(1, dist);
        Assert.Equal(4, refLen);
        Assert.Equal(0.25, cer);
    }
}
