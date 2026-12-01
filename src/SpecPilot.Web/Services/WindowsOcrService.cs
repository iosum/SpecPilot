using System.Diagnostics;
#if WINDOWS
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
#endif
using OcrResult = SpecPilot.Web.Models.OcrResult;

namespace SpecPilot.Web.Services;

/// <summary>
/// 傳統 OCR：在 Windows 主機使用內建繁體中文 OCR 引擎（Windows.Media.Ocr）；
/// 在 Linux Docker 容器環境則優雅降級提示改用 Vision LLM 或 PdfPig 原生抽字。
/// </summary>
public sealed class WindowsOcrService : IOcrService
{
    public string Engine => "windows";
    public string DisplayName => "傳統 OCR（Windows 內建引擎）";
    public string Description => "本機離線、免費、速度極快；擅長標準印刷文字，但容易漏掉白板方框與箭頭關係（僅支援 Windows 主機）。";

    public async Task<OcrResult> RecognizeAsync(
        byte[] imageBytes,
        string mediaType,
        string? goldenText = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
#if WINDOWS
        // 把圖片位元組包成 WinRT 隨機存取串流，解碼成點陣圖
        using var ms = new MemoryStream(imageBytes, writable: false);
        var decoder = await BitmapDecoder.CreateAsync(ms.AsRandomAccessStream());
        using var bitmap = await decoder.GetSoftwareBitmapAsync();

        var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hant-TW"))
                     ?? OcrEngine.TryCreateFromUserProfileLanguages()
                     ?? throw new InvalidOperationException("找不到可用的 Windows OCR 語言包（zh-Hant-TW）。");

        var ocrResult = await engine.RecognizeAsync(bitmap);
        sw.Stop();

        var lines = ocrResult.Lines.Select(l => TextMatch.CleanCjkSpaces(l.Text));
        var text = string.Join("\n", lines).Trim();

        var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenText, text);

        return new OcrResult(Engine, DisplayName, text, cer, dist, refLen, InputTokens: 0, OutputTokens: 0, sw.Elapsed);
#else
        await Task.CompletedTask;
        sw.Stop();
        return new OcrResult(
            Engine,
            DisplayName,
            Text: "",
            Cer: null,
            EditDistance: null,
            ReferenceLength: null,
            InputTokens: 0,
            OutputTokens: 0,
            Elapsed: sw.Elapsed,
            Error: "Windows 內建 OCR 僅支援 Windows 主機；目前執行於 Linux 容器環境，請使用 Vision LLM 或 PdfPig 原生文字抽取。");
#endif
    }
}
