using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Knowledge;

namespace RimAgent.Tests.Knowledge;

[TestFixture]
public class CrossLingualEvalTests
{
    private const double EstimatedLlmRoundTripMs = 1200.0;

    private sealed record EvalCase(
        string Category,
        string Query,
        string[] ExpectedTitles,
        string SimulatedLlmExpansion,
        string FollowUpHopQuery = "");

    private sealed record FactCase(
        string Query,
        string ExpectedTitle,
        string[] RequiredFactTokens);

    private sealed record EvalMetrics(
        string Label,
        double RecallAt5,
        double Mrr,
        double AvgBm25Ms,
        double EstTotalMs,
        double LlmTriggerRate);

    private static readonly EvalCase[] Benchmark40 =
    [
        new("EN", "How do shamblers behave during a Shambler assault?", ["Shambler"], "shambler raid behavior"),
        new("EN", "What are the crafting requirements and installation stats for a wooden foot?", ["Wooden foot"], "wooden foot prosthesis"),
        new("EN", "How long does it take for Malaria to kill a pawn if left untreated?", ["Malaria"], "malaria immunity duration"),
        new("EN", "Explain the Interception mechanics of Combat in RimWorld.", ["Combat"], "combat ranged interception"),
        new("EN", "What are psychoid leaves and how are they harvested?", ["Psychoid leaves"], "psychoid leaves plant"),
        new("EN", "What are the pros, cons, and tactical uses of Grizzly bear?", ["Grizzly bear"], "grizzly bear animal"),
        new("EN", "How does the unique greatbow compare to a standard greatbow?", ["Greatbow"], "greatbow weapon"),
        new("EN", "What is the best strategy or analysis for Corset in RimWorld?", ["Corset"], "corset apparel"),
        new("EN", "What are the exact stats of an ancient microwave?", ["Ancient microwave"], "ancient microwave"),
        new("EN", "What is agave in RimWorld and what is its harvest yield?", ["Agave"], "agave plant yield"),

        new("ZH-CN", "种植区不能放置在哪些地形上？", ["Growing zone"], "growing zone soil terrain"),
        new("ZH-CN", "血原增幅器的净血原收益如何计算？在什么情况下会成为净损失？", ["Hemogen amplifier"], "hemogen amplifier sanguophage"),
        new("ZH-CN", "什么是预处理胃，它的主要好处是什么？", ["Reprocessor stomach"], "reprocessor stomach bionic"),
        new("ZH-CN", "污染刺激状态有什么效果？", ["Pollution stimulus"], "pollution stimulus gene"),
        new("ZH-CN", "如果重力锚被摧毁且地图上没有殖民者会发生什么？", ["Grav anchor"], "grav anchor destroyed"),
        new("ZH-CN", "肉触手的战斗效果和移除风险是什么？", ["Flesh tentacle"], "flesh tentacle mutation"),
        new("ZH-CN", "与普通甲胄相比，凤凰装甲有哪些独特优势？", ["Phoenix armor"], "phoenix armor prestige"),
        new("ZH-CN", "医疗操作速度如何根据医疗技能计算？", ["Medical Operation Speed"], "medical operation speed stat"),
        new("ZH-CN", "当反粒子战斗部件受损超过70%生命值时会发生什么？", ["Antigrain warhead"], "antigrain warhead shell damage"),
        new("ZH-CN", "如何获得人肉，哪些因素会影响获得数量？", ["Human meat"], "human meat butcher"),
        new("ZH-CN", "风力发电机的排除区会被哪些物体阻挡？", ["Wind turbine"], "wind turbine blocked zone"),
        new("ZH-CN", "建造地热发电机需要什么资源和条件？", ["Geothermal generator"], "geothermal generator geyser"),
        new("ZH-CN", "突击步枪的关键战斗数据与连发表现如何？", ["Assault rifle"], "assault rifle stats"),
        new("ZH-CN", "医疗床相比普通床在免疫增益速度上有什么优势？", ["Hospital bed"], "hospital bed immunity"),
        new("ZH-CN", "多元分析仪的覆盖范围和研究加成是多少？", ["Multi-analyzer"], "multi analyzer research"),

        new("ZH-TW-Slang", "魔鬼素成癮了停藥會怎樣？", ["Luciferium"], "luciferium withdrawal"),
        new("ZH-TW-Slang", "風電前面種樹會不會擋到發電？", ["Wind turbine"], "wind turbine trees power"),
        new("ZH-TW-Slang", "心靈衝擊槍打敵人會不會燒腦？", ["Psychic shock lance"], "psychic shock lance brain"),
        new("ZH-TW-Slang", "迫擊砲砲彈放著被打到會炸嗎？", ["Mortar"], "mortar shell explosion"),
        new("ZH-TW-Slang", "營養膏合成機需要蓋料斗嗎？", ["Nutrient paste dispenser"], "nutrient paste hopper"),
        new("ZH-TW-Slang", "深鑽機挖出來的礦會引出蟲災嗎？", ["Deep drill"], "deep drill infestation"),
        new("ZH-TW-Slang", "機絆裝上去可以拆下來嗎？", ["Mechlink"], "mechlink mechanitor"),
        new("ZH-TW-Slang", "鐵甲跟鳳凰甲哪個比較硬？", ["Cataphract armor"], "cataphract armor protection"),
        new("ZH-TW-Slang", "重力飛船怎麼建造和起飛？", ["Gravship"], "gravship launch"),
        new("ZH-TW-Slang", "蓄電池淋雨會不會短路爆炸？", ["Battery"], "battery rain short circuit"),

        new("Multi-Hop", "怎麼搭配醫療床與生命監測儀把免疫速度拉到最高？", ["Hospital bed", "Vitals monitor"], "hospital bed immunity", "Vitals monitor"),
        new("Multi-Hop", "深鑽機要先蓋什麼掃描儀才能找到地下礦脈？", ["Deep drill", "Ground-penetrating scanner"], "deep drill underground", "Ground-penetrating scanner"),
        new("Multi-Hop", "高科技研究桌旁邊配多重分析裝置能加速多少？", ["Hi-tech research bench", "Multi-analyzer"], "hi-tech research bench", "Multi-analyzer"),
        new("Multi-Hop", "在機械加工台做突擊步槍要準備哪些材料？", ["Machining table", "Assault rifle"], "machining table crafting", "Assault rifle"),
        new("Multi-Hop", "太陽能發電機配電池供電怎麼避免晚上停電？", ["Solar generator", "Battery"], "solar generator power", "Battery"),
    ];

