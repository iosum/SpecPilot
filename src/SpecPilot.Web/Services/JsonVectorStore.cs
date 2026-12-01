using System.Numerics.Tensors;
using System.Text.Json;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// 本機 JSON 向量儲存（Vector Store）：
/// - 將切塊後的段落呼叫 IEmbeddingGenerator 轉成向量，存進 App_Data/vector-index.json
/// - 搜尋時使用 .NET 內建 SIMD 加速的 TensorPrimitives.CosineSimilarity 計算相似度，取 Top-K
/// - 刻意只索引「最新版本」文件（自動略過已被取代的 M03v1），避免問答撈到過期規則
/// </summary>
public sealed class JsonVectorStore
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embedder;
    private readonly DemoDataRepository _repo;
    private readonly DocumentChunker _chunker;
    private readonly IConfiguration _config;
    private readonly string _indexPath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private VectorIndexFile? _index;

    public VectorIndexFile? CurrentIndex => _index;
    public bool IsReady => _index is { Chunks.Count: > 0 };

    public JsonVectorStore(
        IEmbeddingGenerator<string, Embedding<float>> embedder,
        DemoDataRepository repo,
        DocumentChunker chunker,
        IConfiguration config,
        IWebHostEnvironment env)
    {
        _embedder = embedder;
        _repo = repo;
        _chunker = chunker;
        _config = config;
        _indexPath = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["Rag:IndexPath"] ?? "App_Data/vector-index.json"));
        TryLoadFromDisk();
    }

    private void TryLoadFromDisk()
    {
        if (!File.Exists(_indexPath)) return;
        try
        {
            _index = JsonSerializer.Deserialize<VectorIndexFile>(File.ReadAllText(_indexPath));
        }
        catch
        {
            _index = null;
        }
    }

    /// <summary>重新對所有「最新版本」示範文件進行切塊、產生向量並寫入本機 JSON。</summary>
    public async Task<VectorIndexFile> BuildIndexAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var chunks = new List<DocumentChunk>();
            var indexedIds = new List<string>();
            var skippedIds = new List<string>();

            foreach (var doc in _repo.Documents)
            {
                if (doc.SupersededBy is not null)
                {
                    skippedIds.Add(doc.Id);
                    continue;
                }
                indexedIds.Add(doc.Id);
                chunks.AddRange(_chunker.Chunk(doc));
            }

            // 一次批次呼叫 Embedding API（比逐段呼叫快很多）
            var embeddings = await _embedder.GenerateAsync(chunks.Select(c => c.Content), cancellationToken: ct);
            for (var i = 0; i < chunks.Count; i++)
                chunks[i].Embedding = embeddings[i].Vector.ToArray();

            var provider = _config["AI:Provider"] ?? "Gemini";
            var model = $"{provider} / {_config[$"AI:{provider}:EmbeddingModel"]}";
            var index = new VectorIndexFile
            {
                EmbeddingModel = model,
                Dimensions = chunks.FirstOrDefault()?.Embedding.Length ?? 0,
                BuiltAt = DateTimeOffset.Now,
                IndexedDocIds = indexedIds,
                SkippedSupersededDocIds = skippedIds,
                Chunks = chunks,
            };

            Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
            await File.WriteAllTextAsync(_indexPath, JsonSerializer.Serialize(index), ct);
            _index = index;
            return index;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>確保索引已存在（若尚未建立就自動建立一次）。</summary>
    public async Task<VectorIndexFile> EnsureIndexedAsync(CancellationToken ct = default) =>
        IsReady ? _index! : await BuildIndexAsync(ct);

    /// <summary>
    /// 增量更新單筆向量（Upsert）：只對這 1 筆新內容呼叫 Embedding API 並追加進 vector-index.json，
    /// 不需要整包重建索引，下一秒 RAG 就能立刻搜到！
    /// </summary>
    public async Task<int> UpsertChunkAsync(DocumentChunk chunk, CancellationToken ct = default)
    {
        await EnsureIndexedAsync(ct);
        var vec = (await _embedder.GenerateVectorAsync(chunk.Content, cancellationToken: ct)).ToArray();
        chunk.Embedding = vec;
        chunk.IsSuspicious = DocumentChunker.ContainsInjection(chunk.Content);

        await _lock.WaitAsync(ct);
        try
        {
            _index!.Chunks.RemoveAll(c => c.Id.Equals(chunk.Id, StringComparison.OrdinalIgnoreCase));
            _index.Chunks.Add(chunk);
            if (!_index.IndexedDocIds.Contains(chunk.DocId))
                _index.IndexedDocIds.Add(chunk.DocId);
            _index.BuiltAt = DateTimeOffset.Now;
            Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
            await File.WriteAllTextAsync(_indexPath, JsonSerializer.Serialize(_index), ct);
            return _index.Chunks.Count;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>用 Cosine 相似度在所有段落中找出最相近的 Top-K。</summary>
    public IReadOnlyList<RetrievedChunk> Search(ReadOnlySpan<float> queryVector, int topK = 5)
    {
        if (_index is null || _index.Chunks.Count == 0) return [];

        var scored = new List<(DocumentChunk Chunk, float Score)>(_index.Chunks.Count);
        foreach (var chunk in _index.Chunks)
        {
            if (chunk.Embedding.Length != queryVector.Length) continue;
            var score = TensorPrimitives.CosineSimilarity(queryVector, chunk.Embedding);
            scored.Add((chunk, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select((x, idx) => new RetrievedChunk(idx + 1, x.Chunk, x.Score))
            .ToList();
    }
}
