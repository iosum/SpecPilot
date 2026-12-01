namespace SpecPilot.Web.Models;

/// <summary>單次 OCR（或 PDF 原生抽字）辨識的結果與效能／品質指標。</summary>
public sealed record OcrResult(
    string Engine,
    string DisplayName,
    string Text,
    double? Cer,            // 字元錯誤率（Character Error Rate），越低越好
    int? EditDistance,      // 與標準文字的編輯距離（需要改幾個字）
    int? ReferenceLength,   // 標準文字的字數（正規化後）
    long? InputTokens,
    long? OutputTokens,
    TimeSpan Elapsed,
    string? Error = null,
    int NativeTextPages = 0,
    int OcrPages = 0,
    string? RoutingSummary = null);
