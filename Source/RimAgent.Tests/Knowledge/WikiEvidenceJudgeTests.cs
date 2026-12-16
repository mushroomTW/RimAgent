using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Knowledge;

namespace RimAgent.Tests.Knowledge;

[TestFixture]
public class WikiEvidenceJudgeTests
{
    private sealed class StubDecisionService : IDecisionService
    {
        private readonly System.Func<string, DecisionPlan, DecisionResult> _handler;

        public StubDecisionService(System.Func<string, DecisionPlan, DecisionResult> handler)
        {
            _handler = handler;
        }

        public int CallCount { get; private set; }
        public DecisionPlan LastPlan { get; private set; }

        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastPlan = plan;
            return Task.FromResult(_handler(state, plan));
        }
    }

    private static IReadOnlyList<WikiBlockHit> MakeCandidates()
    {
        var doc1 = new WikiDocument { Title = "Deep drill", Overview = "Extracts underground minerals." };
        var doc2 = new WikiDocument { Title = "Noise article", Overview = "Unrelated decorative plant." };
        var doc3 = new WikiDocument { Title = "Ground-penetrating scanner", Overview = "Finds underground deposits for deep drills." };
        return
        [
            new WikiBlockHit(new WikiBlock(0, "s", doc1, "Overview", 0, doc1.Overview), 40.0),
            new WikiBlockHit(new WikiBlock(1, "s", doc2, "Overview", 0, doc2.Overview), 22.0),
            new WikiBlockHit(new WikiBlock(2, "s", doc3, "Overview", 0, doc3.Overview), 20.0),
        ];
    }

    [Test]
    public async Task DecisionJudgeEvaluatesAllCandidatesInSingleBatchPlan()
    {
        var stub = new StubDecisionService((_, plan) => new DecisionResult(new Dictionary<string, DecisionAnswer>
        {
            ["ev_0"] = new DecisionAnswer { Probability = 0.92 },
            ["ev_1"] = new DecisionAnswer { Probability = 0.08 },
            ["ev_2"] = new DecisionAnswer { Probability = 0.85 },
            ["sufficient"] = new DecisionAnswer { Probability = 0.80 },
        }));

        var judge = new DecisionWikiEvidenceJudge(stub);
        EvidenceJudgment result = await judge.EvaluateAsync("deep drill scanner", MakeCandidates());

        Assert.That(stub.CallCount, Is.EqualTo(1));
        Assert.That(stub.LastPlan.Questions, Has.Count.EqualTo(4));
        Assert.That(result.UsedDecisionModel, Is.True);
        Assert.That(result.SelectedIndices, Is.EqualTo((int[])[0, 2]));
        Assert.That(result.Sufficient, Is.True);
    }

    [Test]
    public async Task DecisionJudgeRetainsTop1WhenAllCandidatesAreRejected()
    {
        var stub = new StubDecisionService((_, _) => new DecisionResult(new Dictionary<string, DecisionAnswer>
        {
            ["ev_0"] = new DecisionAnswer { Probability = 0.10 },
            ["ev_1"] = new DecisionAnswer { Probability = 0.05 },
            ["ev_2"] = new DecisionAnswer { Probability = 0.02 },
            ["sufficient"] = new DecisionAnswer { Probability = 0.10 },
        }));

        var judge = new DecisionWikiEvidenceJudge(stub);
        EvidenceJudgment result = await judge.EvaluateAsync("obscure query", MakeCandidates());

        Assert.That(result.SelectedIndices, Is.EqualTo((int[])[0]));
        Assert.That(result.Sufficient, Is.False);
    }

    [Test]
    public async Task DecisionJudgeFallsBackToLexicalOnUnavailableException()
    {
        var stub = new StubDecisionService((_, _) => throw new DecisionUnavailableException("offline"));
        var judge = new DecisionWikiEvidenceJudge(stub);

        EvidenceJudgment result = await judge.EvaluateAsync("deep drill", MakeCandidates());

        Assert.That(result.UsedDecisionModel, Is.False);
        Assert.That(result.SelectedIndices, Is.Not.Empty);
        Assert.That(result.SelectedIndices[0], Is.EqualTo(0));
    }
}
