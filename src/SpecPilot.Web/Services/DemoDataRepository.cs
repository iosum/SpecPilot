using System.Text.Json;
using SpecPilot.Web.Models;

namespace SpecPilot.Web.Services;

/// <summary>讀取 demo-data 資料夾：會議文件、需求標準答案與 20 題 RAG 評估題庫。</summary>
public sealed class DemoDataRepository
{
    private readonly Dictionary<string, DemoDocument> _docs = [];
    private readonly List<string> _order = [];

    public IReadOnlyList<string> ProjectMembers { get; }
    public IReadOnlyList<GoldenRequirement> GoldenRequirements { get; }
    public IReadOnlyList<NonRequirement> NonRequirements { get; }
    public IReadOnlyList<QaGoldenQuestion> QaQuestions { get; }
    public IEnumerable<DemoDocument> Documents => _order.Select(id => _docs[id]);
    public IEnumerable<DemoDocument> OcrDocuments => Documents.Where(d => d.Format is "image" or "scanned_pdf");

    public DemoDataRepository(IConfiguration config, IWebHostEnvironment env)
    {
        var root = Path.GetFullPath(Path.Combine(env.ContentRootPath, config["DemoData:Path"] ?? "../../demo-data"));
        ProjectMembers = config.GetSection("DemoData:ProjectMembers").Get<string[]>() ?? [];

        var transcript = LoadTranscript(Path.Combine(root, "source", "M05_transcript_golden.json"));

        using var docsJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "eval", "documents.json")));
        var docs = docsJson.RootElement.GetProperty("documents");

        // 找出被新版本取代的舊文件（例如 M03v2 supersedes M03v1）
        var supersededBy = new Dictionary<string, string>();
        foreach (var prop in docs.EnumerateObject())
        {
            if (prop.Value.TryGetProperty("supersedes", out var oldId) && oldId.GetString() is { } oldKey)
                supersededBy[oldKey] = prop.Name;
        }

        foreach (var idElement in docsJson.RootElement.GetProperty("upload_order").EnumerateArray())
        {
            var id = idElement.GetString()!;
            var d = docs.GetProperty(id);
            var format = d.GetProperty("format").GetString()!;
            var inputPath = Path.Combine(root, d.GetProperty("input").GetString()!);
            var mediaType = GuessMediaType(inputPath);
            string text;
            string? note = null;
            if (format == "audio")
            {
                text = string.Join("\n", transcript.Values.Select(s => $"[{s.Id} {Timestamp(s.Start)}] {s.Speaker}：{s.Text}"));
                note = "此文件為會議錄音檔；這裡顯示的是標準逐字稿，可到「🎙️ 錄音轉文字」對真實 MP3 執行語音辨識";
            }
            else
            {
                text = File.ReadAllText(Path.Combine(root, d.GetProperty("text").GetString()!));
                if (format is "image" or "scanned_pdf") note = "此文件為圖片／掃描檔；這裡顯示的是標準文字，可到「🔍 OCR 辨識」執行真實 OCR";
            }
            supersededBy.TryGetValue(id, out var newerId);
            _docs[id] = new DemoDocument(id, d.GetProperty("title").GetString()!, d.GetProperty("date").GetString()!,
                                         format, text, note, inputPath, mediaType, newerId);
            _order.Add(id);
        }

        var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var golden = JsonSerializer.Deserialize<GoldenRequirementsFile>(
            File.ReadAllText(Path.Combine(root, "eval", "requirements_golden.json")), jsonOpts)!;
        foreach (var source in golden.Requirements.SelectMany(r => r.Sources))
            if (source.Utterance is not null && transcript.TryGetValue(source.Utterance, out var seg))
                source.Quote = seg.Text;
        GoldenRequirements = golden.Requirements;
        NonRequirements = golden.NotRequirements;

        var qaFile = JsonSerializer.Deserialize<QaGoldenFile>(
            File.ReadAllText(Path.Combine(root, "eval", "qa_golden.json")), jsonOpts)!;
        foreach (var source in qaFile.Questions.SelectMany(q => q.Evidence))
            if (source.Utterance is not null && transcript.TryGetValue(source.Utterance, out var seg))
                source.Quote = seg.Text;
        QaQuestions = qaFile.Questions;
    }

    public DemoDocument Get(string id) =>
        _docs.TryGetValue(id, out var d) ? d : throw new KeyNotFoundException($"找不到文件 {id}");

    /// <summary>同一份文件的不同版本視為同一個家族（M03v1、M03v2 → M03）。</summary>
    public static string Family(string id) => id.StartsWith("M03") ? "M03" : id;

    private static string GuessMediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".pdf" => "application/pdf",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        _ => "text/markdown",
    };

    private sealed record Segment(string Id, double Start, string Speaker, string Text);

    private static Dictionary<string, Segment> LoadTranscript(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.GetProperty("segments").EnumerateArray()
            .Select(s => new Segment(s.GetProperty("id").GetString()!, s.GetProperty("start").GetDouble(),
                                     s.GetProperty("speaker").GetString()!, s.GetProperty("text").GetString()!))
            .ToDictionary(s => s.Id);
    }

    private static string Timestamp(double seconds) => $"{(int)seconds / 60:00}:{(int)seconds % 60:00}";
}
