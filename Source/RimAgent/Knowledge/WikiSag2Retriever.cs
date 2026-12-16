using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

public sealed class WikiMultiHopResult
{
    public IReadOnlyList<WikiBlockHit> EvidenceBlocks { get; init; } = [];
    public int HopsExecuted { get; init; }
    public IReadOnlyList<string> AssociativeTerms { get; init; } = [];
    public bool UsedLlmExpansion { get; init; }
    public string ExpandedQuery { get; init; } = string.Empty;
    public bool UsedDecisionJudge { get; init; }
    public double ElapsedMs { get; init; }
}

public sealed class WikiSag2Retriever
{
    public const double DefaultConfidenceThreshold = 35.0;

    private const string ExpansionPromptPrefix =
        "Translate the following RimWorld game query into 3 to 5 concise English RimWorld wiki terms " +
        "(official item/building/mechanic article titles). Output ONLY the English terms separated by spaces, no punctuation or explanation.\nQuery: ";

    private readonly WikiBm25Index _index;
    private readonly Func<string, CancellationToken, Task<string>>? _queryExpander;
    private readonly Func<string, IReadOnlyList<WikiSearchHit>, CancellationToken, Task<string>>? _legacyJudge;
    private readonly Func<IWikiEvidenceJudge?>? _evidenceJudgeFactory;

    public WikiSag2Retriever(
        WikiBm25Index index,
        IChatClient? chatClient = null,
        WikiRetrievalMode mode = WikiRetrievalMode.Hybrid,
        double confidenceThreshold = DefaultConfidenceThreshold,
        Func<IWikiEvidenceJudge?>? evidenceJudgeFactory = null)
        : this(
            index,
            chatClient != null ? CreateChatExpander(chatClient) : null,
            judge: null,
            mode: mode,
            confidenceThreshold: confidenceThreshold,
            evidenceJudgeFactory: evidenceJudgeFactory)
    {
    }

    public WikiSag2Retriever(
        WikiBm25Index index,
        Func<string, CancellationToken, Task<string>>? queryExpander,
        Func<string, IReadOnlyList<WikiSearchHit>, CancellationToken, Task<string>>? judge = null,
        WikiRetrievalMode mode = WikiRetrievalMode.Hybrid,
        double confidenceThreshold = DefaultConfidenceThreshold,
        Func<IWikiEvidenceJudge?>? evidenceJudgeFactory = null)
    {
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _queryExpander = queryExpander;
        _legacyJudge = judge;
        _evidenceJudgeFactory = evidenceJudgeFactory;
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

        (IReadOnlyList<WikiBlockHit> blocks, bool usedLlm, string expanded) =
            await SearchBlocksCoreAsync(query, topK * 4, excludedBlockIds: null, cancellationToken).ConfigureAwait(false);
        return Finish(sw, WikiBm25Index.DeduplicateDocuments(blocks, topK), usedLlm, expanded);
    }

    public async Task<WikiMultiHopResult> RetrieveMultiHopAsync(
        string query,
        int topK = 5,
        int maxHops = 2,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(query) || topK <= 0)
        {
            sw.Stop();
            return new WikiMultiHopResult { ElapsedMs = sw.Elapsed.TotalMilliseconds };
        }

        int clampedHops = Math.Clamp(maxHops, 1, 2);
        (IReadOnlyList<WikiBlockHit> hop1Candidates, bool usedLlm, string expandedQuery) =
            await SearchBlocksCoreAsync(query, Math.Max(topK * 2, 6), excludedBlockIds: null, cancellationToken).ConfigureAwait(false);

        if (hop1Candidates.Count == 0)
        {
            sw.Stop();
            return new WikiMultiHopResult
            {
                HopsExecuted = 1,
                UsedLlmExpansion = usedLlm,
                ExpandedQuery = expandedQuery,
                ElapsedMs = sw.Elapsed.TotalMilliseconds
            };
        }

        IWikiEvidenceJudge judge = _evidenceJudgeFactory?.Invoke() ?? LexicalEvidenceJudge.Instance;
        EvidenceJudgment hop1Judgment = await EvaluateSafeAsync(judge, query, hop1Candidates, cancellationToken).ConfigureAwait(false);
        List<WikiBlockHit> evidence = SelectDistinctBlocks(hop1Candidates, hop1Judgment.SelectedIndices, hop: 1, limit: topK);
        bool usedDecision = hop1Judgment.UsedDecisionModel;

