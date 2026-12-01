using System.Diagnostics;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
#if WINDOWS
using Windows.Data.Pdf;
using Windows.Storage.Streams;
#endif
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace SpecPilot.Web.Services;

/// <summary>
/// 跨平台 PDF 處理工具：
/// 1. 用 PdfPig 逐頁抽取「原生文字」（Windows / Linux 皆支援，免費、毫秒級、100% 準確）
/// 2. 抽不到文字的掃描頁：Windows 使用內建 Windows.Data.Pdf；Linux Docker 使用 poppler-utils（pdftoppm）轉成高解析 PNG
/// </summary>
public sealed class PdfImageRenderer
{
    /// <summary>逐頁抽取 PDF 內嵌的原生文字；掃描圖片頁會回傳空字串。</summary>
    public IReadOnlyList<string> ExtractNativeTextPerPage(byte[] pdfBytes)
    {
        using var pdf = PdfPigDocument.Open(pdfBytes);
        var pages = new List<string>(pdf.NumberOfPages);
        foreach (var page in pdf.GetPages())
        {
            var text = ContentOrderTextExtractor.GetText(page)?.Trim() ?? "";
            pages.Add(text);
        }
        return pages;
    }

    /// <summary>將整個 PDF 的所有頁面轉成 PNG（預覽或強制全部 OCR 用）。</summary>
    public async Task<IReadOnlyList<byte[]>> RenderPagesToPngAsync(byte[] pdfBytes, CancellationToken ct = default)
    {
#if WINDOWS
        using var pdfMs = new MemoryStream(pdfBytes, writable: false);
        var pdf = await PdfDocument.LoadFromStreamAsync(pdfMs.AsRandomAccessStream());
        var indices = Enumerable.Range(0, (int)pdf.PageCount).ToList();
        var map = await RenderSelectedPagesToPngAsync(pdf, indices, ct);
        return indices.Select(i => map[i]).ToList();
#else
        int pageCount;
        using (var pdf = PdfPigDocument.Open(pdfBytes))
            pageCount = pdf.NumberOfPages;
        var indices = Enumerable.Range(0, pageCount).ToList();
        var map = await RenderSelectedPagesWithPdftoppmAsync(pdfBytes, indices, ct);
        return indices.Select(i => map[i]).ToList();
#endif
    }

    /// <summary>只將指定頁碼（0-based）轉成 PNG，避免浪費資源去渲染原生文字頁。</summary>
    public async Task<Dictionary<int, byte[]>> RenderSelectedPagesToPngAsync(
        byte[] pdfBytes, IReadOnlyCollection<int> pageIndices, CancellationToken ct = default)
    {
        if (pageIndices.Count == 0) return [];
#if WINDOWS
        using var pdfMs = new MemoryStream(pdfBytes, writable: false);
        var pdf = await PdfDocument.LoadFromStreamAsync(pdfMs.AsRandomAccessStream());
        return await RenderSelectedPagesToPngAsync(pdf, pageIndices, ct);
#else
        return await RenderSelectedPagesWithPdftoppmAsync(pdfBytes, pageIndices, ct);
#endif
    }

#if WINDOWS
    private static async Task<Dictionary<int, byte[]>> RenderSelectedPagesToPngAsync(
        PdfDocument pdf, IReadOnlyCollection<int> pageIndices, CancellationToken ct)
    {
        var result = new Dictionary<int, byte[]>(pageIndices.Count);
        foreach (var idx in pageIndices)
        {
            ct.ThrowIfCancellationRequested();
            using var page = pdf.GetPage((uint)idx);
            using var outStream = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                // 放大到約 150-200 DPI，讓 OCR 更容易看清小字與手寫註記
                DestinationWidth = (uint)Math.Clamp(page.Size.Width * 2, 1200, 2400),
            };
            await page.RenderToStreamAsync(outStream, options);
            outStream.Seek(0);

            using var ms = new MemoryStream();
            await outStream.AsStreamForRead().CopyToAsync(ms, ct);
            result[idx] = ms.ToArray();
        }
        return result;
    }
#else
    private static async Task<Dictionary<int, byte[]>> RenderSelectedPagesWithPdftoppmAsync(
        byte[] pdfBytes, IReadOnlyCollection<int> pageIndices, CancellationToken ct)
    {
        var tempDir = Directory.CreateTempSubdirectory("specpilot_pdf_");
        try
        {
            var pdfPath = Path.Combine(tempDir.FullName, "input.pdf");
            await File.WriteAllBytesAsync(pdfPath, pdfBytes, ct);

            var result = new Dictionary<int, byte[]>(pageIndices.Count);
            foreach (var idx in pageIndices)
            {
                ct.ThrowIfCancellationRequested();
                var pageNum = idx + 1;
                var prefix = Path.Combine(tempDir.FullName, $"page_{pageNum}");
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "pdftoppm",
                    Arguments = $"-png -r 180 -f {pageNum} -l {pageNum} -singlefile \"{pdfPath}\" \"{prefix}\"",
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }) ?? throw new InvalidOperationException("無法啟動 pdftoppm，請確認容器已安裝 poppler-utils。");

                var stderr = await proc.StandardError.ReadToEndAsync(ct);
                await proc.WaitForExitAsync(ct);
                if (proc.ExitCode != 0)
                    throw new InvalidOperationException($"pdftoppm 轉圖失敗：{stderr}");

                result[idx] = await File.ReadAllBytesAsync($"{prefix}.png", ct);
            }
            return result;
        }
        finally
        {
            try { tempDir.Delete(recursive: true); } catch { }
        }
    }
#endif
}
