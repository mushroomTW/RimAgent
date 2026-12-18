using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Agent;

namespace RimAgent.Tests;

[TestFixture]
public class AutoTimeSpeedTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FakeService(string value, double confidence) : IDecisionService
    {
        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            var answers = new Dictionary<string, DecisionAnswer>
            {
                ["speed"] = new DecisionAnswer { Value = value, Confidence = confidence }
            };
            return Task.FromResult(new DecisionResult(answers));
        }
    }

    [Test]
    public void NoDecisionModelSpeedsUpToFastWhenSafe()
    {
        var auto = new AutoTimeSpeed();
        Assert.That(auto.Step("Normal", safe: true, T0, () => "state"), Is.EqualTo("Fast"));
        Assert.That(auto.Step("Fast", safe: true, T0.AddSeconds(3), () => "state"), Is.Null);
    }

    [Test]
    public void UnsafeDropsFastBackToNormalAndLeavesNormalAlone()
    {
        var auto = new AutoTimeSpeed();
        Assert.That(auto.Step("Superfast", safe: false, T0, () => "state"), Is.EqualTo("Normal"));
        Assert.That(auto.Step("Ultrafast", safe: false, T0.AddSeconds(1), () => "state"), Is.EqualTo("Normal"));
        Assert.That(auto.Step("Normal", safe: false, T0.AddSeconds(3), () => "state"), Is.Null);
    }

    [Test]
    public void PausedIsNeverTouched()
    {
        var auto = new AutoTimeSpeed();
        Assert.That(auto.Step("Paused", safe: true, T0, () => "state"), Is.Null);
        Assert.That(auto.Step("Paused", safe: false, T0, () => "state"), Is.Null);
    }

    [Test]
    public void PlayerChangeStartsBackoffButSafetyStillSlowsDown()
    {
        var auto = new AutoTimeSpeed();
        Assert.That(auto.Step("Normal", safe: true, T0, () => "state"), Is.EqualTo("Fast"));
        // 玩家把速度改回正常：這段時間不再加速。
        Assert.That(auto.Step("Normal", safe: true, T0.AddSeconds(3), () => "state"), Is.Null);
        Assert.That(auto.Step("Normal", safe: true, T0.AddMinutes(4), () => "state"), Is.Null);
        Assert.That(auto.Step("Normal", safe: true, T0.AddMinutes(6), () => "state"), Is.EqualTo("Fast"));
        // 退讓期間玩家開到超加速，出事了仍要降速。
        Assert.That(auto.Step("Superfast", safe: true, T0.AddMinutes(6).AddSeconds(3), () => "state"), Is.Null);
        Assert.That(auto.Step("Superfast", safe: false, T0.AddMinutes(6).AddSeconds(6), () => "state"), Is.EqualTo("Normal"));
    }

    [Test]
    public void DecisionAnswerIsUsedOnTheNextStep()
    {
        var auto = new AutoTimeSpeed(() => new FakeService("superfast", 0.9));
        // 假服務同步完成，答案在同一次呼叫內就緒；真服務在背景完成，要到下一次呼叫才生效。
        Assert.That(auto.Step("Normal", safe: true, T0, () => "state"), Is.EqualTo("Superfast"));
        Assert.That(auto.Desired, Is.EqualTo("Superfast"));
        Assert.That(auto.Step("Superfast", safe: true, T0.AddSeconds(3), () => "state"), Is.Null);
    }

    [Test]
    public void PlayerOverrideLabelsTheDecisionWrongAndSurvivingToTheNextAskLabelsItRight()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rimagent-ledger-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var ledger = new DecisionLedger(() => folder);
            var auto = new AutoTimeSpeed(() => new FakeService("superfast", 0.8), ledger);
            Assert.That(auto.Step("Normal", safe: true, T0, () => "state"), Is.EqualTo("Superfast"));
            // 撐到下一次詢問沒被改：上一筆算接受。
            Assert.That(auto.Step("Superfast", safe: true, T0.AddSeconds(61), () => "state"), Is.Null);
            // 玩家改回正常：這一筆算推翻。
            auto.Step("Normal", safe: true, T0.AddSeconds(64), () => "state");

            CalibrationRow row = ledger.Summarize().Single();
            Assert.That(row.Site, Is.EqualTo("auto_speed"));
            Assert.That(row.Count, Is.EqualTo(2));
            Assert.That(row.Labeled, Is.EqualTo(2));
            Assert.That(row.PositiveRate, Is.EqualTo(0.5).Within(1e-9));
            Assert.That(row.Brier, Is.EqualTo((0.04 + 0.64) / 2).Within(1e-9));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void OverrideAfterSafetyRulesTookOverIsNotBlamedOnTheDecisionModel()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rimagent-ledger-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var ledger = new DecisionLedger(() => folder);
            var auto = new AutoTimeSpeed(() => new FakeService("superfast", 0.8), ledger);
            auto.Step("Normal", safe: true, T0, () => "state");
            Assert.That(auto.Step("Superfast", safe: false, T0.AddSeconds(3), () => "state"), Is.EqualTo("Normal"));
            auto.Step("Fast", safe: false, T0.AddSeconds(6), () => "state");

            Assert.That(ledger.Summarize().Single().Labeled, Is.Zero);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void UnknownSpeedValueIsNotRecordedAsAModelChoice()
    {
        string folder = Path.Combine(Path.GetTempPath(), "rimagent-ledger-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var ledger = new DecisionLedger(() => folder);
            var auto = new AutoTimeSpeed(() => new FakeService("slow", 0.9), ledger);
            auto.Step("Normal", safe: true, T0, () => "state");
            auto.Step("Superfast", safe: true, T0.AddSeconds(3), () => "state");

            Assert.That(ledger.Summarize().Single().Labeled, Is.Zero);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void ParseFallsBackToFastWhenUnsure()
    {
        var low = new DecisionResult(new Dictionary<string, DecisionAnswer>
        {
            ["speed"] = new DecisionAnswer { Value = "superfast", Confidence = 0.2 }
        });
        Assert.That(AutoTimeSpeed.Parse(low), Is.EqualTo("Fast"));
        Assert.That(AutoTimeSpeed.Parse(new DecisionResult()), Is.EqualTo("Fast"));
        Assert.That(AutoTimeSpeed.Parse(null), Is.EqualTo("Fast"));
    }

    [Test]
    public void IsSafeNeedsNoHostilesFiresOrEmergencies()
    {
        Assert.That(AutoTimeSpeed.IsSafe(0, 0, 0), Is.True);
        Assert.That(AutoTimeSpeed.IsSafe(1, 0, 0), Is.False);
        Assert.That(AutoTimeSpeed.IsSafe(0, 1, 0), Is.False);
        Assert.That(AutoTimeSpeed.IsSafe(0, 0, 1), Is.False);
    }
}
