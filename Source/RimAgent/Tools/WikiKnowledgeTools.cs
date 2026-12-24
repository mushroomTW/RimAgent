using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using RimAgent.Knowledge;

namespace RimAgent.Tools;

public sealed class WikiKnowledgeTools
{
    private const int DefaultTopK = 5;
    private const int MaxTopK = 10;
    private const int DefaultHops = 2;
    private const int MaxReadChars = 6000;

    private readonly WikiKnowledgeStore? _store;
    private readonly IChatClient? _chatClient;
    private readonly Func<IWikiEvidenceJudge?>? _judgeFactory;
    private WikiSag2Retriever? _retriever;

    public WikiKnowledgeTools(
        WikiKnowledgeStore? store,
        IChatClient? chatClient = null,
        Func<IWikiEvidenceJudge?>? judgeFactory = null)
    {
        _store = store;
        _chatClient = chatClient;
        _judgeFactory = judgeFactory;
    }

    [AgentTool("wiki_search", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Search offline RimWorld Wiki, custom notes and active mods' content (what modded things, factions, quests and mechanics are) with SAG2 multi-hop retrieval (EN/ZH). Stats and costs: lookup_def.")]
    public async Task<string> WikiSearchAsync(
        [Description("Query.")] string query,
        [Description("Max results (1-10).")] int topK = DefaultTopK,
        [Description("Hops (1-2).")] int hops = DefaultHops,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return ToolText.Error("query is required.");

        WikiSag2Retriever? retriever = GetRetriever();
        if (retriever == null)
            return ToolText.Error("RimWorld Wiki knowledge bundle is not available.");

        int clampedK = Math.Clamp(topK, 1, MaxTopK);
        int clampedHops = Math.Clamp(hops, 1, 2);
        string trimmed = query.Trim();
        WikiMultiHopResult result = await retriever.RetrieveMultiHopAsync(trimmed, clampedK, clampedHops, cancellationToken).ConfigureAwait(false);
        return FormatMultiHopHits(trimmed, result);
    }

    [AgentTool("wiki_read", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Read a Wiki article, mod entry or section by title/alias/defName.")]
    public string WikiRead(
        [Description("Title or alias.")] string title,
        [Description("Section heading.")] string section = "")
    {
        if (string.IsNullOrWhiteSpace(title))
            return ToolText.Error("title is required.");

        WikiSag2Retriever? retriever = GetRetriever();
        if (retriever == null)
            return ToolText.Error("RimWorld Wiki knowledge bundle is not available.");

        string trimmedTitle = title.Trim();
        WikiDocument? doc = retriever.FindArticle(trimmedTitle);
        if (doc == null)
        {
            IReadOnlyList<WikiSearchHit> suggestions = retriever.SuggestTitles(trimmedTitle, topK: 3);
            if (suggestions.Count == 0)
                return $"Article \"{trimmedTitle}\" not found in the RimWorld Wiki knowledge base.";
            string names = string.Join(", ", suggestions.Select(h => $"\"{h.Document.Title}\""));
            return $"Article \"{trimmedTitle}\" not found. Did you mean: {names}?";
        }

        string trimmedSection = (section ?? string.Empty).Trim();
        return trimmedSection.Length > 0
            ? FormatSection(doc, trimmedSection, MaxReadChars)
            : FormatArticleOverview(doc, MaxReadChars);
    }

    private WikiSag2Retriever? GetRetriever()
    {
        // 每次都經過 GetIndex：切換語言後它會重建模組內容，索引實例不變。
        WikiBm25Index? index = _store?.GetIndex();
        if (index == null) return null;
        _retriever ??= new WikiSag2Retriever(index, _chatClient, evidenceJudgeFactory: _judgeFactory);
        return _retriever;
    }

    private static string FormatMultiHopHits(string query, WikiMultiHopResult result)
    {
        if (result.EvidenceBlocks.Count == 0)
            return $"No RimWorld Wiki or custom knowledge matched \"{query}\". Try broader or English terms.";

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"SAG2 results for \"{query}\" ({result.HopsExecuted} hop");
        if (result.HopsExecuted > 1) sb.Append('s');
        if (result.UsedLlmExpansion && !string.IsNullOrWhiteSpace(result.ExpandedQuery))
            sb.Append(", expanded: ").Append(result.ExpandedQuery);
        if (result.AssociativeTerms.Count > 0)
            sb.Append(", linked: ").AppendJoin(", ", result.AssociativeTerms.Take(5));
        sb.AppendLine("):");

        for (int i = 0; i < result.EvidenceBlocks.Count; i++)
        {
            WikiBlockHit hit = result.EvidenceBlocks[i];
            WikiBlock block = hit.Block;
            WikiDocument doc = block.Document;
            sb.Append(CultureInfo.InvariantCulture, $"[Hop {hit.Hop}] {i + 1}. {doc.Title} > {block.SectionHeading}");
            if (doc.Aliases.Count > 0)
                sb.Append(" [").AppendJoin(" / ", doc.Aliases.Take(3)).Append(']');
            sb.AppendLine();

            if (doc.Sections.Count > 0 && block.SectionIndex == 0)
                sb.Append("   Sections: ").AppendJoin(", ", doc.Sections.Select(s => s.Heading).Where(h => h.Length > 0).Take(8)).AppendLine();

            string snippet = BuildSnippet(block.Text, 260);
            if (snippet.Length > 0)
                sb.Append("   Excerpt: ").AppendLine(snippet);
        }

        sb.Append("Use wiki_read(title, section) to read full details or a specific section.");
        return sb.ToString().TrimEnd();
    }

    private static bool IsBuiltInWikiBundle(string sourcePath)
    {
        string fileName = Path.GetFileName(sourcePath);
        return string.Equals(fileName, "wiki_knowledge.json", StringComparison.OrdinalIgnoreCase)
            || sourcePath.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatArticleOverview(WikiDocument doc, int maxChars)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(doc.Title);
        if (doc.Aliases.Count > 0)
            sb.Append("Aliases: ").AppendJoin(", ", doc.Aliases).AppendLine();
        if (doc.Categories.Count > 0)
            sb.Append("Categories: ").AppendJoin(", ", doc.Categories).AppendLine();
        if (!string.IsNullOrWhiteSpace(doc.SourcePath) && !IsBuiltInWikiBundle(doc.SourcePath))
            sb.Append("Source: ").AppendLine(Path.GetFileName(doc.SourcePath));

        if (doc.Infobox.Count > 0)
        {
            sb.AppendLine("\n## Infobox");
            foreach (KeyValuePair<string, string> kv in doc.Infobox.Take(24))
                sb.Append("- ").Append(kv.Key).Append(": ").AppendLine(kv.Value);
        }

        if (!string.IsNullOrWhiteSpace(doc.Overview))
        {
            sb.AppendLine("\n## Overview");
            sb.AppendLine(doc.Overview.Trim());
        }

        if (doc.Sections.Count > 0)
            AppendArticleSections(sb, doc, maxChars);

        return Truncate(sb.ToString().TrimEnd(), maxChars);
    }

    private static void AppendArticleSections(StringBuilder sb, WikiDocument doc, int maxChars)
    {
        sb.AppendLine("\n## Available Sections");
        foreach (WikiSection sec in doc.Sections.Where(s => !string.IsNullOrWhiteSpace(s.Heading)))
            sb.Append("- ").AppendLine(sec.Heading);

        foreach (WikiSection sec in doc.Sections)
        {
            if (sb.Length >= maxChars - 200) break;
            if (string.IsNullOrWhiteSpace(sec.Content)) continue;
            sb.Append("\n## ").AppendLine(sec.Heading);
            int remaining = maxChars - sb.Length - 80;
            if (remaining <= 0) break;
            if (sec.Content.Length <= remaining)
            {
                sb.AppendLine(sec.Content);
                continue;
            }
            sb.Append(sec.Content.AsSpan(0, remaining)).AppendLine("…");
            sb.AppendLine(CultureInfo.InvariantCulture, $"(Truncated; call wiki_read(\"{doc.Title}\", \"{sec.Heading}\") for this section.)");
            break;
        }
    }

    private static string FormatSection(WikiDocument doc, string sectionName, int maxChars)
    {
        WikiSection? section = WikiSag2Retriever.FindSection(doc, sectionName);
        if (section == null)
        {
            string available = doc.Sections.Count > 0
                ? string.Join(", ", doc.Sections.Select(s => s.Heading).Where(h => h.Length > 0))
                : "(none)";
            return $"Section \"{sectionName}\" not found in \"{doc.Title}\". Available sections: {available}.";
        }

        string text = string.Create(CultureInfo.InvariantCulture, $"# {doc.Title} — {section.Heading}\n\n{section.Content}");
        return Truncate(text, maxChars);
    }

    private static string BuildSnippet(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string singleLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return singleLine.Length <= maxLen ? singleLine : singleLine[..maxLen] + "…";
    }

    private static string Truncate(string text, int maxChars)
    {
        if (maxChars <= 0 || text.Length <= maxChars) return text;
        return text[..maxChars] + "…";
    }
}