        if (clampedHops < 2 || hop1Judgment.Sufficient)
        {
            sw.Stop();
            return new WikiMultiHopResult
            {
                EvidenceBlocks = evidence,
                HopsExecuted = 1,
                UsedLlmExpansion = usedLlm,
                ExpandedQuery = expandedQuery,
                UsedDecisionJudge = usedDecision,
                ElapsedMs = sw.Elapsed.TotalMilliseconds
            };
        }

        IReadOnlyList<string> associativeTerms = _index.ExtractAssociativeTerms(evidence, query, maxTerms: 8);
        if (associativeTerms.Count == 0)
        {
            sw.Stop();
            return new WikiMultiHopResult
            {
                EvidenceBlocks = evidence,
                HopsExecuted = 1,
                UsedLlmExpansion = usedLlm,
                ExpandedQuery = expandedQuery,
                UsedDecisionJudge = usedDecision,
                ElapsedMs = sw.Elapsed.TotalMilliseconds
            };
        }

        var excludedIds = new HashSet<int>(evidence.Select(e => e.Block.BlockId));
        var hop1Titles = new HashSet<string>(evidence.Select(e => e.Block.Document.Title), StringComparer.OrdinalIgnoreCase);
        string hop2Query = string.Join(' ', associativeTerms);
        IReadOnlyList<WikiBlockHit> hop2Raw = _index.SearchBlocks(hop2Query, Math.Max(topK * 2, 6), excludedIds);

        // 第 2 跳優先收錄尚未出現的新條目區塊，發揮跨條目證據鏈價值
        List<WikiBlockHit> hop2Candidates = [.. hop2Raw
            .OrderByDescending(h => !hop1Titles.Contains(h.Block.Document.Title))
            .ThenByDescending(h => h.Score)
            .Take(Math.Max(topK, 4))];

        if (hop2Candidates.Count > 0)
        {
            EvidenceJudgment hop2Judgment = await EvaluateSafeAsync(judge, query, hop2Candidates, cancellationToken).ConfigureAwait(false);
            usedDecision |= hop2Judgment.UsedDecisionModel;
            int hop2Budget = Math.Max(2, topK + 3 - evidence.Count);
            List<WikiBlockHit> hop2Selected = SelectDistinctBlocks(hop2Candidates, hop2Judgment.SelectedIndices, hop: 2, limit: hop2Budget);
            evidence.AddRange(hop2Selected);
        }

