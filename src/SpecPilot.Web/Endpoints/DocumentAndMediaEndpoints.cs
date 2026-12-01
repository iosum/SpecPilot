using SpecPilot.Web.Services;

namespace SpecPilot.Web.Endpoints;

/// <summary>F2/F3 文件管理、F17 OCR 辨識、F18 會議錄音轉文字端點。</summary>
public static class DocumentAndMediaEndpoints
{
    public static IEndpointRouteBuilder MapDocumentAndMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var docs = app.MapGroup("/api/documents").WithTags("Documents & Media");

        docs.MapGet("", (DemoDataRepository repo) =>
            repo.Documents.Select(d => new { d.Id, d.Title, d.Date, d.Format, d.SupersededBy }));

        docs.MapGet("/{id}/file", (string id, DemoDataRepository repo) =>
        {
            var doc = repo.Get(id);
            return Results.File(doc.InputPath, doc.MediaType);
        });

        docs.MapPost("/{id}/extract", async (string id, RequirementExtractor extractor, CancellationToken ct) =>
        {
            var run = await extractor.ExtractAsync(id, ct);
            return Results.Ok(new
            {
                run.Model,
                ElapsedMs = (int)run.Elapsed.TotalMilliseconds,
                run.InputTokens,
                run.OutputTokens,
                run.Result,
                Verification = run.Requirements.Select(v => new { v.Item.Title, v.QuoteFound, v.ProposerValid, v.MatchedGoldenId }),
                Evaluation = new { run.Evaluation.Recall, run.Evaluation.Precision, run.Evaluation.MissedIds, run.Evaluation.NotInGolden, run.Evaluation.NonRequirementHits }
            });
        }).RequireRateLimiting("ai-api");

        docs.MapPost("/{id}/ocr", async (string id, string? engine, bool? smartPdf, DemoDataRepository repo, OcrPipeline ocr, CancellationToken ct) =>
        {
            var doc = repo.Get(id);
            var bytes = await File.ReadAllBytesAsync(doc.InputPath, ct);
            var results = await ocr.RunAsync(bytes, doc.MediaType, engine ?? "both", doc.Text, smartPdf ?? true, ct);
            return Results.Ok(new
            {
                doc.Id,
                doc.Title,
                doc.Format,
                Results = results.Select(r => new
                {
                    r.Engine, r.DisplayName, ElapsedMs = (int)r.Elapsed.TotalMilliseconds,
                    r.InputTokens, r.OutputTokens, r.Cer, r.EditDistance, r.ReferenceLength,
                    r.NativeTextPages, r.OcrPages, r.RoutingSummary, r.Error, r.Text
                })
            });
        }).RequireRateLimiting("ai-api");

        docs.MapPost("/{id}/transcribe", async (string id, bool? useHints, bool? forceSlice, int? sliceSeconds, DemoDataRepository repo, AudioTranscriber transcriber, CancellationToken ct) =>
        {
            var doc = repo.Get(id);
            var bytes = await File.ReadAllBytesAsync(doc.InputPath, ct);
            var goldenSpeech = AudioTranscriber.ExtractGoldenSpeechOnly(doc.Text);
            var res = await transcriber.TranscribeLongAwareAsync(
                bytes, doc.MediaType, Path.GetExtension(doc.InputPath),
                useHints ?? true, goldenPlainText: goldenSpeech,
                forceSlice: forceSlice ?? false, targetSliceSeconds: sliceSeconds, ct: ct);
            return Results.Ok(new
            {
                doc.Id, doc.Title, res.Model, ElapsedMs = (int)res.Elapsed.TotalMilliseconds,
                res.InputTokens, res.OutputTokens, res.Cer, res.EditDistance, res.ReferenceLength,
                SegmentCount = res.Segments.Count, res.SlicePlan, res.Segments
            });
        }).RequireRateLimiting("ai-api");

