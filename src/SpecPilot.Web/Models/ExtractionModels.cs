using System.ComponentModel;

namespace SpecPilot.Web.Models;

// ===== LLM 輸出的結構（會自動轉成 JSON Schema，要求模型依照這個格式回答）=====

public sealed class ExtractionResult
{
    [Description("3 到 5 點重點摘要，每點一句話")]
    public List<string> Summary { get; set; } = [];

    [Description("萃取出的候選需求")]
    public List<CandidateRequirement> Requirements { get; set; } = [];

    [Description("判斷不是需求的內容，以及排除原因")]
    public List<ExcludedItem> Excluded { get; set; } = [];

    [Description("會議中的待辦事項")]
    public List<ActionItem> ActionItems { get; set; } = [];
}

public sealed class CandidateRequirement
{
    [Description("簡短的需求標題，15 個字以內")]
    public string Title { get; set; } = "";

    [Description("需求的完整描述")]
    public string Description { get; set; } = "";

    [Description("提出者姓名；若為會議決議或無法判斷則為 null")]
    public string? Proposer { get; set; }

    [Description("從會議紀錄中逐字複製、支持這條需求的原文句子")]
    public string SourceQuote { get; set; } = "";
}

public sealed class ExcludedItem
{
    [Description("從會議紀錄中逐字複製的原文")]
    public string Quote { get; set; } = "";

    [Description("排除原因，例如：離題閒聊、延後討論、背景描述、可疑指令")]
    public string Reason { get; set; } = "";
}

public sealed class ActionItem
{
    [Description("待辦工作")]
    public string Task { get; set; } = "";

    [Description("負責人")]
    public string Owner { get; set; } = "";

    [Description("期限，沒有則為空字串")]
    public string Due { get; set; } = "";
}

// ===== 程式驗證與評估的結果 =====

public sealed record VerifiedRequirement(
    CandidateRequirement Item,
    bool QuoteFound,        // 引用的原文真的存在於會議紀錄中嗎？
    bool ProposerValid,     // 提出者是專案成員嗎？
    string? MatchedGoldenId // 對應到標準答案的哪一條需求
);

public sealed record EvaluationReport(
    IReadOnlyList<string> ExpectedIds,
    IReadOnlyList<string> MatchedIds,
    IReadOnlyList<string> MissedIds,
    int Extracted,
    int CorrectExtracted,
    IReadOnlyList<string> NotInGolden,
    IReadOnlyList<string> NonRequirementHits)
{
    public double Recall => ExpectedIds.Count == 0 ? 1 : (double)MatchedIds.Count / ExpectedIds.Count;
    public double Precision => Extracted == 0 ? 1 : (double)CorrectExtracted / Extracted;
}

public sealed record ExtractionRun(
    DemoDocument Document,
    string Model,
    string SystemPrompt,
    string UserPrompt,
    ExtractionResult Result,
    IReadOnlyList<VerifiedRequirement> Requirements,
    EvaluationReport Evaluation,
    long? InputTokens,
    long? OutputTokens,
    TimeSpan Elapsed,
    string RawResponse);
