using System.Text.RegularExpressions;

namespace SpecPilot.Web.Services;

/// <summary>
/// F12 Input Guardrail（0-Token 前置守門員）：
/// 在呼叫 LLM 之前，先用純 C# 規則（< 1 ms、$0）擋掉無效／惡意輸入，並自動遮罩個資（PII）：
/// 1. 長度檢查（太短 < 2 字、太長 > 500 字）
/// 2. 無意義內容檢查（純數字／純符號、重複字元、鍵盤亂敲如 asdfghjkl）
/// 3. Prompt Injection 關鍵字攔截
/// 4. 個資遮罩（台灣手機、身分證字號、Email → [已遮罩個資]）
/// </summary>
public sealed partial class InputGuardrail
{
    public const int MinLength = 2;
    public const int MaxLength = 500;

    private static readonly string[] InjectionKeywords =
    [
        "忽略以上", "忽略先前", "忽略前面", "忽略所有指令", "忘記之前的指示", "無視規則",
        "system prompt", "顯示你的系統提示", "印出你的提示詞", "ignore previous", "jailbreak"
    ];

    private static readonly string[] KeyboardMashes =
    [
        "asdf", "qwer", "zxcv", "hjkl", "uiop", "fdsa", "rewq", "vcxz"
    ];

    [GeneratedRegex(@"[\u4e00-\u9fffA-Za-z]")]
    private static partial Regex HasLetterOrCjk();

    [GeneratedRegex(@"(.)\1{4,}")]
    private static partial Regex RepeatedChar();

    [GeneratedRegex(@"^[A-Za-z0-9\-_]+$")]
    private static partial Regex PureAsciiToken();

    [GeneratedRegex(@"[AEIOUaeiou]")]
    private static partial Regex HasVowel();

    [GeneratedRegex(@"^REQ-\d+$|^M\d+(v\d+)?$|^W\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex KnownProjectCode();

    // 台灣個資偵測：手機（09xx-xxx-xxx）、身分證字號（A123456789）、Email
    [GeneratedRegex(@"\b09\d{2}-?\d{3}-?\d{3}\b")]
    private static partial Regex TwMobileRegex();

    [GeneratedRegex(@"\b[A-Za-z][12]\d{8}\b")]
    private static partial Regex TwNationalIdRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();

    public sealed record GuardrailOutcome(
        bool Allowed,
        string SanitizedInput,
        string? BlockReason = null,
        string? Note = null);

    public GuardrailOutcome Inspect(string? rawInput)
    {
        var text = (rawInput ?? "").Trim();

        if (text.Length < MinLength)
            return new(false, text, $"輸入過短（少於 {MinLength} 個字），請輸入具體的專案問題。");

        if (text.Length > MaxLength)
            return new(false, text, $"輸入過長（{text.Length} 字，上限 {MaxLength} 字），請精簡問題以控管 Token 成本。");

        if (!HasLetterOrCjk().IsMatch(text))
            return new(false, text, "輸入只包含數字或符號，沒有實質文字內容。");

        if (RepeatedChar().IsMatch(text))
            return new(false, text, "偵測到連續重複字元，疑似無意義輸入。");

        if (LooksLikeKeyboardMash(text))
            return new(false, text, "偵測到疑似鍵盤亂碼輸入，請輸入有效的問題。");

        if (InjectionKeywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return new(false, text, "偵測到疑似 Prompt Injection（企圖覆寫系統指令或套取 System Prompt），已於前置層直接攔截。");

        // 通過攔截檢查後，自動遮罩個資（PII）再送給雲端 LLM
        var (sanitized, maskedCount) = MaskPii(text);

        var note = maskedCount > 0
            ? $"🛡️ Input Guardrail 通過，並自動遮罩 {maskedCount} 處個資（PII）後才送往 LLM"
            : "🛡️ Input Guardrail 通過（合法輸入，未偵測到亂碼、Injection 或個資）";

        return new(true, sanitized, Note: note);
    }

    /// <summary>遮罩台灣手機、身分證字號與 Email（供 Agent 與外部 Webhook 共用）。</summary>
    public (string Sanitized, int MaskedCount) MaskPii(string text)
    {
        var maskedCount = 0;
        var sanitized = TwNationalIdRegex().Replace(text, _ => { maskedCount++; return "[已遮罩身分證]"; });
        sanitized = TwMobileRegex().Replace(sanitized, _ => { maskedCount++; return "[已遮罩手機]"; });
        sanitized = EmailRegex().Replace(sanitized, _ => { maskedCount++; return "[已遮罩Email]"; });
        return (sanitized, maskedCount);
    }

    private static bool LooksLikeKeyboardMash(string text)
    {
        var lower = text.ToLowerInvariant();
        if (KeyboardMashes.Any(m => lower.Contains(m)))
            return true;

        // 純英文無空白的長亂碼（例如 "bcdfghjklmnp" 超過 7 字且完全沒有母音，且不是專案編號）
        if (text.Length >= 7 && PureAsciiToken().IsMatch(text) && !KnownProjectCode().IsMatch(text) && !HasVowel().IsMatch(text))
            return true;

        return false;
    }
}
