using System.Text.RegularExpressions;

namespace SpecPilot.Web.Services;

/// <summary>文字比對與 OCR 錯誤率（CER）計算工具。</summary>
public static partial class TextMatch
{
    [GeneratedRegex(@"[\s\*#>|「」『』""'`，,。\.、：:；;！!？?（）()\-—…\[\]→•·]")]
    private static partial Regex Noise();

    [GeneratedRegex(@"(?<=[\u4e00-\u9fff])\s+(?=[\u4e00-\u9fff])")]
    private static partial Regex CjkInnerSpaces();

    public static string Normalize(string? s) => string.IsNullOrEmpty(s) ? "" : Noise().Replace(s, "");

    /// <summary>移除中文字之間多餘的空白（傳統 OCR 常會在每個中文字中間插入空白），保留英文與數字旁的空白。</summary>
    public static string CleanCjkSpaces(string? s) => string.IsNullOrEmpty(s) ? "" : CjkInnerSpaces().Replace(s, "");

    /// <summary>兩段文字是否在講同一段內容（互相包含，或字元重疊度夠高）。</summary>
    public static bool Overlaps(string? a, string? b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 || y.Length == 0) return false;
        return x.Contains(y) || y.Contains(x) || Similarity(x, y) >= 0.5;
    }

    /// <summary>以「相鄰兩字」為單位的 Jaccard 相似度，0～1。</summary>
    public static double Similarity(string? a, string? b)
    {
        var x = Bigrams(Normalize(a));
        var y = Bigrams(Normalize(b));
        if (x.Count == 0 || y.Count == 0) return 0;
        var inter = x.Intersect(y).Count();
        return (double)inter / (x.Count + y.Count - inter);
    }

    /// <summary>
    /// 計算字元錯誤率（CER, Character Error Rate）= 編輯距離 / 標準文字長度。
    /// 兩邊先去掉空白與標點，只比較實質文字內容；0% 代表完全正確，越低越好。
    /// </summary>
    public static (double? Cer, int? EditDistance, int? ReferenceLength) CharacterErrorRate(string? reference, string hypothesis)
    {
        if (string.IsNullOrEmpty(reference)) return (null, null, null);
        var r = Normalize(reference);
        var h = Normalize(hypothesis);
        if (r.Length == 0) return (null, null, null);
        var dist = LevenshteinDistance(r, h);
        return ((double)dist / r.Length, dist, r.Length);
    }

    /// <summary>Levenshtein 編輯距離：把字串 a 變成 b 最少需要幾次「新增、刪除、替換」字元。</summary>
    public static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[b.Length];
    }

    private static HashSet<string> Bigrams(string s)
    {
        var set = new HashSet<string>();
        for (var i = 0; i < s.Length - 1; i++) set.Add(s.Substring(i, 2));
        return set;
    }
}
