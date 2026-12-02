using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class DecisionLedgerTests
{
    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "rimagent-ledger-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public void BrierUsesTheLastLabelAndSkipsUnlabeledDecisions()
    {
        using var ledger = new DecisionLedger(() => _folder);
        string a = ledger.Record("triage", "needs_action", 0.9, 0.3, acted: true);
        string b = ledger.Record("triage", "needs_action", 0.6, 0.3, acted: true);
        ledger.Record("triage", "needs_action", 0.1, 0.3, acted: false);
        ledger.Label(a, outcome: false, "model");
        ledger.Label(a, outcome: true, "player");
        ledger.Label(b, outcome: false, "model");

        CalibrationRow row = ledger.Summarize().Single();
        Assert.That(row.Count, Is.EqualTo(3));
        Assert.That(row.Labeled, Is.EqualTo(2));
        Assert.That(row.Brier, Is.EqualTo((0.01 + 0.36) / 2).Within(1e-9));
        Assert.That(row.MeanProbability, Is.EqualTo(0.75).Within(1e-9));
        Assert.That(row.PositiveRate, Is.EqualTo(0.5).Within(1e-9));
    }

    [Test]
    public void TruncatedLinesFromACrashAreIgnored()
    {
        using var ledger = new DecisionLedger(() => _folder);
        string id = ledger.Record("goal_audit", "all_done", 0.7, 0.5, acted: true);
        ledger.Label(id, outcome: true, "player");
        ledger.Dispose();
        File.AppendAllText(Path.Combine(_folder, DecisionLedger.FileName), "{\"t\":\"decision\",\"id\":\"x\",\"si");

        CalibrationRow row = ledger.Summarize().Single();
        Assert.That(row.Count, Is.EqualTo(1));
        Assert.That(row.Brier, Is.EqualTo(0.09).Within(1e-9));
    }

    [Test]
    public void NothingIsWrittenWhenRecordingIsOff()
    {
        using var ledger = new DecisionLedger(() => _folder, () => false);
        Assert.That(ledger.Record("triage", "needs_action", 0.5, 0.3, acted: true), Is.Null);
        Assert.That(ledger.Summarize(), Is.Empty);
        Assert.That(Directory.Exists(_folder), Is.False);
    }

    [Test]
    public void SitesAreReportedSeparately()
    {
        using var ledger = new DecisionLedger(() => _folder);
        ledger.Record("triage", "needs_action", 0.5, 0.3, acted: true);
        ledger.Record("auto_speed", "speed", 0.8, 0.5, acted: true);

        Assert.That(ledger.Summarize().Select(r => r.Site), Is.EqualTo(["auto_speed", "triage"]));
    }

    [Test]
    public void TriageCountsOnlySuccessfulColonyChangesAsAction()
    {
        static TranscriptEntry Tool(ToolRisk risk, ToolCategory category = ToolCategory.Work, bool failed = false, string result = "ok") => new()
        {
            Kind = TranscriptKind.Tool,
            InstructionId = 7,
            ToolRisk = risk,
            ToolCategory = category,
            Failed = failed,
            Result = result
        };

        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Query)], 7), Is.False);
        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Safe, failed: true)], 7), Is.False);
        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Safe, ToolCategory.Memory)], 7), Is.False);
        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Confirm, result: ToolText.ConfirmationPrefix + "x")], 7), Is.False);
        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Safe)], 8), Is.False);
        Assert.That(DecisionAutonomousTriage.RunChangedColony([Tool(ToolRisk.Query), Tool(ToolRisk.Safe)], 7), Is.True);
    }
}
