using System.Diagnostics;
using Microsoft.Extensions.AI;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>需求萃取：組 Prompt → 呼叫 LLM（結構化輸出）→ 程式驗證 → 與標準答案比對。</summary>
public sealed class RequirementExtractor(
    IChatClient chat,
    DemoDataRepository repo,
    GoldenEvaluator evaluator,
    IConfiguration config,
    IWebHostEnvironment env)
{
    /// <summary>對示範資料集中的指定文件執行需求萃取。</summary>
    public Task<ExtractionRun> ExtractAsync(string documentId, CancellationToken ct = default)
        => ExtractFromDocumentAsync(repo.Get(documentId), ct);

    /// <summary>
    /// 共用核心：直接對任意會議文字執行需求萃取（可來自文字檔、OCR 辨識結果、人工修訂文字或上傳檔案）。
    /// </summary>
    public async Task<ExtractionRun> ExtractFromDocumentAsync(DemoDocument doc, CancellationToken ct = default)
    {
        // ① System Prompt：固定的規則，放在檔案裡方便調整與版本控管
        var systemPrompt = await File.ReadAllTextAsync(
            Path.Combine(env.ContentRootPath, "Prompts", "extract-requirements.md"), ct);

        // ② User Prompt：這次要處理的資料
        var userPrompt = $"""
            會議名稱：{doc.Title}
            會議日期：{doc.Date}
            專案成員：{string.Join("、", repo.ProjectMembers)}

            會議紀錄如下：
            ---
            {doc.Text}
            ---
            """;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, userPrompt),
        };

        // ③ 呼叫 LLM：GetResponseAsync<T> 會把 ExtractionResult 轉成 JSON Schema，
        //    要求模型依照格式輸出，再自動把 JSON 轉回 C# 物件。Temperature = 0 讓結果穩定。
        var sw = Stopwatch.StartNew();
        var response = await chat.GetResponseAsync<ExtractionResult>(
            messages, new ChatOptions { Temperature = 0 }, cancellationToken: ct);
        sw.Stop();

        if (!response.TryGetResult(out var result) || result is null)
            throw new InvalidOperationException("模型回傳的內容不是有效的 JSON：" + response.Text);

        // ④ 程式驗證 + ⑥ Eval（若為自訂上傳文件，ExpectedIds 會是空的，但仍會檢查原文引用與成員）
        var (verified, report) = evaluator.Evaluate(doc, result);

        var provider = config["AI:Provider"] ?? "Gemini";
        return new ExtractionRun(
            doc, $"{provider} / {config[$"AI:{provider}:Model"]}", systemPrompt, userPrompt, result, verified, report,
            response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount, sw.Elapsed, response.Text);
    }
}
