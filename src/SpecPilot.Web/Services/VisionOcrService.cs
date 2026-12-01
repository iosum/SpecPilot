using System.Diagnostics;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>
/// Vision LLM OCR：直接把圖片（DataContent）和提示詞一起送給多模態模型（例如 Gemini）。
/// 優點：看得懂版面、白板箭頭、手寫註記；缺點：需連網、較慢、消耗 Token。
/// </summary>
public sealed class VisionOcrService(
    IChatClient chat,
    IConfiguration config,
    IWebHostEnvironment env) : IOcrService
{
    public string Engine => "vision";
    public string DisplayName => $"Vision LLM（{config[$"AI:{config["AI:Provider"] ?? "Gemini"}:Model"]}）";
    public string Description => "雲端多模態模型：看得懂流程圖箭頭、版面結構與手寫註記，但較慢且消耗 Token。";

    public async Task<OcrResult> RecognizeAsync(
        byte[] imageBytes,
        string mediaType,
        string? goldenText = null,
        CancellationToken ct = default)
    {
        var systemPrompt = await File.ReadAllTextAsync(
            Path.Combine(env.ContentRootPath, "Prompts", "ocr-extract.md"), ct);

        // Microsoft.Extensions.AI 支援多模態訊息：文字提示 + 圖片二進位資料（DataContent）
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User,
            [
                new TextContent("請辨識這張圖片中的所有文字、流程與註記。"),
                new DataContent(imageBytes, mediaType),
            ]),
        };

        var sw = Stopwatch.StartNew();
        var response = await chat.GetResponseAsync(messages, new ChatOptions { Temperature = 0 }, cancellationToken: ct);
        sw.Stop();

        var text = (response.Text ?? "").Trim();
        var (cer, dist, refLen) = TextMatch.CharacterErrorRate(goldenText, text);

        return new OcrResult(
            Engine, DisplayName, text, cer, dist, refLen,
            response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount, sw.Elapsed);
    }
}
