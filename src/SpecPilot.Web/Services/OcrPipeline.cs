using System.Diagnostics;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// OCR 執行管線：
/// - 圖片：直接交給 OCR 引擎
/// - PDF（開啟智慧分流時）：逐頁先用 PdfPig 抽原生文字；抽得到就直接用（$0、跳過 OCR），抽不到的掃描頁才轉圖走 OCR
/// </summary>
public sealed class OcrPipeline(IEnumerable<IOcrService> services, PdfImageRenderer pdfRenderer)
{
    /// <summary>正規化後至少有這麼多字元，才視為「原生文字頁」，否則判定為掃描頁交給 OCR。</summary>
    private const int MinNativeTextChars = 20;

    private readonly Dictionary<string, IOcrService> _byEngine =
        services.ToDictionary(s => s.Engine, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IOcrService> Engines => _byEngine.Values;

    /// <summary>執行單一引擎（vision / windows）或並排比較（both）。單一引擎失敗不會影響另一個。</summary>
    public async Task<IReadOnlyList<OcrResult>> RunAsync(
        byte[] fileBytes,
        string mediaType,
        string mode = "both",
        string? goldenText = null,
        bool smartPdfRouting = true,
        CancellationToken ct = default)
    {
        var isPdf = mediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase);
        if (isPdf)
            return await RunPdfAsync(fileBytes, mode, goldenText, smartPdfRouting, ct);

        // 純圖片：沒有原生文字層，直接走 OCR
        return await RunEnginesOnImageAsync(fileBytes, mediaType, mode, goldenText, ct);
    }

    private async Task<IReadOnlyList<OcrResult>> RunPdfAsync(
        byte[] pdfBytes, string mode, string? goldenText, bool smartPdfRouting, CancellationToken ct)
    {
        var swExtract = Stopwatch.StartNew();
        IReadOnlyList<string> nativeTexts = smartPdfRouting
            ? pdfRenderer.ExtractNativeTextPerPage(pdfBytes)
            : [];
        swExtract.Stop();

        var totalPages = nativeTexts.Count;
        var ocrPageIndices = new List<int>();

        if (smartPdfRouting)
        {
            for (var i = 0; i < totalPages; i++)
            {
                if (TextMatch.Normalize(nativeTexts[i]).Length < MinNativeTextChars)
                    ocrPageIndices.Add(i);
            }

            // 全部都是原生文字頁：完全不需要呼叫任何 OCR 引擎（$0、毫秒級）
            if (totalPages > 0 && ocrPageIndices.Count == 0)
            {
                var combined = JoinPages(nativeTexts);
                var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenText, combined);
                var summary = $"全部 {totalPages} 頁皆為原生文字，直接抽字（略過 OCR）";
                return
                [
                    new OcrResult(
                        Engine: "native-pdf",
                        DisplayName: "📄 PDF 原生抽字（PdfPig・免 OCR）",
                        Text: combined,
                        Cer: cer,
                        EditDistance: dist,
                        ReferenceLength: refLen,
                        InputTokens: 0,
                        OutputTokens: 0,
                        Elapsed: swExtract.Elapsed,
                        NativeTextPages: totalPages,
                        OcrPages: 0,
                        RoutingSummary: summary)
                ];
            }
        }

        // 只把「需要 OCR 的掃描頁」轉成 PNG（若關閉智慧分流，則全部轉 PNG）
        Dictionary<int, byte[]> renderedPages;
        if (smartPdfRouting)
        {
            renderedPages = await pdfRenderer.RenderSelectedPagesToPngAsync(pdfBytes, ocrPageIndices, ct);
        }
        else
        {
            var all = await pdfRenderer.RenderPagesToPngAsync(pdfBytes, ct);
            totalPages = all.Count;
            renderedPages = all.Select((bytes, idx) => (idx, bytes)).ToDictionary(x => x.idx, x => x.bytes);
            ocrPageIndices = Enumerable.Range(0, totalPages).ToList();
        }

        var nativeCount = totalPages - ocrPageIndices.Count;
        var ocrCount = ocrPageIndices.Count;
        var routingSummary = !smartPdfRouting
            ? $"已關閉智慧分流：全部 {ocrCount} 頁強制走 OCR"
            : nativeCount == 0
                ? $"偵測為掃描 PDF（原生文字 0 頁）→ {ocrCount} 頁自動切換 OCR"
                : $"混合 PDF：{nativeCount} 頁原生抽字（免 OCR）＋ {ocrCount} 頁掃描走 OCR";

        var targets = ResolveTargets(mode);
        var tasks = targets.Select(async engineName =>
        {
            try
            {
                var svc = _byEngine[engineName];
                var sw = Stopwatch.StartNew();
                var pageTexts = new string[totalPages];
                long inTok = 0, outTok = 0;

                for (var i = 0; i < totalPages; i++)
                {
                    if (renderedPages.TryGetValue(i, out var pngBytes))
                    {
                        var r = await svc.RecognizeAsync(pngBytes, "image/png", goldenText: null, ct);
                        pageTexts[i] = r.Text;
                        inTok += r.InputTokens ?? 0;
                        outTok += r.OutputTokens ?? 0;
                    }
                    else
                    {
                        pageTexts[i] = nativeTexts[i];
                    }
                }
                sw.Stop();

                var combined = JoinPages(pageTexts);
                var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenText, combined);
                return new OcrResult(
                    svc.Engine, svc.DisplayName, combined, cer, dist, refLen,
                    inTok, outTok, sw.Elapsed + swExtract.Elapsed,
                    NativeTextPages: nativeCount, OcrPages: ocrCount, RoutingSummary: routingSummary);
            }
            catch (Exception ex)
            {
                var display = _byEngine.TryGetValue(engineName, out var s) ? s.DisplayName : engineName;
                return new OcrResult(engineName, display, "", null, null, null, null, null, TimeSpan.Zero,
                                     Error: ex.Message, NativeTextPages: nativeCount, OcrPages: ocrCount, RoutingSummary: routingSummary);
            }
        });
        return await Task.WhenAll(tasks);
    }

    private async Task<IReadOnlyList<OcrResult>> RunEnginesOnImageAsync(
        byte[] imageBytes, string mediaType, string mode, string? goldenText, CancellationToken ct)
    {
        var targets = ResolveTargets(mode);
        var tasks = targets.Select(async engineName =>
        {
            try
            {
                var r = await _byEngine[engineName].RecognizeAsync(imageBytes, mediaType, goldenText, ct);
                return r with { OcrPages = 1, RoutingSummary = "圖片檔 → 直接走 OCR" };
            }
            catch (Exception ex)
            {
                var display = _byEngine.TryGetValue(engineName, out var s) ? s.DisplayName : engineName;
                return new OcrResult(engineName, display, "", null, null, null, null, null, TimeSpan.Zero, Error: ex.Message);
            }
        });
        return await Task.WhenAll(tasks);
    }

    private string[] ResolveTargets(string mode)
    {
        if (mode.Equals("both", StringComparison.OrdinalIgnoreCase))
            return ["windows", "vision"];
        if (!_byEngine.ContainsKey(mode))
            throw new ArgumentException($"未知的 OCR 引擎：{mode}");
        return [mode];
    }

    private static string JoinPages(IReadOnlyList<string> pages) =>
        pages.Count <= 1
            ? (pages.FirstOrDefault() ?? "")
            : string.Join("\n\n", pages.Select((t, i) => $"--- 第 {i + 1} 頁 ---\n{t}"));
}
