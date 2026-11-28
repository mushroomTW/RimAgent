using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class CombatAutopilotTests
{
    private sealed class ScriptedService(Func<DecisionPlan, Dictionary<string, DecisionAnswer>> answer) : IDecisionService
    {
        public List<DecisionPlan> Plans { get; } = [];
        public List<string> States { get; } = [];

        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            Plans.Add(plan);
            States.Add(state);
            return Task.FromResult(new DecisionResult(answer(plan)));
        }
    }

    private FakeGameWorld _world = null!;
    private Combatant _alice = null!;
    private string _folder = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "rimagent-combat-" + Guid.NewGuid().ToString("N"));
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
        _world.Colonists.Add(FakeGameWorld.MakeColonist(102, "Bob", "", "Jones"));
        _alice = new Combatant
        {
            PawnId = 101,
            Name = "Ali",
            Drafted = true,
            Health = 0.9f,
            Weapon = "assault rifle",
            Range = 25,
            X = 10,
            Z = 10,
            Options =
            [
                new CombatOption { Key = "hold", Kind = CombatOptionKind.Hold, X = 10, Z = 10, Cover = 0f, ExposedTo = 3 },
                new CombatOption { Key = "move_a", Kind = CombatOptionKind.Move, X = 13, Z = 10, Cover = 0.75f, ExposedTo = 2, TargetsInRange = 2 }
            ]
        };
        _world.CombatSituationFor = _ => new CombatSituation
        {
            Combatants = [_alice],
            Enemies = [new ThreatInfo { Id = 900, Label = "raider", Kind = "HostilePawn", X = 30, Z = 10 }]
        };
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static Dictionary<string, DecisionAnswer> Pick(string value, double confidence) =>
        new() { [CombatAutopilot.QuestionId(101)] = new DecisionAnswer { Value = value, Confidence = confidence } };

    private CombatAutopilot Engage(IDecisionService? service, DecisionLedger? ledger = null, string? intent = null)
    {
        var autopilot = new CombatAutopilot(_world, () => service, ledger);
        autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 10, AnchorZ = 10, Radius = 12 }], intent);
        return autopilot;
    }

    [Test]
    public void EachColonistGetsOneChoiceOverTheOptionsTheGameComputed()
    {
        var service = new ScriptedService(_ => Pick("move_a", 0.8));
        CombatAutopilot autopilot = Engage(service, intent: "hold the gate");

        autopilot.Update(0);
        // 答案在下一次 Update 才套用：世界只在主線程動。
        Assert.That(_world.Calls, Does.Not.Contain("OrderMoveTo(101,13,10)"));
        autopilot.Update(1);

        DecisionQuestion question = service.Plans.Single().Questions.Single();
        Assert.That(question.Type, Is.EqualTo(DecisionQuestionType.Choice));
        Assert.That(question.Options.Keys, Is.EquivalentTo(new[] { "hold", "move_a" }));
        Assert.That(question.Options["move_a"], Does.Contain("cover 75%"));
        Assert.That(service.States.Single(), Does.Contain("hold the gate"));
        Assert.That(_world.Calls, Does.Contain("OrderMoveTo(101,13,10)"));
    }

    [Test]
    public void UnsureAnswersAndUnknownKeysLeaveTheColonistWhereTheyAre()
    {
        CombatAutopilot low = Engage(new ScriptedService(_ => Pick("move_a", 0.3)));
        low.Update(0);
        low.Update(1);
        CombatAutopilot unknown = Engage(new ScriptedService(_ => Pick("teleport", 0.9)));
        unknown.Update(0);
        unknown.Update(1);

        Assert.That(_world.Calls.Any(c => c.StartsWith("OrderMoveTo", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void DecidesOncePerBeatInGameTicks()
    {
        var service = new ScriptedService(_ => Pick("hold", 0.9));
        CombatAutopilot autopilot = Engage(service);
        autopilot.Update(0);
        autopilot.Update(CombatAutopilot.DecideEveryTicks - 1);
        autopilot.Update(CombatAutopilot.DecideEveryTicks);

        Assert.That(service.Plans, Has.Count.EqualTo(2));
    }

    [Test]
    public void EndsWhenNoHostilesRemain()
    {
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("hold", 0.9)));
        _world.CombatSituationFor = _ => new CombatSituation { Combatants = [_alice] };

        Assert.That(autopilot.Update(0), Does.Contain("no hostiles left"));
        Assert.That(autopilot.IsActive, Is.False);
    }

    [Test]
    public void DownedColonistLeavesAndTheirLastChoiceIsLabeledAFailure()
    {
        using var ledger = new DecisionLedger(() => _folder);
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("move_a", 0.8)), ledger);
        autopilot.Update(0);
        autopilot.Update(1);
        _alice.Downed = true;

        Assert.That(autopilot.Update(CombatAutopilot.DecideEveryTicks), Does.Contain("Ali"));
        Assert.That(autopilot.IsActive, Is.False);
        CalibrationRow row = ledger.Summarize().Single();
        Assert.That(row.Site, Is.EqualTo("combat"));
        Assert.That(row.Labeled, Is.EqualTo(1));
        Assert.That(row.PositiveRate, Is.Zero);
    }

    [Test]
    public void ColonistCarriedOffTheMapCountsAsAFailedChoice()
    {
        using var ledger = new DecisionLedger(() => _folder);
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("move_a", 0.8)), ledger);
        autopilot.Update(0);
        autopilot.Update(1);
        _world.CombatSituationFor = _ => new CombatSituation
        {
            Enemies = [new ThreatInfo { Id = 900, Label = "raider", Kind = "HostilePawn", X = 30, Z = 10 }]
        };

        autopilot.Update(CombatAutopilot.DecideEveryTicks);
        Assert.That(autopilot.IsActive, Is.False);
        Assert.That(ledger.Summarize().Single().PositiveRate, Is.Zero);
    }

    [Test]
    public void ConfirmModeRefusesBeforeAskingThePlayerWhenThereIsNoDecisionModel()
    {
        var tools = new CombatTools(_world, new ConfirmationGate(() => AgentMode.Confirm), new CombatAutopilot(_world, () => null));
        Assert.That(tools.SetCombatAutopilot("Ali", enabled: true), Does.StartWith(ToolText.ErrorPrefix));
    }

    [Test]
    public void PlayerMovingTheColonistByHandTakesThemBack()
    {
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("move_a", 0.8)));
        autopilot.Update(0);
        autopilot.Update(1);
        _alice.ForcedX = 40;
        _alice.ForcedZ = 40;

        autopilot.Update(CombatAutopilot.DecideEveryTicks);
        Assert.That(autopilot.IsActive, Is.False);
    }

    [Test]
    public void ForcedMoveFromBeforeEngagingIsNotMistakenForAPlayerTakeover()
    {
        _alice.ForcedX = 40;
        _alice.ForcedZ = 40;
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("hold", 0.9)));

        autopilot.Update(0);
        Assert.That(autopilot.IsActive, Is.True);
    }

    [Test]
    public void ToolRefusesWithoutDecisionModelAndManualOrdersHandColonistsBack()
    {
        var unavailable = new CombatTools(_world, autopilot: new CombatAutopilot(_world, () => null));
        Assert.That(unavailable.SetCombatAutopilot("Ali", enabled: true), Does.Contain("needs the decision model"));

        var autopilot = new CombatAutopilot(_world, () => new ScriptedService(_ => []));
        var tools = new CombatTools(_world, autopilot: autopilot);
        Assert.That(tools.SetCombatAutopilot("Ali, Bob", enabled: true, intent: "hold"), Does.StartWith("Combat autopilot on for Ali, Bob"));
        Assert.That(autopilot.Enrolled, Is.EquivalentTo(new[] { 101, 102 }));
        Assert.That(_world.Colonists[0].Drafted, Is.True);

        tools.OrderMove("Bob", 5, 5);
        Assert.That(autopilot.Enrolled, Is.EquivalentTo(new[] { 101 }));
        tools.Draft("Ali", drafted: false);
        Assert.That(autopilot.IsActive, Is.False);
    }
}
