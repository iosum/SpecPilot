using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 兩件事：
/// 1. 程式驗證（防幻覺）：引用的原文存在嗎？提出者是專案成員嗎？
/// 2. Eval：跟標準答案比對，算出召回率與精確率。
/// </summary>
public sealed class GoldenEvaluator(DemoDataRepository repo)
{
    public (IReadOnlyList<VerifiedRequirement> Verified, EvaluationReport Report) Evaluate(DemoDocument doc, ExtractionResult result)
    {
        var family = DemoDataRepository.Family(doc.Id);
        var expected = repo.GoldenRequirements
            .Where(g => g.Sources.Any(s => DemoDataRepository.Family(s.Doc) == family))
            .ToList();
        var nonRequirements = repo.NonRequirements.Where(n => DemoDataRepository.Family(n.Doc) == family).ToList();
        var normalizedText = TextMatch.Normalize(doc.Text);

        var verified = new List<VerifiedRequirement>();
        var matched = new HashSet<string>();
        var notInGolden = new List<string>();
        var nonRequirementHits = new List<string>();

        foreach (var c in result.Requirements)
        {
            // 驗證 1：引用的原文真的存在嗎？
            var quote = TextMatch.Normalize(c.SourceQuote);
            var quoteFound = quote.Length > 0 && normalizedText.Contains(quote);

            // 驗證 2：提出者是專案成員嗎？（null 代表會議決議）
            var proposer = c.Proposer?.Trim();
            var proposerValid = string.IsNullOrEmpty(proposer) || proposer is "null" or "無"
                                || repo.ProjectMembers.Any(m => proposer.Contains(m));

            // Eval：先用引用原文比對，比不到再用標題相似度
            var hit = expected.FirstOrDefault(g => g.Sources
                          .Where(s => DemoDataRepository.Family(s.Doc) == family)
                          .Any(s => TextMatch.Overlaps(c.SourceQuote, s.Quote)))
                      ?? expected.FirstOrDefault(g => TextMatch.Similarity(c.Title, g.Title) >= 0.4);

            if (hit is not null) matched.Add(hit.Id);
            else notInGolden.Add(c.Title);

            foreach (var n in nonRequirements.Where(n => TextMatch.Overlaps(c.SourceQuote, n.Quote)))
                nonRequirementHits.Add($"{c.Title}（應排除：{n.Reason}）");

            verified.Add(new VerifiedRequirement(c, quoteFound, proposerValid, hit?.Id));
        }

        var report = new EvaluationReport(
            ExpectedIds: expected.Select(g => g.Id).ToList(),
            MatchedIds: matched.Order().ToList(),
            MissedIds: expected.Select(g => g.Id).Where(id => !matched.Contains(id)).ToList(),
            Extracted: result.Requirements.Count,
            CorrectExtracted: verified.Count(v => v.MatchedGoldenId is not null),
            NotInGolden: notInGolden,
            NonRequirementHits: nonRequirementHits);
        return (verified, report);
    }
}
