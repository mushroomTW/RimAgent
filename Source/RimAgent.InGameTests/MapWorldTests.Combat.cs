using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DevTools.Testing;
using RimAgent.Agent;
using RimAgent.Game;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.InGameTests;

internal sealed partial class MapWorldTests
{
    private sealed class FirstMoveService : IDecisionService
    {
        public Task<DecisionResult> EvaluateAsync(string state, DecisionPlan plan, CancellationToken cancellationToken = default)
        {
            var answers = new Dictionary<string, DecisionAnswer>(StringComparer.Ordinal);
            foreach (DecisionQuestion q in plan.Questions)
            {
                string pick = q.Options.Keys.FirstOrDefault(k => k != "hold") ?? "hold";
                answers[q.Id] = new DecisionAnswer { Value = pick, Confidence = 0.9 };
            }
            return Task.FromResult(new DecisionResult(answers));
        }
    }

    [Test]
    public void CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere()
    {
        if (TestHelpers.SkipWithoutMap(nameof(CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere))) return;
        Map map = Find.CurrentMap;
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.drafter != null && !p.WorkTagIsDisabled(WorkTags.Violent));
        Faction enemy = Find.FactionManager.RandomEnemyFaction(allowNonHumanlike: false);
        if (colonist == null || enemy == null)
        {
            TestHelpers.Skip(nameof(CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere), "needs a fighter and an enemy faction");
            return;
        }

        var spawned = new List<Pawn>();
        bool wasDrafted = colonist.Drafted;
        var failures = new List<string>();
        try
        {
            SpawnTestRaiders(map, colonist.Position, enemy, spawned);
            if (spawned.Count == 0)
            {
                TestHelpers.Skip(nameof(CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere), "no room to spawn raiders");
                return;
            }
            colonist.drafter.Drafted = true;
            var post = new CombatPost { PawnId = colonist.thingIDNumber, AnchorX = colonist.Position.x, AnchorZ = colonist.Position.z, Radius = 12 };

            CombatSituation situation = _world.GetCombatSituation([post]);
            if (situation.Enemies.Count < spawned.Count) failures.Add($"enemies {situation.Enemies.Count}, spawned {spawned.Count}");
            Combatant c = situation.Combatants.SingleOrDefault();
            if (c == null)
            {
                failures.Add("colonist missing from the situation");
                return;
            }
            VerifyCombatOptions(c, map, colonist.Position, failures);

            CombatOption chosen = c.Options.FirstOrDefault(o => o.Key != "hold");
            if (chosen == null)
            {
                TestHelpers.AssertNone(failures, "combat situation");
                TestHelpers.Skip(nameof(CombatSituationListsLegalCoverOptionsAndAutopilotMovesThere), "only hold was available");
                return;
            }
            VerifyAutopilotMove(colonist, post, chosen, failures);
        }
        finally
        {
            foreach (Pawn raider in spawned.Where(p => !p.Destroyed)) raider.Destroy();
            colonist.drafter.Drafted = wasDrafted;
            TestHelpers.AssertNone(failures, "combat autopilot");
        }
    }

    private static void SpawnTestRaiders(Map map, IntVec3 colonistPos, Faction enemy, List<Pawn> spawned)
    {
        for (int i = 0; i < 2; i++)
        {
            if (!CellFinder.TryFindRandomCellNear(colonistPos + new IntVec3(18, 0, 0), map, 4,
                    c => c.Standable(map) && c.GetFirstPawn(map) == null, out IntVec3 cell, 100))
            {
                continue;
            }
            Pawn raider = PawnGenerator.GeneratePawn(new PawnGenerationRequest(enemy.RandomPawnKind(), enemy));
            spawned.Add((Pawn)GenSpawn.Spawn(raider, cell, map));
        }
    }

    private static void VerifyCombatOptions(Combatant c, Map map, IntVec3 colonistPos, List<string> failures)
    {
        if (c.Options.Count == 0 || c.Options[0].Kind != CombatOptionKind.Hold) failures.Add("first option is not hold");
        if (c.Options.Select(o => o.Key).ToHashSet(StringComparer.Ordinal).Count != c.Options.Count) failures.Add("duplicate option keys");
        foreach (CombatOption o in c.Options)
        {
            if (o.Cover < 0f || o.Cover > 1f) failures.Add(string.Create(CultureInfo.InvariantCulture, $"{o.Key} cover {o.Cover}"));
            if (o.Kind is not (CombatOptionKind.Move or CombatOptionKind.FallBack)) continue;
            var cell = new IntVec3(o.X, 0, o.Z);
            if (!cell.Standable(map)) failures.Add($"{o.Key} not standable");
            if (cell.DistanceTo(colonistPos) > 6.5f) failures.Add(string.Create(CultureInfo.InvariantCulture, $"{o.Key} too far: {cell.DistanceTo(colonistPos):0.0}"));
        }
        Log.Message(TestHelpers.LogPrefix + "combat options: " + string.Join(" | ", c.Options.Select(o =>
            string.Create(CultureInfo.InvariantCulture, $"{o.Key}@({o.X},{o.Z}) cover {o.Cover:0.00} seen {o.ExposedTo} inRange {o.TargetsInRange}"))));
    }

    private void VerifyAutopilotMove(Pawn colonist, CombatPost post, CombatOption chosen, List<string> failures)
    {
        var autopilot = new CombatAutopilot(_world, () => new FirstMoveService());
        autopilot.Engage([post], "hold this spot");
        autopilot.Update(Find.TickManager.TicksGame);
        autopilot.Update(Find.TickManager.TicksGame);
        Job job = colonist.CurJob;
        bool moved = chosen.Kind == CombatOptionKind.Engage
            ? job?.def == JobDefOf.AttackMelee
            : job?.def == JobDefOf.Goto && job.targetA.Cell == new IntVec3(chosen.X, 0, chosen.Z);
        if (!moved) failures.Add($"after autopilot {colonist.LabelShort} is doing {job?.def?.defName ?? "nothing"}, expected {chosen.Key}");
        autopilot.ReleaseAll();
    }

    /// <summary>回歸（運行紀錄 2026-12-19 131557158）：模型拿 equip 穿防具，舊錯誤沒指路，多等了兩小時才找到強制穿戴。</summary>
    [Test]
    public void EquipOnApparelPointsToForceWear()
    {
        if (TestHelpers.SkipWithoutMap(nameof(EquipOnApparelPointsToForceWear))) return;
        Map map = Find.CurrentMap;
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed);
        ThingDef def =DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.IsApparel && !d.MadeFromStuff && d.tradeability != Tradeability.None);
        if (colonist == null || def == null)
        {
            TestHelpers.Skip(nameof(EquipOnApparelPointsToForceWear), "needs a colonist and a non-stuff apparel def");
            return;
        }

        Thing apparel = GenSpawn.Spawn(ThingMaker.MakeThing(def), colonist.Position, map);
        try
        {
            CommandResult result = _world.OrderJob(colonist.thingIDNumber, "equip", apparel.thingIDNumber);
            Expect.IsFalse(result.Success, "equip on apparel should fail");
            Expect.IsTrue(result.Message.Contains("list_right_click_menu", StringComparison.Ordinal), "error should point to force-wear: " + result.Message);
        }
        finally
        {
            if (!apparel.Destroyed) apparel.Destroy();
        }
    }
}
