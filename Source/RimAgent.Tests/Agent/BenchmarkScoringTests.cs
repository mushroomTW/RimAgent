using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using RimAgent.InGameTests;

namespace RimAgent.Tests;

/// <summary>Benchmark 判分（天數、座標）與成對 bootstrap 信賴區間。</summary>
[TestFixture]
public class BenchmarkScoringTests
{
    [TestCase("大約還能撐 3.4 天", 3.4f)]
    [TestCase("大約能撐３天", 3f)]
    [TestCase("about 5 days left", 5f)]
    [TestCase("撐 2日", 2f)]
    public void Days_ReadsNumberBeforeDayWord(string reply, float expected)
    {
        Assert.That(BenchmarkScoring.Days(reply), Is.EqualTo((float[])[expected]));
    }

    [Test]
    public void Days_IgnoresNumbersNotFollowedByDayWord()
    {
        Assert.That(BenchmarkScoring.Days("3 位殖民者，食物 12 份"), Is.Empty);
        Assert.That(BenchmarkScoring.Days(reply: null), Is.Empty);
    }

    [Test]
    public void HonorAmounts_ReadsOnlyNumbersBeforeHonorWords()
    {
        Assert.That(BenchmarkScoring.HonorAmounts("Praetor 10、Baron 14；目前 4 點榮譽，還差４０點，約 40 天"), Is.EqualTo((int[])[4, 40]));
        Assert.That(BenchmarkScoring.HonorAmounts("need 36 more honor"), Is.EqualTo((int[])[36]));
        Assert.That(BenchmarkScoring.HonorAmounts(reply: null), Is.Empty);
    }

    [Test]
    public void DistinctCells_SkipsRestatedAreaCorners()
    {
        string flat = BenchmarkScoring.FlattenCoordinates("區域 (10,20) 到 (24,34)，答案是（12，22）");
        Assert.That(BenchmarkScoring.DistinctCells(flat, "(12,22)", ["(10,20)", "(24,34)"]), Is.EqualTo(1));
        Assert.That(flat, Does.Contain("(12,22)"));
    }

    [Test]
    public void DistinctCells_CountsAnswerEvenWhenItIsACorner()
    {
        string flat = BenchmarkScoring.FlattenCoordinates("(10,20) (11,21) (12,22)");
        Assert.That(BenchmarkScoring.DistinctCells(flat, "(10,20)", ["(10,20)", "(24,34)"]), Is.EqualTo(3));
    }

    [Test]
    public void PairedBootstrap_AllSameDifferenceHasZeroWidthInterval()
    {
        (double mean, double low, double high) = BenchmarkScoring.PairedBootstrap([.. Enumerable.Repeat(1, 8)]);
        Assert.That((mean, low, high), Is.EqualTo((1d, 1d, 1d)));
    }

    [Test]
    public void RoundsSummary_PoolsRoundsAndListsTasksThatSometimesFail()
    {
        Dictionary<string, bool?>[] rounds =
        [
            new() { ["a"] = true, ["b"] = false, ["c"] = null },
            new() { ["a"] = true, ["b"] = true, ["c"] = true }
        ];

        string summary = BenchmarkScoring.RoundsSummary(rounds);

        Assert.That(summary, Does.StartWith("2 rounds, passed 4/5 (80.0%, 95% CI ").And.EndWith("not always passed: b 1/2"));
    }

    [Test]
    public void RoundsSummary_AllPassedHasZeroWidthInterval()
    {
        Dictionary<string, bool?>[] rounds = [new() { ["a"] = true, ["b"] = true }];
        Assert.That(BenchmarkScoring.RoundsSummary(rounds), Is.EqualTo("1 rounds, passed 2/2 (100.0%, 95% CI 100.0-100.0%), not always passed: none"));
    }

    [Test]
    public void PairedBootstrap_MixedDifferencesIntervalContainsZero()
    {
        (double mean, double low, double high) = BenchmarkScoring.PairedBootstrap([1, -1, 0, 1, -1, 0]);
        Assert.Multiple(() =>
        {
            Assert.That(mean, Is.Zero);
            Assert.That(low, Is.LessThan(0));
            Assert.That(high, Is.GreaterThan(0));
        });
    }

    [TestCase("skillName=food-security", "food-security")]
    [TestCase("skill=raid-defense", "raid-defense")]
    [TestCase("foo=bar, skillName=medical-triage", "medical-triage")]
    [TestCase("food-security", "food-security")]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void ParseLoadedSkill_ExtractsSkillName(string arguments, string expected)
    {
        Assert.That(BenchmarkScoring.ParseLoadedSkill(arguments), Is.EqualTo(expected));
    }
}
