using System.Text.Json.Serialization;

namespace SpecPilot.Web.Models;

/// <summary>示範資料中的一份會議文件。</summary>
public sealed record DemoDocument(
    string Id,
    string Title,
    string Date,
    string Format,
    string Text,
    string? Note,
    string InputPath,
    string MediaType,
    string? SupersededBy = null);

public sealed class GoldenSource
{
    public string Doc { get; set; } = "";
    public string? Quote { get; set; }
    public string? Utterance { get; set; }
}

public sealed class GoldenRequirement
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Proposer { get; set; }
    public string Status { get; set; } = "";
    public List<GoldenSource> Sources { get; set; } = [];
}

public sealed class NonRequirement
{
    public string Doc { get; set; } = "";
    public string Quote { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class GoldenRequirementsFile
{
    public List<GoldenRequirement> Requirements { get; set; } = [];

    [JsonPropertyName("not_requirements")]
    public List<NonRequirement> NotRequirements { get; set; } = [];
}