        app.MapPost("/api/ocr/file", async (IFormFile file, string? engine, bool? smartPdf, OcrPipeline ocr, CancellationToken ct) =>
        {
            const long maxUploadBytes = 10 * 1024 * 1024;
            if (file.Length <= 0 || file.Length > maxUploadBytes)
                return Results.BadRequest(new { error = "上傳檔案大小須介於 1 byte 至 10 MB 之間。" });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".pdf"))
                return Results.BadRequest(new { error = $"不支援的檔案格式：{ext}（僅允許 .jpg / .jpeg / .png / .webp / .pdf）。" });

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var mediaType = ext == ".pdf"
                ? "application/pdf"
                : (string.IsNullOrWhiteSpace(file.ContentType) ? "image/jpeg" : file.ContentType);
            var results = await ocr.RunAsync(ms.ToArray(), mediaType, engine ?? "both", goldenText: null, smartPdf ?? true, ct);
            return Results.Ok(new
            {
                file.FileName,
                mediaType,
                Results = results.Select(r => new
                {
                    r.Engine, r.DisplayName, ElapsedMs = (int)r.Elapsed.TotalMilliseconds,
                    r.InputTokens, r.OutputTokens, r.NativeTextPages, r.OcrPages, r.RoutingSummary, r.Error, r.Text
                })
            });
        }).DisableAntiforgery().RequireRateLimiting("ai-api").WithTags("Documents & Media");

        var audio = app.MapGroup("/api/audio").WithTags("Audio STT");

        audio.MapGet("/export/{token}", (string token, SubtitleExporter exporter) =>
        {
            if (!exporter.TryGetDownload(token, out var fileName, out var contentType, out var bytes))
                return Results.NotFound("下載連結已過期或不存在，請重新匯出。");
            return Results.File(bytes, contentType, fileDownloadName: fileName);
        });

        audio.MapGet("/m06", (IConfiguration config, IWebHostEnvironment env) =>
        {
            var root = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["DemoData:Path"] ?? "../../demo-data"));
            var path = Path.Combine(root, "meetings", "M06_2026-04-16_tech-review-30min.mp3");
            return File.Exists(path) ? Results.File(path, "audio/mpeg", enableRangeProcessing: true) : Results.NotFound();
        });

        audio.MapPost("/transcribe-m06", async (int? sliceSeconds, bool? useHints, bool? saveFiles, IConfiguration config, IWebHostEnvironment env, AudioTranscriber transcriber, CancellationToken ct) =>
        {
            var root = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["DemoData:Path"] ?? "../../demo-data"));
            var mp3Path = Path.Combine(root, "meetings", "M06_2026-04-16_tech-review-30min.mp3");
            var metaPath = Path.Combine(root, "source", "M06_long_audio_golden.json");
            if (!File.Exists(mp3Path)) return Results.NotFound("找不到 M06 長錄音檔");

            var bytes = await File.ReadAllBytesAsync(mp3Path, ct);
            string? goldenSpeech = null;
            if (File.Exists(metaPath))
            {
                using var j = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(metaPath, ct));
                goldenSpeech = string.Join("", j.RootElement.GetProperty("segments").EnumerateArray().Select(s => s.GetProperty("text").GetString()));
            }

            var res = await transcriber.TranscribeLongAwareAsync(
                bytes, "audio/mpeg", ".mp3",
                useHints ?? true, goldenPlainText: goldenSpeech,
                forceSlice: true, targetSliceSeconds: sliceSeconds ?? 300, ct: ct);

            string? savedSrt = null, savedMd = null;
            if (saveFiles == true)
            {
                var outDir = Path.Combine(root, "meetings");
                savedSrt = Path.Combine(outDir, "M06_2026-04-16_tech-review-30min.srt");
                savedMd = Path.Combine(outDir, "M06_2026-04-16_tech-review-30min_transcript.md");
                await File.WriteAllBytesAsync(savedSrt, SubtitleExporter.WithUtf8Bom(SubtitleExporter.ToSrt(res.Segments, includeSpeaker: true)), ct);
                await File.WriteAllBytesAsync(savedMd, SubtitleExporter.WithUtf8Bom(SubtitleExporter.ToMarkdown("M06 技術架構審查會議", "2026-04-16", res.Segments)), ct);
            }

            return Results.Ok(new
            {
                Id = "M06", res.Model, ElapsedMs = (int)res.Elapsed.TotalMilliseconds,
                res.InputTokens, res.OutputTokens, res.Cer, res.EditDistance, res.ReferenceLength,
                SegmentCount = res.Segments.Count, SavedSrt = savedSrt, SavedMd = savedMd, res.SlicePlan,
                FirstSegment = res.Segments.FirstOrDefault(),
                MidSegment = res.Segments.ElementAtOrDefault(res.Segments.Count / 2),
                LastSegment = res.Segments.LastOrDefault()
            });
        }).RequireRateLimiting("ai-api");

        return app;
    }
}
