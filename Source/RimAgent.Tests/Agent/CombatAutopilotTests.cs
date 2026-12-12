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

    private FakeGameWorld _world;
    private Combatant _alice;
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

    private CombatAutopilot Engage(IDecisionService service, DecisionLedger ledger = null, string intent = null)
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
        Assert.That(question.Options.Keys, Is.EquivalentTo(["hold", "move_a"]));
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

        Assert.That(_world.Calls.Exists(c => c.StartsWith("OrderMoveTo", StringComparison.Ordinal)), Is.False);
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
        Assert.That(autopilot.Enrolled, Is.EquivalentTo([101, 102]));
        Assert.That(_world.Colonists[0].Drafted, Is.True);

        tools.OrderMove("Bob", 5, 5);
        Assert.That(autopilot.Enrolled, Is.EquivalentTo([101]));
        tools.Draft("Ali", drafted: false);
        Assert.That(autopilot.IsActive, Is.False);
    }

    /// <summary>上一拍的移動還沒走完時選「原地」，要讓人停在目前位置，不能繼續走向舊目的地。</summary>
    [Test]
    public void HoldStopsAMoveTheAutopilotOrderedEarlier()
    {
        int asked = 0;
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick(asked++ == 0 ? "move_a" : "hold", 0.9)));
        autopilot.Update(0);
        autopilot.Update(1);
        Assert.That(_world.Calls, Does.Contain("OrderMoveTo(101,13,10)"));

        _alice.ForcedX = 13;
        _alice.ForcedZ = 10;
        autopilot.Update(CombatAutopilot.DecideEveryTicks);
        autopilot.Update(CombatAutopilot.DecideEveryTicks + 1);

        Assert.That(_world.Calls, Does.Contain("OrderHold(101)"));
        Assert.That(_world.Calls, Does.Not.Contain("OrderMoveTo(101,10,10)"), "答案可能晚到，不能把人拉回快照位置");
        Assert.That(autopilot.IsActive, Is.True);
    }

    [Test]
    public void HoldStopsAChargeTheAutopilotOrderedEarlier()
    {
        _world.Threats.Add(new ThreatInfo { Id = 900, Label = "raider", Kind = "HostilePawn", X = 30, Z = 10 });
        _alice.Options = [.. _alice.Options, new CombatOption { Key = "charge", Kind = CombatOptionKind.Engage, TargetId = 900, TargetLabel = "raider", X = 30, Z = 10 }];
        int asked = 0;
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick(asked++ == 0 ? "charge" : "hold", 0.9)));
        autopilot.Update(0);
        autopilot.Update(1);
        Assert.That(_world.Calls, Does.Contain("OrderAttack(101,900)"));

        autopilot.Update(CombatAutopilot.DecideEveryTicks);
        autopilot.Update(CombatAutopilot.DecideEveryTicks + 1);

        Assert.That(_world.Calls, Does.Contain("OrderHold(101)"));
    }

    [Test]
    public void OrderTheGameRefusedIsNotRecordedAsActedOrLabeled()
    {
        _world.UnwalkableCells.Add((13, 10));
        using var ledger = new DecisionLedger(() => _folder);
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("move_a", 0.8)), ledger);
        autopilot.Update(0);
        autopilot.Update(1);
        autopilot.Update(CombatAutopilot.DecideEveryTicks);

        CalibrationRow row = ledger.Summarize().Single();
        Assert.That(row.Count, Is.EqualTo(1));
        Assert.That(row.Labeled, Is.Zero, "遊戲拒絕的命令沒有結果可標");
        using var stream = new FileStream(Path.Combine(_folder, DecisionLedger.FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        Assert.That(reader.ReadToEnd(), Does.Contain("\"acted\":false"));
    }

    /// <summary>答案晚過下一拍才回來：不能在套用的同一次更新裡就標結果。</summary>
    [Test]
    public async Task LateAnswerIsLabeledOnlyABeatAfterItIsApplied()
    {
        var answer = new TaskCompletionSource<DecisionResult>();
        var service = new DeferredService(answer.Task);
        using var ledger = new DecisionLedger(() => _folder);
        CombatAutopilot autopilot = Engage(service, ledger);
        autopilot.Update(0);
        answer.SetResult(new DecisionResult(Pick("move_a", 0.8)));

        int late = CombatAutopilot.DecideEveryTicks * 3;
        // 決策的續行在背景跑：等它把答案交回來再套用。
        for (int i = 0; i < 200 && !_world.Calls.Contains("OrderMoveTo(101,13,10)"); i++)
        {
            autopilot.Update(late);
            await Task.Delay(10);
        }
        Assert.That(_world.Calls, Does.Contain("OrderMoveTo(101,13,10)"));
        Assert.That(ledger.Summarize().Single().Labeled, Is.Zero);
        Assert.That(service.Calls, Is.EqualTo(1), "套用後隔一拍才再問");

        autopilot.Update(late + CombatAutopilot.DecideEveryTicks);
        Assert.That(ledger.Summarize().Single().Labeled, Is.EqualTo(1));
    }

    private sealed class DeferredService(Task<DecisionResult> answer) : IDecisionService
    {
        public int Calls { get; private set; }

        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Calls == 1 ? answer : Task.FromResult(new DecisionResult(new Dictionary<string, DecisionAnswer>()));
        }
    }

    /// <summary>答案回來前人已被解除：命令不會套用，也不能在校準紀錄留下永遠補不到結果的「已執行」判斷。</summary>
    [Test]
    public void DiscardedOrdersAreNotRecordedInTheLedger()
    {
        using var ledger = new DecisionLedger(() => _folder);
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("move_a", 0.8)), ledger);
        autopilot.Update(0);
        autopilot.Release([101]);
        autopilot.Update(1);

        Assert.That(_world.Calls.Exists(c => c.StartsWith("OrderMoveTo", StringComparison.Ordinal)), Is.False);
        Assert.That(ledger.Summarize(), Is.Empty);
    }

    [Test]
    public void HoldWithoutAnEarlierMoveOrdersNothing()
    {
        CombatAutopilot autopilot = Engage(new ScriptedService(_ => Pick("hold", 0.9)));
        autopilot.Update(0);
        autopilot.Update(1);

        Assert.That(_world.Calls.Exists(c => c.StartsWith("OrderMoveTo", StringComparison.Ordinal) || c.StartsWith("OrderHold", StringComparison.Ordinal)), Is.False);
    }

    [Test]
    public void CriticallyWoundedCombatantInSafetyIsReleasedAutomatically()
    {
        _world.CombatSituationFor = _ => new CombatSituation
        {
            Enemies = [new ThreatInfo { Id = 201, Label = "Raider", Kind = "HostilePawn", X = 30, Z = 10 }],
            Combatants =
            [
                new Combatant
                {
                    PawnId = 101,
                    Name = "Ali",
                    Drafted = true,
                    Health = 0.3f,
                    Bleeding = true,
                    CriticallyWounded = true,
                    X = 5,
                    Z = 10,
                    Options =
                    [
                        new CombatOption { Key = "hold", Kind = CombatOptionKind.Hold, X = 5, Z = 10, ExposedTo = 0, Cover = 1f },
                        new CombatOption { Key = "move_a", Kind = CombatOptionKind.Move, X = 6, Z = 10, ExposedTo = 1, Cover = 0.5f }
                    ]
                }
            ]
        };
        var autopilot = new CombatAutopilot(_world, () => new ScriptedService(_ => Pick("hold", 0.9)));
        autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 5, AnchorZ = 10, Radius = 12 }], "defend");

        string notice = autopilot.Update(0);

        Assert.That(autopilot.IsActive, Is.False);
        Assert.That(notice, Does.Contain("Ali"));
    }

    [Test]
    public void ActionsReleasesAndEndReportIntoDecisionReportsWithoutDuplicateMoves()
    {
        var reports = new DecisionReports();
        _world.Threats.Add(new ThreatInfo { Id = 900, Label = "raider", Kind = "HostilePawn", X = 30, Z = 10 });
        int step = 0;
        string[] picks = ["move_a", "move_a", "fall_back", "engage"];
        _alice = new Combatant
        {
            PawnId = 101,
            Name = "Ali",
            Drafted = true,
            Health = 0.9f,
            Weapon = "sword",
            Melee = true,
            X = 10,
            Z = 10,
            Options =
            [
                new CombatOption { Key = "hold", Kind = CombatOptionKind.Hold, X = 10, Z = 10, Cover = 0f, ExposedTo = 2 },
                new CombatOption { Key = "move_a", Kind = CombatOptionKind.Move, X = 13, Z = 10, Cover = 0.75f, ExposedTo = 1 },
                new CombatOption { Key = "fall_back", Kind = CombatOptionKind.FallBack, X = 6, Z = 10, Cover = 0.75f, ExposedTo = 0 },
                new CombatOption { Key = "engage", Kind = CombatOptionKind.Engage, X = 14, Z = 10, TargetId = 900, TargetLabel = "raider" }
            ]
        };
        var service = new ScriptedService(_ => Pick(picks[Math.Min(step++, picks.Length - 1)], 0.9));
        var autopilot = new CombatAutopilot(_world, () => service, reports: reports);
        autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 10, AnchorZ = 10, Radius = 12 }], "defend");

        int tick = 0;
        for (int i = 0; i < picks.Length; i++)
        {
            autopilot.Update(tick);
            autopilot.Update(tick + 1);
            tick += CombatAutopilot.DecideEveryTicks;
        }

        // 重傷安全撤退應標明實際釋放原因。
        var wounded = new Combatant
        {
            PawnId = 101,
            Name = "Ali",
            Drafted = true,
            Health = 0.25f,
            CriticallyWounded = true,
            X = 6,
            Z = 10,
            Options = [new CombatOption { Key = "hold", Kind = CombatOptionKind.Hold, X = 6, Z = 10, ExposedTo = 0, Cover = 1f }]
        };
        _world.CombatSituationFor = _ => new CombatSituation
        {
            Combatants = [wounded],
            Enemies = [new ThreatInfo { Id = 900, Label = "raider", Kind = "HostilePawn", X = 30, Z = 10 }]
        };
        string releaseNotice = autopilot.Update(tick);

        // 重新掛上後無敵人結束，並測試顯式 ReleaseAll(reason)。
        autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 10, AnchorZ = 10, Radius = 12 }], "defend");
        _world.CombatSituationFor = _ => new CombatSituation { Combatants = [_alice], Enemies = [] };
        autopilot.Update(tick + CombatAutopilot.DecideEveryTicks);

        autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 10, AnchorZ = 10, Radius = 12 }], "defend");
        autopilot.ReleaseAll("Combat autopilot stopped after an error.");

        string text = reports.TakeAll();
        Assert.That(releaseNotice, Is.EqualTo("Combat autopilot released Ali (critically wounded in safe cover)."));
        Assert.That(text, Does.Contain("Combat autopilot moved Ali to (13,10)."));
        Assert.That(text.Split("moved Ali to (13,10)").Length - 1, Is.EqualTo(1));
        Assert.That(text, Does.Contain("Combat autopilot fell back Ali to (6,10)."));
        Assert.That(text, Does.Contain("Combat autopilot ordered Ali to engage raider."));
        Assert.That(text, Does.Contain("Combat autopilot released Ali (critically wounded in safe cover)."));
        Assert.That(text, Does.Contain("Combat autopilot ended: no hostiles left."));
        Assert.That(text, Does.Contain("Combat autopilot stopped after an error."));
    }

    [Test]
    public async Task SessionPrependsAutopilotReportsToNextInstructionAndConsumesThemOnce()
    {
        var client = new ScriptedChatClient();
        client.Reply("Understood.").Reply("Still clear.");
        var service = new ScriptedService(_ => Pick("move_a", 0.9));
        var session = new ColonyAgentSession(client, _world,
            () => ToolPermissions.For(ToolCategory.Combat),
            new ColonyAgentSessionOptions { DecisionService = service, Mode = () => AgentMode.Execute });

        session.Autopilot.Engage([new CombatPost { PawnId = 101, AnchorX = 10, AnchorZ = 10, Radius = 12 }], "hold");
        session.Autopilot.Update(0);
        session.Autopilot.Update(1);

        await session.SendAsync("Status?");
        await session.SendAsync("Anything else?");

        string firstSystem = string.Join("\n", client.ReceivedMessages[0].Where(m => m.Role == Microsoft.Extensions.AI.ChatRole.System).Select(m => m.Text));
        string secondSystem = string.Join("\n", client.ReceivedMessages[1].Where(m => m.Role == Microsoft.Extensions.AI.ChatRole.System).Select(m => m.Text));
        string firstUser = client.ReceivedMessages[0].Last(m => m.Role == Microsoft.Extensions.AI.ChatRole.User).Text;
        string secondUser = client.ReceivedMessages[1].Last(m => m.Role == Microsoft.Extensions.AI.ChatRole.User).Text;
        string transcriptUser = session.Transcript.Snapshot().First(e => e.Kind == TranscriptKind.User).Text;

        Assert.That(firstSystem, Is.EqualTo(secondSystem));
        Assert.That(transcriptUser, Is.EqualTo("Status?"));
        Assert.That(firstUser, Does.Contain("<system_one_actions>").And.Contain("Combat autopilot moved Ali to (13,10)."));
        Assert.That(secondUser, Does.Not.Contain("<system_one_actions>"));
    }
}
