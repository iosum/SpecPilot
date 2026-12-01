using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SpecPilot.Web.Services;

/// <summary>
/// 輕量、無外部套件且防 XSS 的 Markdown 轉 HTML 轉譯器：
/// 先進行 WebUtility.HtmlEncode，再安全轉換標題、粗體、斜體、行內程式碼、程式碼區塊、清單、引用、分隔線與表格。
/// 供全站 MarkdownPreview 元件使用。
/// </summary>
public static partial class MarkdownRenderer
{
    [GeneratedRegex(@"^(\s*)(?:[-*•])\s+(.+)$")]
    private static partial Regex UnorderedListRegex();

    [GeneratedRegex(@"^(\s*)\d+\.\s+(.+)$")]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"^\|?(\s*:?-{2,}:?\s*\|)+\s*:?-{2,}:?\s*\|?$")]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex BoldRegex();

    [GeneratedRegex(@"(?<!\*)\*(?!\s)(.+?)(?<!\s)\*(?!\*)")]
    private static partial Regex ItalicRegex();

    public static string ToSafeHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                i++;
                continue;
            }

            // 1. Fenced code block ```...```
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // skip closing ```
                sb.Append("<pre class=\"code mb-2\"><code>")
                  .Append(WebUtility.HtmlEncode(string.Join("\n", codeLines)))
                  .Append("</code></pre>");
                continue;
            }

            // 2. Horizontal rule --- / ***
            if (trimmed is "---" or "***" or "___")
            {
                sb.Append("<hr class=\"my-2\" />");
                i++;
                continue;
            }

            // 3. Headings # .. ####
            if (trimmed.StartsWith('#'))
            {
                var level = 0;
                while (level < trimmed.Length && level < 4 && trimmed[level] == '#') level++;
                if (level > 0 && level < trimmed.Length && trimmed[level] == ' ')
                {
                    var text = trimmed[(level + 1)..].Trim();
                    var tag = level switch { 1 => "h4", 2 => "h5", _ => "h6" };
                    sb.Append('<').Append(tag).Append(" class=\"md-heading mt-2 mb-1\">")
                      .Append(RenderInline(text))
                      .Append("</").Append(tag).Append('>');
                    i++;
                    continue;
                }
            }

            // 4. Markdown Table
            if (line.Contains('|') && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1].Trim()))
            {
                var headers = SplitTableRow(line);
                i += 2; // skip header & separator
                sb.Append("<div class=\"table-responsive mb-2\"><table class=\"table table-sm table-bordered table-striped mb-0 small\"><thead class=\"table-light\"><tr>");
                foreach (var h in headers)
                    sb.Append("<th>").Append(RenderInline(h)).Append("</th>");
                sb.Append("</tr></thead><tbody>");

                while (i < lines.Length && lines[i].Contains('|') && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    var cells = SplitTableRow(lines[i]);
                    sb.Append("<tr>");
                    for (var c = 0; c < headers.Count; c++)
                    {
                        var val = c < cells.Count ? cells[c] : "";
                        sb.Append("<td>").Append(RenderInline(val)).Append("</td>");
                    }
                    sb.Append("</tr>");
                    i++;
                }
                sb.Append("</tbody></table></div>");
                continue;
            }

            // 5. Blockquote >
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    quoteLines.Add(lines[i].TrimStart().TrimStart('>').TrimStart());
                    i++;
                }
                sb.Append("<blockquote class=\"md-quote\">")
                  .Append(string.Join("<br />", quoteLines.Select(RenderInline)))
                  .Append("</blockquote>");
                continue;
            }

            // 6. Unordered list (- / * / •)
            if (UnorderedListRegex().IsMatch(line))
            {
                sb.Append("<ul class=\"mb-2 ps-3\">");
                while (i < lines.Length && UnorderedListRegex().Match(lines[i]) is { Success: true } m)
                {
                    sb.Append("<li>").Append(RenderInline(m.Groups[2].Value)).Append("</li>");
                    i++;
                }
                sb.Append("</ul>");
                continue;
            }

            // 7. Ordered list (1. 2. ...)
            if (OrderedListRegex().IsMatch(line))
            {
                sb.Append("<ol class=\"mb-2 ps-3\">");
                while (i < lines.Length && OrderedListRegex().Match(lines[i]) is { Success: true } m)
                {
                    sb.Append("<li>").Append(RenderInline(m.Groups[2].Value)).Append("</li>");
                    i++;
                }
                sb.Append("</ol>");
                continue;
            }

            // 8. Normal paragraph (group consecutive plain lines)
            var para = new List<string>();
            while (i < lines.Length)
            {
                var cur = lines[i];
                var curTrim = cur.Trim();
                if (string.IsNullOrWhiteSpace(curTrim) ||
                    curTrim.StartsWith("```", StringComparison.Ordinal) ||
                    curTrim.StartsWith('#') ||
                    curTrim.StartsWith('>') ||
                    curTrim is "---" or "***" or "___" ||
                    UnorderedListRegex().IsMatch(cur) ||
                    OrderedListRegex().IsMatch(cur) ||
                    (cur.Contains('|') && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1].Trim())))
                {
                    break;
                }
                para.Add(RenderInline(cur));
                i++;
            }
            if (para.Count > 0)
            {
                sb.Append("<p class=\"mb-2\">").Append(string.Join("<br />", para)).Append("</p>");
            }
        }

        return sb.ToString();
    }

    private static List<string> SplitTableRow(string line)
    {
        var s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|')) s = s[..^1];
        return s.Split('|').Select(c => c.Trim()).ToList();
    }

    private static string RenderInline(string text)
    {
        // 先保護行內 `code`，避免裡面的 * 被當成粗體/斜體
        var codePlaceholders = new List<string>();
        var escaped = WebUtility.HtmlEncode(text);

        escaped = InlineCodeRegex().Replace(escaped, m =>
        {
            var idx = codePlaceholders.Count;
            codePlaceholders.Add($"<code class=\"md-inline-code\">{m.Groups[1].Value}</code>");
            return $"\u0000CODE{idx}\u0000";
        });

        escaped = BoldRegex().Replace(escaped, "<strong>$1</strong>");
        escaped = ItalicRegex().Replace(escaped, "<em>$1</em>");

        for (var i = 0; i < codePlaceholders.Count; i++)
            escaped = escaped.Replace($"\u0000CODE{i}\u0000", codePlaceholders[i], StringComparison.Ordinal);

        return escaped;
    }
}
