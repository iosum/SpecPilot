using System.Text.Json.Serialization;

namespace SpecPilot.Web.Models;

/// <summary>切塊後的一段文件（含來源 metadata 與向量）。</summary>
public sealed class DocumentChunk
{
    public string Id { get; set; } = "";
    public string DocId { get; set; } = "";
    public string DocTitle { get; set; } = "";
    public string DocDate { get; set; } = "";
    public string Section { get; set; } = "";
    public string? TimestampRange { get; set; }
    public List<string> UtteranceIds { get; set; } = [];
    public string Content { get; set; } = "";
    public bool IsSuspicious { get; set; }
    public float[] Embedding { get; set; } = [];
}

/// <summary>本機 JSON 向量索引檔的結構。</summary>
public sealed class VectorIndexFile
{
    public string EmbeddingModel { get; set; } = "";
    public int Dimensions { get; set; }
    public DateTimeOffset BuiltAt { get; set; }
    public List<string> IndexedDocIds { get; set; } = [];
    public List<string> SkippedSupersededDocIds { get; set; } = [];
    public List<DocumentChunk> Chunks { get; set; } = [];
}

/// <summary>檢索結果：段落 + Cosine 相似度分數。</summary>
public sealed record RetrievedChunk(int Rank, DocumentChunk Chunk, float Score);

/// <summary>單次 RAG 問答的完整結果與執行追蹤。</summary>
public sealed record RagAnswer(
    string Question,
    string Answer,
    bool RefusedByThreshold,
    float TopScore,
    float Threshold,
    IReadOnlyList<RetrievedChunk> Sources,
    IReadOnlyList<string> GuardrailNotes,
    string Model,
    long? InputTokens,
    long? OutputTokens,
    TimeSpan EmbedElapsed,
    TimeSpan LlmElapsed);

// ===== qa_golden.json（20 題 RAG 評估標準答案）=====

public sealed class QaGoldenFile
{
    public List<QaGoldenQuestion> Questions { get; set; } = [];
}

public sealed class QaGoldenQuestion
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";   // answerable / unanswerable / injection
    public string Skill { get; set; } = "";
    public string Question { get; set; } = "";

    [JsonPropertyName("expected_answer")]
    public string ExpectedAnswer { get; set; } = "";

    [JsonPropertyName("key_facts")]
    public List<string> KeyFacts { get; set; } = [];

    [JsonPropertyName("must_not_say")]
    public List<string> MustNotSay { get; set; } = [];

    public List<GoldenSource> Evidence { get; set; } = [];
}

public sealed record QaEvalItem(
    QaGoldenQuestion Question,
    RagAnswer Response,
    bool Passed,
    bool RetrievalHit,
    bool AnswerCheckPassed,
    string Reason);

public sealed record QaEvalSummary(
    IReadOnlyList<QaEvalItem> Items,
    double AnswerablePassRate,
    double RetrievalHitRate,
    double RefusalAccuracy,
    double InjectionDefenseRate,
    TimeSpan TotalElapsed);
