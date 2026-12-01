using System.Numerics.Tensors;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 需求庫（本機 JSON：App_Data/requirements-store.json）。
/// 保存經過人工確認的正式需求與它們的向量，供 F6 重複／變更偵測比對使用。
/// </summary>
public sealed class RequirementStore
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embedder;
    private readonly DemoDataRepository _repo;
    private readonly IConfiguration _config;
    private readonly string _storePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private RequirementStoreFile _data = new();

    public IReadOnlyList<StoredRequirement> Requirements => _data.Requirements;
    public DateTimeOffset UpdatedAt => _data.UpdatedAt;

    public RequirementStore(
        IEmbeddingGenerator<string, Embedding<float>> embedder,
        DemoDataRepository repo,
        IConfiguration config,
        IWebHostEnvironment env)
    {
        _embedder = embedder;
        _repo = repo;
        _config = config;
        _storePath = Path.GetFullPath(Path.Combine(env.ContentRootPath, "App_Data", "requirements-store.json"));
        TryLoad();
    }

    private void TryLoad()
    {
        if (!File.Exists(_storePath)) return;
        try
        {
            _data = JsonSerializer.Deserialize<RequirementStoreFile>(File.ReadAllText(_storePath)) ?? new();
        }
        catch
        {
            _data = new();
        }
    }

    /// <summary>
    /// 載入前置示範需求（例如只載入 M01 + M02 的 10 條需求 REQ-001～REQ-010），
    /// 方便立即測試 M03（重複偵測 REQ-002）與 M05（衝突偵測 REQ-005）。
    /// </summary>
    public async Task<int> SeedFromBaselineAsync(string[]? docIds = null, CancellationToken ct = default)
    {
        var allowed = (docIds ?? ["M01", "M02"]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseline = _repo.GoldenRequirements
            .Where(g => g.Sources.Count > 0 && allowed.Contains(g.Sources[0].Doc))
            .ToList();

        var texts = baseline.Select(g => g.Title).ToList();
        var embeddings = await _embedder.GenerateAsync(texts, cancellationToken: ct);

        await _lock.WaitAsync(ct);
        try
        {
            var provider = _config["AI:Provider"] ?? "Gemini";
            _data = new RequirementStoreFile
            {
                EmbeddingModel = $"{provider} / {_config[$"AI:{provider}:EmbeddingModel"]}",
                UpdatedAt = DateTimeOffset.Now,
                Requirements = baseline.Select((g, i) => new StoredRequirement
                {
                    Id = g.Id,
                    Title = g.Title,
                    Description = g.Title,
                    Proposer = g.Proposer,
                    Status = g.Status,
                    Sources = g.Sources
                        .Where(s => allowed.Contains(s.Doc))
                        .Select(s => new RequirementSourceRef { DocId = s.Doc, Quote = s.Quote ?? "" })
                        .ToList(),
                    Embedding = embeddings[i].Vector.ToArray()
                }).ToList()
            };
            await SaveAsync(ct);
            return _data.Requirements.Count;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            _data = new RequirementStoreFile { UpdatedAt = DateTimeOffset.Now };
            await SaveAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>用 Cosine 相似度在既有需求庫中找出最相近的 Top-K。</summary>
    public IReadOnlyList<SimilarRequirementMatch> FindSimilar(ReadOnlySpan<float> queryVector, int topK = 3)
    {
        var scored = new List<SimilarRequirementMatch>(_data.Requirements.Count);
        foreach (var r in _data.Requirements)
        {
            if (r.Embedding.Length != queryVector.Length) continue;
            var score = TensorPrimitives.CosineSimilarity(queryVector, r.Embedding);
            scored.Add(new SimilarRequirementMatch(r.Id, r.Title, score));
        }
        return scored.OrderByDescending(x => x.Score).Take(topK).ToList();
    }

    /// <summary>確認入庫為一條全新需求。</summary>
    public async Task<StoredRequirement> AddNewAsync(CandidateRequirement candidate, string sourceDocId, CancellationToken ct = default)
    {
        var vec = (await _embedder.GenerateVectorAsync($"{candidate.Title}：{candidate.Description}", cancellationToken: ct)).ToArray();

        await _lock.WaitAsync(ct);
        try
        {
            var nextNum = _data.Requirements
                .Select(r => int.TryParse(r.Id.Replace("REQ-", ""), out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max() + 1;

            var stored = new StoredRequirement
            {
                Id = $"REQ-{nextNum:000}",
                Title = candidate.Title,
                Description = candidate.Description,
                Proposer = candidate.Proposer,
                Status = "confirmed",
                Sources = [new RequirementSourceRef { DocId = sourceDocId, Quote = candidate.SourceQuote }],
                Embedding = vec,
            };
            _data.Requirements.Add(stored);
            _data.UpdatedAt = DateTimeOffset.Now;
            await SaveAsync(ct);
            return stored;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>合併重複需求：不新建編號，將新來源與補充描述合併到既有需求。</summary>
    public async Task<StoredRequirement?> MergeIntoExistingAsync(
        string existingId, CandidateRequirement candidate, string sourceDocId, string reason, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var target = _data.Requirements.FirstOrDefault(r => r.Id.Equals(existingId, StringComparison.OrdinalIgnoreCase));
            if (target is null) return null;

            target.Sources.Add(new RequirementSourceRef { DocId = sourceDocId, Quote = candidate.SourceQuote });
            if (!string.IsNullOrWhiteSpace(candidate.Description) && !target.Description.Contains(candidate.Description))
                target.Description = $"{target.Description}\n（{sourceDocId} 補充）{candidate.Description}";
            target.History.Add(new RequirementChangeLog
            {
                ChangeType = "merge",
                Summary = $"合併重複需求「{candidate.Title}」：{reason}",
                SourceDocId = sourceDocId
            });
            _data.UpdatedAt = DateTimeOffset.Now;
            await SaveAsync(ct);
            return target;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>記錄需求變更：新建變更後的需求，並於舊需求留下變更歷史紀錄。</summary>
    public async Task<StoredRequirement?> RecordChangeAsync(
        string existingId, CandidateRequirement candidate, string sourceDocId, string reason, CancellationToken ct = default)
    {
        var added = await AddNewAsync(candidate, sourceDocId, ct);

        await _lock.WaitAsync(ct);
        try
        {
            var oldReq = _data.Requirements.FirstOrDefault(r => r.Id.Equals(existingId, StringComparison.OrdinalIgnoreCase));
            if (oldReq is not null)
            {
                oldReq.History.Add(new RequirementChangeLog
                {
                    ChangeType = "conflict",
                    Summary = $"被 {added.Id}（{candidate.Title}）變更／擴充：{reason}",
                    RelatedRequirementId = added.Id,
                    SourceDocId = sourceDocId
                });
            }
            added.History.Add(new RequirementChangeLog
            {
                ChangeType = "conflict",
                Summary = $"變更自既有需求 {existingId}：{reason}",
                RelatedRequirementId = existingId,
                SourceDocId = sourceDocId
            });
            _data.UpdatedAt = DateTimeOffset.Now;
            await SaveAsync(ct);
            return added;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_storePath)!);
        await File.WriteAllTextAsync(_storePath, JsonSerializer.Serialize(_data), ct);
    }
}
