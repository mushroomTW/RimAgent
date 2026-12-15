using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace RimAgent.Knowledge;

public enum WikiRetrievalMode
{
    QueryExpansionOnly,
    BilingualIndexOnly,
    Hybrid
}

public sealed class WikiSearchResult
{
    public IReadOnlyList<WikiSearchHit> Hits { get; init; } = [];
    public bool UsedLlmExpansion { get; init; }
    public string ExpandedQuery { get; init; } = string.Empty;
    public double ElapsedMs { get; init; }
    public double TopScore => Hits.Count > 0 ? Hits[0].Score : 0.0;
}

public sealed class WikiSag2Result
{
    public IReadOnlyList<WikiSearchHit> Hits { get; init; } = [];
    public int HopsExecuted { get; init; }
    public IReadOnlyList<string> ExpandedQueries { get; init; } = [];
    public bool Sufficient { get; init; }
}

public sealed class WikiSag2Retriever
{
    public const double DefaultConfidenceThreshold = 35.0;

    private const string ExpansionPromptPrefix =
        "Translate the following RimWorld game query into 3 to 5 concise English RimWorld wiki terms " +
        "(official item/building/mechanic article titles). Output ONLY the English terms separated by spaces, no punctuation or explanation.\nQuery: ";

    private const string JudgePromptPrefix =
        "You are judging whether the retrieved RimWorld Wiki articles are sufficient to answer the user's question. " +
        "If sufficient, reply with ONLY: SUFFICIENT\n" +
        "If missing a prerequisite research, workbench, or related mechanic article, reply with ONLY 2 to 4 English Wiki search terms to fetch next.\n";

    private readonly WikiBm25Index _index;
    private readonly Func<string, CancellationToken, Task<string>>? _queryExpander;
    private readonly Func<string, IReadOnlyList<WikiSearchHit>, CancellationToken, Task<string>>? _judge;

    public WikiSag2Retriever(
        WikiBm25Index index,
        IChatClient? chatClient = null,
        WikiRetrievalMode mode = WikiRetrievalMode.Hybrid,
        double confidenceThreshold = DefaultConfidenceThreshold)
        : this(
            index,
            chatClient != null ? CreateChatExpander(chatClient) : null,
            chatClient != null ? CreateChatJudge(chatClient) : null,
            mode,
            confidenceThreshold)
    {
    }

    public WikiSag2Retriever(
        WikiBm25Index index,
        Func<string, CancellationToken, Task<string>>? queryExpander,
        Func<string, IReadOnlyList<WikiSearchHit>, CancellationToken, Task<string>>? judge = null,
        WikiRetrievalMode mode = WikiRetrievalMode.Hybrid,
        double confidenceThreshold = DefaultConfidenceThreshold)
    {
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _queryExpander = queryExpander;
        _judge = judge;
        Mode = mode;
        ConfidenceThreshold = confidenceThreshold;
    }

    public WikiRetrievalMode Mode { get; }
    public double ConfidenceThreshold { get; }

    public WikiDocument? FindArticle(string title) => _index.FindByTitle(title);

    public IReadOnlyList<WikiSearchHit> SuggestTitles(string title, int topK = 3) => _index.Search(title, topK);

