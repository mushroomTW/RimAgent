using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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
    private const int MaxReadChars = 6000;

    private readonly WikiKnowledgeStore? _store;
    private readonly IChatClient? _chatClient;
    private WikiSag2Retriever? _retriever;

    public WikiKnowledgeTools(WikiKnowledgeStore? store, IChatClient? chatClient = null)
    {
        _store = store;
        _chatClient = chatClient;
    }

    [AgentTool("wiki_search", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Search offline RimWorld 1.7 Wiki (EN/ZH) for guides, mechanics and tactics beyond lookup_def. Follow up with wiki_read.")]
    public async Task<string> WikiSearchAsync(
        [Description("EN or ZH query.")] string query,
        [Description("Max results (1-10, default 5).")] int topK = DefaultTopK,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return ToolText.Error("query is required.");

        WikiSag2Retriever? retriever = GetRetriever();
        if (retriever == null)
            return ToolText.Error("RimWorld Wiki knowledge bundle is not available.");

        int clampedK = Math.Clamp(topK, 1, MaxTopK);
        string trimmed = query.Trim();
        WikiSearchResult result = await retriever.SearchAsync(trimmed, clampedK, cancellationToken).ConfigureAwait(false);
        return FormatSearchHits(trimmed, result);
    }

    [AgentTool("wiki_read", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Read a RimWorld Wiki article or section by title or Chinese alias.")]
    public string WikiRead(
        [Description("Article title or alias.")] string title,
        [Description("Optional section heading.")] string section = "")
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
        if (_retriever != null) return _retriever;
        WikiBm25Index? index = _store?.GetIndex();
        if (index == null) return null;
        _retriever = new WikiSag2Retriever(index, _chatClient);
        return _retriever;
    }

    private static string FormatSearchHits(string query, WikiSearchResult result)
    {
        if (result.Hits.Count == 0)
            return $"No RimWorld Wiki articles matched \"{query}\". Try broader or English terms.";

        var sb = new StringBuilder();
        sb.Append("RimWorld Wiki search results for \"").Append(query).Append('"');
        if (result.UsedLlmExpansion && !string.IsNullOrWhiteSpace(result.ExpandedQuery))
            sb.Append(" (expanded: ").Append(result.ExpandedQuery).Append(')');
        sb.AppendLine(":");

        for (int i = 0; i < result.Hits.Count; i++)
        {
            WikiDocument doc = result.Hits[i].Document;
            sb.Append(i + 1).Append(". ").Append(doc.Title);
            if (doc.Aliases.Count > 0)
                sb.Append(" [").Append(string.Join(" / ", doc.Aliases.Take(3))).Append(']');
            sb.AppendLine();

            if (doc.Categories.Count > 0)
                sb.Append("   Categories: ").AppendLine(string.Join(", ", doc.Categories.Take(5)));

            if (doc.Sections.Count > 0)
                sb.Append("   Sections: ").AppendLine(string.Join(", ", doc.Sections.Select(s => s.Heading).Where(h => h.Length > 0).Take(8)));

            string snippet = BuildSnippet(doc.Overview, 220);
            if (snippet.Length > 0)
                sb.Append("   Summary: ").AppendLine(snippet);
        }

        sb.Append("Use wiki_read(title, section) to read full details or a specific section.");
        return sb.ToString().TrimEnd();
    }

    private static string FormatArticleOverview(WikiDocument doc, int maxChars)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(doc.Title);
        if (doc.Aliases.Count > 0)
            sb.Append("Aliases: ").AppendLine(string.Join(", ", doc.Aliases));
        if (doc.Categories.Count > 0)
            sb.Append("Categories: ").AppendLine(string.Join(", ", doc.Categories));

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
                }
                else
                {
                    sb.Append(sec.Content.AsSpan(0, remaining)).AppendLine("…");
                    sb.AppendLine(CultureInfo.InvariantCulture, $"(Truncated; call wiki_read(\"{doc.Title}\", \"{sec.Heading}\") for this section.)");
                    break;
                }
            }
        }

        return Truncate(sb.ToString().TrimEnd(), maxChars);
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
