using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Knowledge;

namespace RimAgent.Agent;

public sealed class DecisionWikiEvidenceJudge : IWikiEvidenceJudge
{
    private const int MaxCandidatesEvaluated = 6;
    private const int ExcerptChars = 240;
    private const double EvidenceThreshold = 0.40;
    private const double SufficientThreshold = 0.65;

    private readonly IDecisionService _service;

    public DecisionWikiEvidenceJudge(IDecisionService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public async Task<EvidenceJudgment> EvaluateAsync(
        string query,
        IReadOnlyList<WikiBlockHit> candidates,
        CancellationToken cancellationToken = default)
    {
        if (candidates == null || candidates.Count == 0)
            return new EvidenceJudgment([], Sufficient: true, UsedDecisionModel: false);

        int count = Math.Min(candidates.Count, MaxCandidatesEvaluated);
        var state = new StringBuilder();
        state.Append("Question: ").AppendLine(query);
        state.AppendLine("Candidate passages:");
        var questions = new List<DecisionQuestion>(count + 1);

        for (int i = 0; i < count; i++)
        {
            WikiBlock block = candidates[i].Block;
            string excerpt = CompactExcerpt(block.Text, ExcerptChars);
            state.AppendLine(CultureInfo.InvariantCulture, $"[{i}] {block.Document.Title} > {block.SectionHeading}: {excerpt}");
            questions.Add(DecisionQuestion.Noul(
                string.Create(CultureInfo.InvariantCulture, $"ev_{i}"),
                string.Create(CultureInfo.InvariantCulture, $"Does candidate [{i}] contain direct facts, stats, prerequisites, or mechanics useful for answering the question?"),
                whenTrue: "Relevant evidence or intermediate link for the question",
                whenFalse: "Unrelated or redundant"));
        }

        questions.Add(DecisionQuestion.Noul(
            "sufficient",
            "Do the relevant candidates above already contain complete evidence to answer every part of the question without needing a second lookup for another article?",
            whenTrue: "Complete answer is already covered",
            whenFalse: "Missing a linked prerequisite, workbench, or second concept"));

        try
        {
            DecisionResult result = await _service.EvaluateAsync(state.ToString(), new DecisionPlan { Questions = questions }, cancellationToken).ConfigureAwait(false);
            var selected = new List<int>();
            for (int i = 0; i < count; i++)
            {
                string id = string.Create(CultureInfo.InvariantCulture, $"ev_{i}");
                if (result.TryGet(id, out DecisionAnswer? ans) && (ans.Probability ?? 0.0) >= EvidenceThreshold)
                    selected.Add(i);
            }

            // 保底保留 Top-1 BM25，避免小模型過於保守造成 0 命中回歸。
            if (selected.Count == 0) selected.Add(0);

            bool sufficient = result.TryGet("sufficient", out DecisionAnswer? suf) && (suf.Probability ?? 0.0) >= SufficientThreshold;
            return new EvidenceJudgment(selected, sufficient, UsedDecisionModel: true);
        }
        catch (DecisionUnavailableException)
        {
            return await LexicalEvidenceJudge.Instance.EvaluateAsync(query, candidates, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string CompactExcerpt(string text, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string single = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return single.Length <= maxLen ? single : single[..maxLen] + "…";
    }
}
