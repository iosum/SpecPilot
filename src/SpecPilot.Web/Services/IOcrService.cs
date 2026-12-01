using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>OCR 辨識介面：讓「Vision LLM」與「傳統 OCR」可以共用同一套呼叫方式、隨時切換比較。</summary>
public interface IOcrService
{
    string Engine { get; }
    string DisplayName { get; }
    string Description { get; }

    Task<OcrResult> RecognizeAsync(
        byte[] imageBytes,
        string mediaType,
        string? goldenText = null,
        CancellationToken ct = default);
}
