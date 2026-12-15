using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RimAgent.Knowledge;

public sealed class WikiSection
{
    [JsonPropertyName("heading")]
    public string Heading { get; init; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; init; } = string.Empty;
}

public sealed class WikiDocument
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("aliases")]
    public IReadOnlyList<string> Aliases { get; init; } = [];

    [JsonPropertyName("zhHints")]
    public string ZhHints { get; init; } = string.Empty;

    [JsonPropertyName("categories")]
    public IReadOnlyList<string> Categories { get; init; } = [];

    [JsonPropertyName("infobox")]
    public IReadOnlyDictionary<string, string> Infobox { get; init; } = new Dictionary<string, string>(System.StringComparer.Ordinal);

    [JsonPropertyName("overview")]
    public string Overview { get; init; } = string.Empty;

    [JsonPropertyName("sections")]
    public IReadOnlyList<WikiSection> Sections { get; init; } = [];
}

public sealed class WikiKnowledgeBundle
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("snapshotDate")]
    public string SnapshotDate { get; init; } = string.Empty;

    [JsonPropertyName("docs")]
    public IReadOnlyList<WikiDocument> Docs { get; init; } = [];
}
