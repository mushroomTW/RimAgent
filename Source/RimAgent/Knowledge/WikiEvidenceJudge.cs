using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RimAgent.Knowledge;

public sealed record EvidenceJudgment(IReadOnlyList<int> SelectedIndices, bool Sufficient, bool UsedDecisionModel = false);

public interface IWikiEvidenceJudge
{
    Task<EvidenceJudgment> EvaluateAsync(
        string query,
        IReadOnlyList<WikiBlockHit> candidates,
        CancellationToken cancellationToken = default);
}

public sealed class LexicalEvidenceJudge : IWikiEvidenceJudge
{
    private const double MinRelativeScore = 0.35;
    private const double HighConfidenceSingleHopScore = 85.0;
    private const double MinQueryTokenCoverage = 0.75;

    public static LexicalEvidenceJudge Instance { get; } = new();

    public Task<EvidenceJudgment> EvaluateAsync(
        string query,
        IReadOnlyList<WikiBlockHit> candidates,
        CancellationToken cancellationToken = default)
    {
        if (candidates == null || candidates.Count == 0)
            return Task.FromResult(new EvidenceJudgment([], Sufficient: true));

        double topScore = candidates[0].Score;
        double cutoff = topScore * MinRelativeScore;
        var selected = new List<int> { 0 };
        for (int i = 1; i < candidates.Count && selected.Count < 4; i++)
        {
            if (candidates[i].Score >= cutoff)
                selected.Add(i);
        }

        double coverage = ComputeQueryCoverage(query, candidates[0].Block);
        bool sufficient = topScore >= HighConfidenceSingleHopScore && selected.Count == 1 && coverage >= MinQueryTokenCoverage;
        return Task.FromResult(new EvidenceJudgment(selected, Sufficient: sufficient));
    }

    private static double ComputeQueryCoverage(string query, WikiBlock block)
    {
        List<string> queryTokens = [.. WikiBm25Index.Tokenize(query).Distinct(StringComparer.Ordinal)];
        if (queryTokens.Count == 0) return 1.0;

        var blockTokens = new HashSet<string>(WikiBm25Index.Tokenize(block.Document.Title), StringComparer.Ordinal);
        foreach (string alias in block.Document.Aliases)
            blockTokens.UnionWith(WikiBm25Index.Tokenize(alias));
        blockTokens.UnionWith(WikiBm25Index.Tokenize(block.SectionHeading));
        blockTokens.UnionWith(WikiBm25Index.Tokenize(block.Text));

        int matched = queryTokens.Count(blockTokens.Contains);
        return (double)matched / queryTokens.Count;
    }
}
