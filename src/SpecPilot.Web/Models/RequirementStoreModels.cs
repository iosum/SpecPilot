using System.ComponentModel;

namespace SpecPilot.Web.Models;

// ===== 需求庫（本機 JSON 持久化，對應 F3 正式入庫）=====

public sealed class StoredRequirement
{
    public string Id { get; set; } = "";             // 例如 REQ-001
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Proposer { get; set; }
    public string Status { get; set; } = "confirmed"; // confirmed / pending / superseded
    public List<RequirementSourceRef> Sources { get; set; } = [];
    public List<RequirementChangeLog> History { get; set; } = [];
    public float[] Embedding { get; set; } = [];
}

public sealed class RequirementSourceRef
{
    public string DocId { get; set; } = "";
    public string Quote { get; set; } = "";
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class RequirementChangeLog
{
    public DateTimeOffset ChangedAt { get; set; } = DateTimeOffset.Now;
    public string ChangeType { get; set; } = "";   // conflict / merge
    public string Summary { get; set; } = "";
    public string? RelatedRequirementId { get; set; }
    public string SourceDocId { get; set; } = "";
}

public sealed class RequirementStoreFile
{
    public string EmbeddingModel { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public List<StoredRequirement> Requirements { get; set; } = [];
}

// ===== F6 重複／變更偵測（兩階段：Embedding 粗篩 → LLM 精判）=====

public sealed class ConflictJudgment
{
    [Description("關係類型，只能是 conflict（變更/衝突）、duplicate（重複/補充）或 unrelated（無關）")]
    public string Relation { get; set; } = "unrelated";

    [Description("若為 conflict 或 duplicate，填入最相近的既有需求編號（例如 REQ-005）；若為 unrelated 則為 null")]
    public string? MatchedRequirementId { get; set; }

    [Description("簡明說明判斷理由（1～2 句話，繁體中文）")]
    public string Reason { get; set; } = "";

    [Description("給 PM 的具體行動建議")]
    public string SuggestedAction { get; set; } = "";
}

public sealed record SimilarRequirementMatch(string RequirementId, string Title, float Score);

public sealed record DetectedCandidate(
    CandidateRequirement Candidate,
    string SourceDocId,
    IReadOnlyList<SimilarRequirementMatch> TopSimilar,
    ConflictJudgment Judgment,
    bool CalledLlm,
    string ReviewState = "pending");   // pending / accepted / merged / changed / ignored

// ===== F19 文件版本管理（逐行 Diff + 增量索引 + AI 變更摘要）=====

public sealed record DiffLine(string Kind, string Text); // same / add / del

public sealed class VersionChangeItem
{
    [Description("變更的項目或欄位名稱，例如：附件大小上限、代理期間上限、出席人員")]
    public string Field { get; set; } = "";

    [Description("舊版（v1）的內容")]
    public string Before { get; set; } = "";

    [Description("新版（v2）的內容")]
    public string After { get; set; } = "";

    [Description("這項變更是否影響系統需求（true / false）")]
    public bool AffectsRequirement { get; set; }
}

public sealed class VersionDiffSummary
{
    [Description("一句話總結這次修訂的重點")]
    public string Overview { get; set; } = "";

    [Description("所有實質變更項目清單")]
    public List<VersionChangeItem> Changes { get; set; } = [];
}

public sealed record IncrementalChunkDiff(
    int OldChunkCount,
    int NewChunkCount,
    int UnchangedCount,
    int AddedOrModifiedCount,
    int RemovedCount,
    IReadOnlyList<string> ChangedSections,
    IReadOnlyList<string> UnchangedSections);

public sealed record VersionDiffReport(
    DemoDocument OldDoc,
    DemoDocument NewDoc,
    IReadOnlyList<DiffLine> Lines,
    IncrementalChunkDiff ChunkDiff,
    VersionDiffSummary? AiSummary,
    TimeSpan AiElapsed);