    public static WikiSection? FindSection(WikiDocument doc, string sectionName)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (string.IsNullOrWhiteSpace(sectionName)) return null;
        return doc.Sections.FirstOrDefault(s => string.Equals(s.Heading, sectionName, StringComparison.OrdinalIgnoreCase))
            ?? doc.Sections.FirstOrDefault(s => s.Heading.Contains(sectionName, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<WikiSearchResult> SearchAsync(string query, int topK = 5, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(query) || topK <= 0)
            return Finish(sw, []);

        bool hasCjk = WikiBm25Index.ContainsCjk(query);

        if (Mode == WikiRetrievalMode.QueryExpansionOnly)
        {
            if (hasCjk && _queryExpander != null)
            {
                string expanded = await ExpandSafeAsync(query, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<WikiSearchHit> hits = _index.Search(string.IsNullOrWhiteSpace(expanded) ? query : expanded, topK);
                return Finish(sw, hits, usedLlm: true, expandedQuery: expanded);
            }
            return Finish(sw, _index.Search(query, topK));
        }

        IReadOnlyList<WikiSearchHit> primary = _index.Search(query, topK);
        if (Mode == WikiRetrievalMode.BilingualIndexOnly || !hasCjk || _queryExpander == null || (primary.Count > 0 && primary[0].Score >= ConfidenceThreshold))
            return Finish(sw, primary);

        string fallbackTerms = await ExpandSafeAsync(query, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(fallbackTerms))
            return Finish(sw, primary, usedLlm: true);

        IReadOnlyList<WikiSearchHit> expandedHits = _index.Search(fallbackTerms, topK);
        return Finish(sw, MergeHits(primary, expandedHits, topK), usedLlm: true, expandedQuery: fallbackTerms);
    }

    public async Task<WikiSag2Result> JudgeAndExpandAsync(string query, int topK = 5, int maxHops = 2, CancellationToken cancellationToken = default)
    {
        int clampedHops = Math.Max(1, maxHops);
        WikiSearchResult first = await SearchAsync(query, topK, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<WikiSearchHit> accumulated = first.Hits;
        var expandedQueries = new List<string>();
        int hops = 1;
        bool sufficient = accumulated.Count > 0;

        while (hops < clampedHops && _judge != null)
        {
            string verdict = await JudgeSafeAsync(query, accumulated, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(verdict) || verdict.StartsWith("SUFFICIENT", StringComparison.OrdinalIgnoreCase))
            {
                sufficient = true;
                break;
            }

            sufficient = false;
            expandedQueries.Add(verdict);
            WikiSearchResult next = await SearchAsync(verdict, topK, cancellationToken).ConfigureAwait(false);
            accumulated = MergeHits(accumulated, next.Hits, topK + 3);
            hops++;
        }

        return new WikiSag2Result
        {
            Hits = accumulated,
            HopsExecuted = hops,
            ExpandedQueries = expandedQueries,
            Sufficient = sufficient
        };
    }

    private static WikiSearchResult Finish(Stopwatch sw, IReadOnlyList<WikiSearchHit> hits, bool usedLlm = false, string expandedQuery = "")
    {
        sw.Stop();
        return new WikiSearchResult
        {
            Hits = hits,
            UsedLlmExpansion = usedLlm,
            ExpandedQuery = expandedQuery,
            ElapsedMs = sw.Elapsed.TotalMilliseconds
        };
    }

    private static IReadOnlyList<WikiSearchHit> MergeHits(
        IReadOnlyList<WikiSearchHit> primary,
        IReadOnlyList<WikiSearchHit> expanded,
        int topK)
    {
        var byTitle = new Dictionary<string, WikiSearchHit>(StringComparer.OrdinalIgnoreCase);
        foreach (WikiSearchHit hit in expanded)
            byTitle[hit.Document.Title] = hit;
        foreach (WikiSearchHit hit in primary)
        {
            if (byTitle.TryGetValue(hit.Document.Title, out WikiSearchHit? existing))
                byTitle[hit.Document.Title] = new WikiSearchHit(hit.Document, Math.Max(existing.Score, hit.Score) + (Math.Min(existing.Score, hit.Score) * 0.25));
            else
                byTitle[hit.Document.Title] = hit;
        }
        return [.. byTitle.Values.OrderByDescending(h => h.Score).Take(topK)];
    }

    private async Task<string> ExpandSafeAsync(string query, CancellationToken cancellationToken)
    {
        if (_queryExpander == null) return string.Empty;
        try
        {
            return (await _queryExpander(query, cancellationToken).ConfigureAwait(false) ?? string.Empty).Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 網路或模型失敗時靜默降級回離線 BM25，不中斷查詢工具。
            return string.Empty;
        }
    }

    private async Task<string> JudgeSafeAsync(string query, IReadOnlyList<WikiSearchHit> hits, CancellationToken cancellationToken)
    {
        if (_judge == null) return "SUFFICIENT";
        try
        {
            return (await _judge(query, hits, cancellationToken).ConfigureAwait(false) ?? string.Empty).Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 判斷失敗時停止擴展，直接沿用已檢索到的條目。
            return "SUFFICIENT";
        }
    }

    private static Func<string, CancellationToken, Task<string>> CreateChatExpander(IChatClient chatClient)
    {
        return async (query, ct) =>
        {
            ChatResponse response = await chatClient.GetResponseAsync(
                ExpansionPromptPrefix + query,
                new ChatOptions { MaxOutputTokens = 48, Temperature = 0f },
                ct).ConfigureAwait(false);
            return response.Text?.Trim() ?? string.Empty;
        };
    }

    private static Func<string, IReadOnlyList<WikiSearchHit>, CancellationToken, Task<string>> CreateChatJudge(IChatClient chatClient)
    {
        return async (query, hits, ct) =>
        {
            var sb = new StringBuilder(JudgePromptPrefix);
            sb.Append("Question: ").AppendLine(query);
            sb.AppendLine("Retrieved articles:");
            foreach (WikiDocument doc in hits.Take(5).Select(hit => hit.Document))
            {
                string summary = doc.Overview.Length > 140 ? doc.Overview[..140] : doc.Overview;
                sb.Append("- ").Append(doc.Title).Append(": ").AppendLine(summary);
            }
            ChatResponse response = await chatClient.GetResponseAsync(
                sb.ToString(),
                new ChatOptions { MaxOutputTokens = 32, Temperature = 0f },
                ct).ConfigureAwait(false);
            return response.Text?.Trim() ?? "SUFFICIENT";
        };
    }
}