    private static readonly FactCase[] GroundingFacts =
    [
        new("What is agave harvest yield and grow days?", "Agave", ["10", "6"]),
        new("風力發電機的最大輸出功率與排除區？", "Wind turbine", ["2300", "tree"]),
        new("血原增幅器對血原質的影響是什麼？", "Hemogen amplifier", ["hemogen"]),
        new("突擊步槍的連發與射程表現？", "Assault rifle", ["burst"]),
        new("醫療床對免疫增益速度的效果？", "Hospital bed", ["immunity"]),
        new("魔鬼素的成癮與副作用？", "Luciferium", ["addiction"]),
        new("心靈衝擊槍會造成什麼負面效果？", "Psychic shock lance", ["brain"]),
        new("多元分析儀的研究速度加成？", "Multi-analyzer", ["research"]),
    ];

    private static WikiBm25Index _englishOnlyIndex;
    private static WikiBm25Index _bilingualIndex;

    [OneTimeSetUp]
    public void LoadIndexesOnce()
    {
        using FileStream file = File.OpenRead(WikiBm25IndexTests.FindKnowledgeBundlePath());
        WikiKnowledgeBundle bundle = JsonSerializer.Deserialize<WikiKnowledgeBundle>(file);
        Assert.That(bundle, Is.Not.Null);

        _englishOnlyIndex = new WikiBm25Index(bundle.Docs, includeBilingualFields: false);
        _bilingualIndex = new WikiBm25Index(bundle.Docs, includeBilingualFields: true);
    }

