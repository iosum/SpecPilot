using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// F18 會議錄音轉文字（STT + 說話者辨識 + FFmpeg 長音訊靜音點切片平行處理）：
/// - 短音訊：直接送 Gemini 原生多模態 API（inline_data + responseSchema）
/// - 長音訊（超過門檻或強制切片）：先透過 AudioSlicer 壓縮並依靜音點切片 → 平行轉錄 → 時間戳記平移合併
/// </summary>
public sealed class AudioTranscriber(
    IHttpClientFactory httpClientFactory,
    AudioSlicer slicer,
    DemoDataRepository repo,
    UsageTracker usageTracker,
    IConfiguration config,
    IWebHostEnvironment env)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    public IReadOnlyList<string> ConfiguredGlossaryTerms =>
        config.GetSection("DemoData:GlossaryTerms").Get<string[]>() ?? [];

    public int AutoSliceThresholdSeconds => config.GetValue("Audio:AutoSliceThresholdSeconds", 360);
    public int DefaultTargetSliceSeconds => config.GetValue("Audio:TargetSliceSeconds", 300);
    public int MaxParallelSlices => config.GetValue("Audio:MaxParallelSlices", 3);

    /// <summary>
    /// 智慧長短音訊轉錄：超過門檻（預設 6 分鐘）或 forceSlice=true 時自動走 FFmpeg 靜音點切片 ＋ 平行轉錄 ＋ 時間平移合併。
    /// </summary>
    public async Task<TranscriptionResult> TranscribeLongAwareAsync(
        byte[] audioBytes,
        string mediaType,
        string fileExtension = ".mp3",
        bool useVocabularyHints = true,
        string? customHints = null,
        string? goldenPlainText = null,
        bool forceSlice = false,
        int? targetSliceSeconds = null,
        Action<int, int, AudioSliceDetail>? onSliceCompleted = null,
        CancellationToken ct = default)
    {
        var duration = await slicer.GetDurationSecondsAsync(audioBytes, fileExtension, ct);
        var shouldSlice = forceSlice || duration > AutoSliceThresholdSeconds || audioBytes.Length > 10 * 1024 * 1024;

        if (!shouldSlice)
            return await TranscribeAsync(audioBytes, mediaType, useVocabularyHints, customHints, goldenPlainText, ct);

        var swTotal = Stopwatch.StartNew();
        var sliceLen = targetSliceSeconds ?? DefaultTargetSliceSeconds;
        var sliced = await slicer.CompressAndSliceAsync(audioBytes, fileExtension, sliceLen, ct: ct);

        // 平行轉錄各段，使用 SemaphoreSlim 控制併發數，避免同時打爆 API Rate Limit
        var sem = new SemaphoreSlim(MaxParallelSlices);
        var sliceResults = new (AudioSliceDetail Detail, List<TranscriptSegment> Segments)[sliced.Slices.Count];
        var doneCount = 0;

        var tasks = sliced.Slices.Select(async (item, i) =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var single = await TranscribeAsync(
                    item.Bytes, "audio/mp3", useVocabularyHints, customHints, goldenPlainText: null, ct);

                // 時間戳記平移（Timestamp Offset）：加上這一段在原錄音中的起點秒數！
                var shifted = single.Segments.Select(seg => new TranscriptSegment
                {
                    Start = TranscriptSegment.FormatSeconds(item.Detail.StartSeconds + seg.StartSeconds),
                    Speaker = seg.Speaker,
                    Text = seg.Text
                }).ToList();

                var detail = item.Detail with
                {
                    SegmentCount = shifted.Count,
                    InputTokens = single.InputTokens,
                    OutputTokens = single.OutputTokens,
                    Elapsed = single.Elapsed,
                    Model = single.Model
                };
                sliceResults[i] = (detail, shifted);
                var done = Interlocked.Increment(ref doneCount);
                onSliceCompleted?.Invoke(done, sliced.Slices.Count, detail);
            }
            catch (Exception ex)
            {
                var failed = item.Detail with { Error = ex.Message };
                sliceResults[i] = (failed, []);
                var done = Interlocked.Increment(ref doneCount);
                onSliceCompleted?.Invoke(done, sliced.Slices.Count, failed);
            }
            finally
            {
                sem.Release();
            }
        });
        await Task.WhenAll(tasks);
        swTotal.Stop();

        var mergedSegments = sliceResults.SelectMany(x => x.Segments).ToList();
        var finalDetails = sliceResults.Select(x => x.Detail).ToList();
        var finalPlan = sliced.Plan with { Slices = finalDetails };

        var formatted = FormatSegments(mergedSegments);
        var plainHypothesis = string.Join("", mergedSegments.Select(s => s.Text));
        var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenPlainText, plainHypothesis);

        var totalIn = finalDetails.Sum(d => d.InputTokens ?? 0);
        var totalOut = finalDetails.Sum(d => d.OutputTokens ?? 0);
        var modelUsed = finalDetails.Select(d => d.Model).FirstOrDefault(m => m is not null) ?? "Gemini";

        return new TranscriptionResult(
            Model: $"{modelUsed}（FFmpeg 切片 ×{finalDetails.Count}・平行 {MaxParallelSlices}）",
            Segments: mergedSegments,
            FormattedTranscript: formatted,
            Cer: cer,
            EditDistance: dist,
            ReferenceLength: refLen,
            InputTokens: totalIn,
            OutputTokens: totalOut,
            Elapsed: swTotal.Elapsed,
            SlicePlan: finalPlan);
    }

    public async Task<TranscriptionResult> TranscribeAsync(
        byte[] audioBytes,
        string mediaType,
        bool useVocabularyHints = true,
        string? customHints = null,
        string? goldenPlainText = null,
        CancellationToken ct = default)
    {
        var section = config.GetSection("AI:Gemini");
        var keyName = section["ApiKeyEnv"] ?? "GEMINI_API_KEY";
        var apiKey = Environment.GetEnvironmentVariable(keyName)
                     ?? throw new InvalidOperationException($"找不到環境變數 {keyName}，請先設定 Gemini API Key。");

        var systemPrompt = await File.ReadAllTextAsync(
            Path.Combine(env.ContentRootPath, "Prompts", "audio-transcribe.md"), ct);

        var promptBuilder = new StringBuilder(systemPrompt);
        if (useVocabularyHints)
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("【專案成員與常見專有名詞提示（來自 appsettings.json 熱詞表，供校正人名與英文術語參考）】");
            promptBuilder.AppendLine($"- 專案成員：{string.Join("、", repo.ProjectMembers)}");
            if (ConfiguredGlossaryTerms.Count > 0)
                promptBuilder.AppendLine($"- 常見術語：{string.Join("、", ConfiguredGlossaryTerms)}");
            if (!string.IsNullOrWhiteSpace(customHints))
                promptBuilder.AppendLine($"- 補充提示：{customHints}");
        }

        var requestBody = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = promptBuilder.ToString() },
                        new { inline_data = new { mime_type = NormalizeAudioMime(mediaType), data = Convert.ToBase64String(audioBytes) } }
                    }
                }
            },
            generationConfig = new
            {
                temperature = 0,
                responseMimeType = "application/json",
                responseSchema = new
                {
                    type = "ARRAY",
                    items = new
                    {
                        type = "OBJECT",
                        properties = new
                        {
                            start = new { type = "STRING", description = "開始時間 mm:ss" },
                            speaker = new { type = "STRING", description = "說話者姓名或代號" },
                            text = new { type = "STRING", description = "發言內容（繁體中文，保留英文術語）" }
                        },
                        required = new[] { "start", "speaker", "text" }
                    }
                }
            }
        };

        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(requestBody));

        var models = new List<string> { section["Model"] ?? "gemini-3-flash-preview" };
        models.AddRange(section.GetSection("FallbackModels").Get<string[]>() ?? []);
        var uniqueModels = models.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();

        var http = httpClientFactory.CreateClient("GeminiAudio");
        Exception? lastError = null;

        foreach (var model in uniqueModels)
        {
            // 單一模型最多嘗試 2 次（遇單次 60 秒逾時自動重試一次，避免單段卡住拖垮整個長音訊）
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var sw = Stopwatch.StartNew();
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent");
                req.Headers.Add("x-goog-api-key", apiKey);
                req.Content = new ByteArrayContent(payloadBytes);
                req.Content.Headers.ContentType = new("application/json");

                HttpResponseMessage resp;
                try
                {
                    using var perCallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    perCallCts.CancelAfter(TimeSpan.FromSeconds(60));
                    resp = await http.SendAsync(req, perCallCts.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    lastError = new TimeoutException($"模型 {model} 單段轉錄逾時（60 秒）");
                    continue;
                }

                using (resp)
                {
                    sw.Stop();

                    if (resp.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                    {
                        lastError = new HttpRequestException($"模型 {model} 暫時不可用（{(int)resp.StatusCode} {resp.StatusCode}）");
                        break; // 直接切下一個備援模型
                    }

                    var rawJson = await resp.Content.ReadAsStringAsync(ct);
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException($"Gemini 音訊 API 錯誤（{(int)resp.StatusCode}）：{rawJson}");

                    using var doc = JsonDocument.Parse(rawJson);
                    var textJson = doc.RootElement
                        .GetProperty("candidates")[0]
                        .GetProperty("content")
                        .GetProperty("parts")[0]
                        .GetProperty("text")
                        .GetString() ?? "[]";

                    var segments = JsonSerializer.Deserialize<List<TranscriptSegment>>(textJson, JsonOpts) ?? [];
                    long? inTok = null, outTok = null;
                    if (doc.RootElement.TryGetProperty("usageMetadata", out var usage))
                    {
                        if (usage.TryGetProperty("promptTokenCount", out var pt)) inTok = pt.GetInt64();
                        if (usage.TryGetProperty("candidatesTokenCount", out var ctTok)) outTok = ctTok.GetInt64();
                    }

                    var formatted = FormatSegments(segments);
                    var plainHypothesis = string.Join("", segments.Select(s => s.Text));
                    var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenPlainText, plainHypothesis);
                    var estAudioSec = segments.Count > 0 ? segments.Max(s => s.StartSeconds) + 5 : 0;
                    usageTracker.Record(
                        category: "AudioSTT",
                        model: model,
                        inputTokens: inTok ?? 0,
                        outputTokens: outTok ?? 0,
                        elapsedMs: sw.ElapsedMilliseconds,
                        succeeded: true,
                        usedFallback: model != models[0],
                        statusNote: $"轉錄 {segments.Count} 段發言",
                        audioSeconds: estAudioSec);

                    return new TranscriptionResult(
                        Model: $"Gemini / {model}",
                        Segments: segments,
                        FormattedTranscript: formatted,
                        Cer: cer,
                        EditDistance: dist,
                        ReferenceLength: refLen,
                        InputTokens: inTok,
                        OutputTokens: outTok,
                        Elapsed: sw.Elapsed);
                }
            }
        }

        throw lastError ?? new InvalidOperationException("所有 Gemini 模型目前都暫時不可用。");
    }

    public static string FormatSegments(IEnumerable<TranscriptSegment> segments) =>
        string.Join("\n", segments.Select(s => $"[{s.Start}] {s.Speaker}：{s.Text}"));

    /// <summary>去除 [U01 00:00] 張家豪： 前綴，只留純發言文字，方便公平計算語音辨識 CER。</summary>
    public static string ExtractGoldenSpeechOnly(string formattedGolden) =>
        string.Join("", formattedGolden.Replace("\r", "").Split('\n')
            .Select(line =>
            {
                var colon = line.IndexOf('：');
                return colon >= 0 ? line[(colon + 1)..] : line;
            }));

    private static string NormalizeAudioMime(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "audio/mpeg" or "audio/mp3" => "audio/mp3",
        "audio/wav" or "audio/x-wav" => "audio/wav",
        "audio/mp4" or "audio/m4a" or "audio/x-m4a" => "audio/mp4",
        "audio/ogg" => "audio/ogg",
        _ => "audio/mp3",
    };
}