        sw.Stop();
        return new WikiMultiHopResult
        {
            EvidenceBlocks = evidence,
            HopsExecuted = 2,
            AssociativeTerms = associativeTerms,
            UsedLlmExpansion = usedLlm,
            ExpandedQuery = expandedQuery,
            UsedDecisionJudge = usedDecision,
            ElapsedMs = sw.Elapsed.TotalMilliseconds
        };
    }

    public async Task<WikiSag2Result> JudgeAndExpandAsync(string query, int topK = 5, int maxHops = 2, CancellationToken cancellationToken = default)
    {
        if (_legacyJudge == null)
        {
            WikiMultiHopResult multi = await RetrieveMultiHopAsync(query, topK, maxHops, cancellationToken).ConfigureAwait(false);
            return new WikiSag2Result
            {
                Hits = WikiBm25Index.DeduplicateDocuments(multi.EvidenceBlocks, topK + 3),
                HopsExecuted = multi.HopsExecuted,
                ExpandedQueries = multi.AssociativeTerms,
                Sufficient = multi.EvidenceBlocks.Count > 0
            };
        }

        int clampedHops = Math.Max(1, maxHops);
        WikiSearchResult first = await SearchAsync(query, topK, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<WikiSearchHit> accumulated = first.Hits;
        var expandedQueries = new List<string>();
        int hops = 1;
        bool sufficient = accumulated.Count > 0;

        while (hops < clampedHops)
        {
            string verdict = await LegacyJudgeSafeAsync(query, accumulated, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(verdict) || verdict.StartsWith("SUFFICIENT", StringComparison.OrdinalIgnoreCase))
            {
                sufficient = true;
                break;
            }

            sufficient = false;
            expandedQueries.Add(verdict);
            WikiSearchResult next = await SearchAsync(verdict, topK, cancellationToken).ConfigureAwait(false);
            accumulated = MergeDocumentHits(accumulated, next.Hits, topK + 3);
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

    private async Task<(IReadOnlyList<WikiBlockHit> Hits, bool UsedLlm, string ExpandedQuery)> SearchBlocksCoreAsync(
        string query,
        int topK,
        IReadOnlySet<int>? excludedBlockIds,
        CancellationToken cancellationToken)
    {
        bool hasCjk = WikiBm25Index.ContainsCjk(query);

        if (Mode == WikiRetrievalMode.QueryExpansionOnly)
        {
            if (hasCjk && _queryExpander != null)
            {
                string expanded = await ExpandSafeAsync(query, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<WikiBlockHit> hits = _index.SearchBlocks(string.IsNullOrWhiteSpace(expanded) ? query : expanded, topK, excludedBlockIds);
                return (hits, true, expanded);
            }
            return (_index.SearchBlocks(query, topK, excludedBlockIds), false, string.Empty);
        }

        IReadOnlyList<WikiBlockHit> primary = _index.SearchBlocks(query, topK, excludedBlockIds);
        if (Mode == WikiRetrievalMode.BilingualIndexOnly || !hasCjk || _queryExpander == null || (primary.Count > 0 && primary[0].Score >= ConfidenceThreshold))
            return (primary, false, string.Empty);

        string fallbackTerms = await ExpandSafeAsync(query, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(fallbackTerms))
            return (primary, true, string.Empty);

        IReadOnlyList<WikiBlockHit> expandedHits = _index.SearchBlocks(fallbackTerms, topK, excludedBlockIds);
        return (MergeBlockHits(primary, expandedHits, topK), true, fallbackTerms);
    }

    private static List<WikiBlockHit> SelectDistinctBlocks(
        IReadOnlyList<WikiBlockHit> candidates,
        IReadOnlyList<int> selectedIndices,
        int hop,
        int limit)
    {
        var result = new List<WikiBlockHit>(Math.Min(limit, candidates.Count));
        var seenBlocks = new HashSet<int>();
        foreach (int idx in selectedIndices)
        {
            if (idx < 0 || idx >= candidates.Count) continue;
            WikiBlockHit hit = candidates[idx];
            if (seenBlocks.Add(hit.Block.BlockId))
            {
                result.Add(hit with { Hop = hop });
                if (result.Count >= limit) break;
            }
        }
        if (result.Count == 0 && candidates.Count > 0)
            result.Add(candidates[0] with { Hop = hop });
        return result;
    }

    private static IReadOnlyList<WikiBlockHit> MergeBlockHits(
        IReadOnlyList<WikiBlockHit> primary,
        IReadOnlyList<WikiBlockHit> expanded,
        int topK)
    {
        var byId = new Dictionary<int, WikiBlockHit>();
        foreach (WikiBlockHit hit in expanded)
            byId[hit.Block.BlockId] = hit;
        foreach (WikiBlockHit hit in primary)
        {
            if (byId.TryGetValue(hit.Block.BlockId, out WikiBlockHit? existing))
                byId[hit.Block.BlockId] = new WikiBlockHit(hit.Block, Math.Max(existing.Score, hit.Score) + (Math.Min(existing.Score, hit.Score) * 0.25));
            else
                byId[hit.Block.BlockId] = hit;
        }
        return [.. byId.Values.OrderByDescending(h => h.Score).Take(topK)];
    }

    private static IReadOnlyList<WikiSearchHit> MergeDocumentHits(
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

    private static async Task<EvidenceJudgment> EvaluateSafeAsync(
        IWikiEvidenceJudge judge,
        string query,
        IReadOnlyList<WikiBlockHit> candidates,
        CancellationToken cancellationToken)
    {
        try
        {
            return await judge.EvaluateAsync(query, candidates, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return await LexicalEvidenceJudge.Instance.EvaluateAsync(query, candidates, cancellationToken).ConfigureAwait(false);
        }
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

    private async Task<string> LegacyJudgeSafeAsync(string query, IReadOnlyList<WikiSearchHit> hits, CancellationToken cancellationToken)
    {
        if (_legacyJudge == null) return "SUFFICIENT";
        try
        {
            return (await _legacyJudge(query, hits, cancellationToken).ConfigureAwait(false) ?? string.Empty).Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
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
}