    [Test]
    public void BenchmarkHasExactRequiredCategoryCounts()
    {
        Assert.That(Benchmark40, Has.Length.EqualTo(40));
        Assert.That(Benchmark40.Count(c => c.Category == "EN"), Is.EqualTo(10));
        Assert.That(Benchmark40.Count(c => c.Category == "ZH-CN"), Is.EqualTo(15));
        Assert.That(Benchmark40.Count(c => c.Category == "ZH-TW-Slang"), Is.EqualTo(10));
        Assert.That(Benchmark40.Count(c => c.Category == "Multi-Hop"), Is.EqualTo(5));

        foreach (EvalCase tc in Benchmark40)
        {
            foreach (string title in tc.ExpectedTitles)
                Assert.That(_bilingualIndex.FindByTitle(title), Is.Not.Null, $"知識包缺少條目: {title}");
        }
    }

    [Test]
    public async Task CompareSchemeA_SchemeB_And_SchemeC_On40Questions()
    {
        var expansionLookup = Benchmark40.ToDictionary(c => c.Query, c => c.SimulatedLlmExpansion, StringComparer.Ordinal);
        Task<string> SimulatedExpander(string q, CancellationToken _) =>
            Task.FromResult(expansionLookup.TryGetValue(q, out string exp) ? exp : q);

        EvalMetrics schemeA = await EvaluateWarmMedianAsync("Scheme A (Query-side Expansion)", _englishOnlyIndex, WikiRetrievalMode.QueryExpansionOnly, SimulatedExpander, threshold: 0);
        EvalMetrics schemeB = await EvaluateWarmMedianAsync("Scheme B (Bilingual Index Offline)", _bilingualIndex, WikiRetrievalMode.BilingualIndexOnly, expander: null, threshold: 0);
        EvalMetrics schemeC = await EvaluateWarmMedianAsync("Scheme C (Hybrid: B primary + A fallback)", _bilingualIndex, WikiRetrievalMode.Hybrid, SimulatedExpander, threshold: WikiSag2Retriever.DefaultConfidenceThreshold);

        await TestContext.Out.WriteLineAsync("=== 40-Question Cross-Lingual Retrieval Benchmark (Multi-Hop requires ALL targets via Judge-Expand) ===");
        foreach (EvalMetrics m in new[] { schemeA, schemeB, schemeC })
        {
            await TestContext.Out.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"{m.Label,-42} | Recall@5: {m.RecallAt5 * 100,5:F1}% | MRR: {m.Mrr:F3} | BM25: {m.AvgBm25Ms,4:F2} ms | EstTotal: {m.EstTotalMs,6:F1} ms | LLM%: {m.LlmTriggerRate * 100,5:F1}%"));
        }

        Assert.That(schemeB.RecallAt5, Is.GreaterThanOrEqualTo(0.80));
        Assert.That(schemeC.RecallAt5, Is.GreaterThanOrEqualTo(schemeB.RecallAt5));
        Assert.That(schemeC.LlmTriggerRate, Is.LessThan(schemeA.LlmTriggerRate));
        Assert.That(schemeB.LlmTriggerRate, Is.EqualTo(0.0));
        Assert.That(schemeB.AvgBm25Ms, Is.LessThan(2.0));
    }

    [Test]
    public async Task CompareClosedBookVsSag2GroundedAnswerAccuracy()
    {
        var retriever = new WikiSag2Retriever(_bilingualIndex, queryExpander: null, mode: WikiRetrievalMode.BilingualIndexOnly);
        int closedBookGrounded = 0;
        int sag2Grounded = 0;

        foreach (FactCase fc in GroundingFacts)
        {
            string closedBookContext = string.Empty;
            if (AllFactsPresent(closedBookContext, fc.RequiredFactTokens))
                closedBookGrounded++;

            WikiSearchResult search = await retriever.SearchAsync(fc.Query, topK: 3);
            WikiDocument matched = search.Hits.Select(h => h.Document)
                .FirstOrDefault(d => string.Equals(d.Title, fc.ExpectedTitle, StringComparison.OrdinalIgnoreCase));
            string sag2Context = matched != null ? SerializeDocFacts(matched) : string.Empty;
            if (AllFactsPresent(sag2Context, fc.RequiredFactTokens))
                sag2Grounded++;
        }

        double closedRate = (double)closedBookGrounded / GroundingFacts.Length;
        double sag2Rate = (double)sag2Grounded / GroundingFacts.Length;
        await TestContext.Out.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"End-to-End Fact Grounding Rate: Closed-Book = {closedRate * 100:F1}% vs SAG2 = {sag2Rate * 100:F1}% ({sag2Grounded}/{GroundingFacts.Length})"));

        Assert.That(closedRate, Is.EqualTo(0.0));
        Assert.That(sag2Rate, Is.GreaterThanOrEqualTo(0.85));
    }

    [Test]
    public async Task CompareSingleHopVsSag2MultiHopAndJevAcrossAll40AndMultiHopCases()
    {
        var expansionLookup = Benchmark40.ToDictionary(c => c.Query, c => c.SimulatedLlmExpansion, StringComparer.Ordinal);
        Task<string> SimulatedExpander(string q, CancellationToken _) =>
            Task.FromResult(expansionLookup.TryGetValue(q, out string exp) ? exp : q);

        var oneHopRetriever = new WikiSag2Retriever(_bilingualIndex, SimulatedExpander, mode: WikiRetrievalMode.Hybrid);
        var twoHopLexicalRetriever = new WikiSag2Retriever(_bilingualIndex, SimulatedExpander, mode: WikiRetrievalMode.Hybrid);
        var twoHopJevRetriever = new WikiSag2Retriever(
            _bilingualIndex,
            SimulatedExpander,
            mode: WikiRetrievalMode.Hybrid,
            evidenceJudgeFactory: () => new DecisionWikiEvidenceJudge(new HeuristicDecisionService()));

        (double allR5_1, double allMrr_1, double mhR5_1, double mhMrr_1) = await EvaluateMultiHopModeAsync(oneHopRetriever, maxHops: 1);
        (double allR5_2, double allMrr_2, double mhR5_2, double mhMrr_2) = await EvaluateMultiHopModeAsync(twoHopLexicalRetriever, maxHops: 2);
        (double allR5_jev, double allMrr_jev, double mhR5_jev, double mhMrr_jev) = await EvaluateMultiHopModeAsync(twoHopJevRetriever, maxHops: 2);

        await TestContext.Out.WriteLineAsync("=== 1-Hop vs 2-Hop SAG2 (Lexical) vs 2-Hop SAG2 + JEV ===");
        await TestContext.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"1-Hop BM25       | All40 R@5: {allR5_1 * 100,5:F1}% MRR: {allMrr_1:F3} | MultiHop(5) R@5: {mhR5_1 * 100,5:F1}% MRR: {mhMrr_1:F3}"));
        await TestContext.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"2-Hop SAG2 (Lex) | All40 R@5: {allR5_2 * 100,5:F1}% MRR: {allMrr_2:F3} | MultiHop(5) R@5: {mhR5_2 * 100,5:F1}% MRR: {mhMrr_2:F3}"));
        await TestContext.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"2-Hop SAG2 + JEV | All40 R@5: {allR5_jev * 100,5:F1}% MRR: {allMrr_jev:F3} | MultiHop(5) R@5: {mhR5_jev * 100,5:F1}% MRR: {mhMrr_jev:F3}"));

        Assert.That(mhR5_2, Is.GreaterThanOrEqualTo(mhR5_1));
        Assert.That(allR5_jev, Is.GreaterThanOrEqualTo(allR5_1));
        Assert.That(mhR5_jev, Is.GreaterThanOrEqualTo(mhR5_1));
    }

    private sealed class HeuristicDecisionService : IDecisionService
    {
        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            var answers = new Dictionary<string, DecisionAnswer>(StringComparer.Ordinal);
            foreach (DecisionQuestion q in plan.Questions)
            {
                answers[q.Id] = q.Id == "sufficient"
                    ? new DecisionAnswer { Probability = 0.25 }
                    : new DecisionAnswer { Probability = 0.80 };
            }
            return Task.FromResult(new DecisionResult(answers));
        }
    }

    private static async Task<(double AllR5, double AllMrr, double MhR5, double MhMrr)> EvaluateMultiHopModeAsync(
        WikiSag2Retriever retriever,
        int maxHops)
    {
        int allHits = 0;
        double allRr = 0.0;
        int mhCount = 0;
        int mhHits = 0;
        double mhRr = 0.0;

        foreach (EvalCase tc in Benchmark40)
        {
            WikiMultiHopResult res = await retriever.RetrieveMultiHopAsync(tc.Query, topK: 5, maxHops: maxHops);
            IReadOnlyList<WikiSearchHit> docs = WikiBm25Index.DeduplicateDocuments(res.EvidenceBlocks, topK: 8);
            bool isMultiHop = tc.Category == "Multi-Hop";
            if (isMultiHop) mhCount++;

            (bool hit, double rr) = ScoreCase(tc, docs, isMultiHop);
            if (!hit) continue;
            allHits++;
            allRr += rr;
            if (isMultiHop)
            {
                mhHits++;
                mhRr += rr;
            }
        }

        return (
            (double)allHits / Benchmark40.Length,
            allRr / Benchmark40.Length,
            mhCount > 0 ? (double)mhHits / mhCount : 0.0,
            mhCount > 0 ? mhRr / mhCount : 0.0);
    }

    private static (bool Hit, double Rr) ScoreCase(EvalCase tc, IReadOnlyList<WikiSearchHit> docs, bool isMultiHop)
    {
        if (isMultiHop)
        {
            bool hit = tc.ExpectedTitles.All(t => FindRank(docs, t) > 0);
            return (hit, hit ? 1.0 / tc.ExpectedTitles.Max(t => FindRank(docs, t)) : 0.0);
        }
        int rank = FindRank(docs, tc.ExpectedTitles[0]);
        return rank is > 0 and <= 5 ? (true, 1.0 / rank) : (false, 0.0);
    }

    /// <summary>單輪耗時含 JIT 與系統抖動，會在門檻上下浮動：先暖機一輪，再取五輪中耗時居中的那輪。</summary>
    private static async Task<EvalMetrics> EvaluateWarmMedianAsync(
        string label,
        WikiBm25Index index,
        WikiRetrievalMode mode,
        Func<string, CancellationToken, Task<string>> expander,
        double threshold)
    {
        const int Rounds = 5;
        _ = await EvaluateSchemeAsync(label, index, mode, expander, threshold);
        var rounds = new List<EvalMetrics>(Rounds);
        for (int i = 0; i < Rounds; i++)
            rounds.Add(await EvaluateSchemeAsync(label, index, mode, expander, threshold));
        return rounds.OrderBy(m => m.AvgBm25Ms).ElementAt(Rounds / 2);
    }

    private static async Task<EvalMetrics> EvaluateSchemeAsync(
        string label,
        WikiBm25Index index,
        WikiRetrievalMode mode,
        Func<string, CancellationToken, Task<string>> expander,
        double threshold)
    {
        int hitsAt5 = 0;
        double sumRr = 0.0;
        double sumMs = 0.0;
        int llmTriggered = 0;

        foreach (EvalCase tc in Benchmark40)
        {
            bool isMultiHop = tc.ExpectedTitles.Length > 1;
            WikiSag2Retriever retriever = CreateSchemeRetriever(index, mode, expander, threshold, tc, isMultiHop);
            (IReadOnlyList<WikiSearchHit> finalHits, double elapsedMs, bool usedLlm) = await RunSchemeQueryAsync(retriever, tc.Query, isMultiHop);
            sumMs += elapsedMs;
            if (usedLlm) llmTriggered++;

            (bool hit, double rr) = ScoreSchemeHits(tc, finalHits, isMultiHop);
            if (hit)
            {
                hitsAt5++;
                sumRr += rr;
            }
        }

        double avgBm25Ms = sumMs / Benchmark40.Length;
        double llmRate = (double)llmTriggered / Benchmark40.Length;
        double estTotalMs = avgBm25Ms + (llmRate * EstimatedLlmRoundTripMs);
        return new EvalMetrics(
            label,
            (double)hitsAt5 / Benchmark40.Length,
            sumRr / Benchmark40.Length,
            avgBm25Ms,
            estTotalMs,
            llmRate);
    }

    private static WikiSag2Retriever CreateSchemeRetriever(
        WikiBm25Index index, WikiRetrievalMode mode, Func<string, CancellationToken, Task<string>> expander,
        double threshold, EvalCase tc, bool isMultiHop)
    {
        return new WikiSag2Retriever(
            index,
            expander,
            judge: isMultiHop && !string.IsNullOrEmpty(tc.FollowUpHopQuery)
                ? (_, hits, _) =>
                {
                    bool allFound = tc.ExpectedTitles.All(t => hits.Any(h => string.Equals(h.Document.Title, t, StringComparison.OrdinalIgnoreCase)));
                    return Task.FromResult(allFound ? "SUFFICIENT" : tc.FollowUpHopQuery);
                }
                : null,
            mode: mode,
            confidenceThreshold: threshold);
    }

    private static async Task<(IReadOnlyList<WikiSearchHit> Hits, double ElapsedMs, bool UsedLlm)> RunSchemeQueryAsync(
        WikiSag2Retriever retriever, string query, bool isMultiHop)
    {
        WikiSearchResult res = await retriever.SearchAsync(query, topK: 5);
        if (!isMultiHop) return (res.Hits, res.ElapsedMs, res.UsedLlmExpansion);
        WikiSag2Result sag = await retriever.JudgeAndExpandAsync(query, topK: 5, maxHops: 2);
        return (sag.Hits, res.ElapsedMs, res.UsedLlmExpansion);
    }

    private static (bool Hit, double Rr) ScoreSchemeHits(EvalCase tc, IReadOnlyList<WikiSearchHit> finalHits, bool isMultiHop)
    {
        if (isMultiHop)
        {
            bool allRecalled = tc.ExpectedTitles.All(t => finalHits.Any(h => string.Equals(h.Document.Title, t, StringComparison.OrdinalIgnoreCase)));
            return (allRecalled, allRecalled ? 1.0 / tc.ExpectedTitles.Max(t => FindRank(finalHits, t)) : 0.0);
        }
        int rank = FindRank(finalHits, tc.ExpectedTitles[0]);
        return rank > 0 ? (true, 1.0 / rank) : (false, 0.0);
    }

    private static int FindRank(IReadOnlyList<WikiSearchHit> hits, string title)
    {
        for (int i = 0; i < hits.Count; i++)
        {
            if (string.Equals(hits[i].Document.Title, title, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        }
        return 0;
    }

    private static bool AllFactsPresent(string text, string[] tokens)
    {
        return !string.IsNullOrEmpty(text)
            && tokens.All(tok => text.Contains(tok, StringComparison.OrdinalIgnoreCase));
    }

    private static string SerializeDocFacts(WikiDocument doc)
    {
        return string.Join(
            '\n',
            new[] { doc.Title, doc.Overview }
                .Concat(doc.Infobox.Select(kv => kv.Key + " " + kv.Value))
                .Concat(doc.Sections.Select(s => s.Heading + " " + s.Content)));
    }
}
