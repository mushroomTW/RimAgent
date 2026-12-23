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

    /// <summary>回歸（運行紀錄 2026-12-19 131557158）：模型拿 equip 穿防具，錯誤改指向 order_job wear。</summary>
    [Test]
    public void EquipOnApparelPointsToForceWear()
    {
        if (TestHelpers.SkipWithoutMap(nameof(EquipOnApparelPointsToForceWear))) return;
        Map map = Find.CurrentMap;
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed);
        ThingDef def = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d => d.IsApparel && !d.MadeFromStuff && d.tradeability != Tradeability.None);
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
            Expect.IsTrue(result.Message.Contains("job=wear", StringComparison.Ordinal), "error should point to order_job wear: " + result.Message);
        }
        finally
        {
            if (!apparel.Destroyed) apparel.Destroy();
        }
    }

    [Test]
    public void OrderedJobQueueAndWearWorkEndToEnd()
    {
        if (TestHelpers.SkipWithoutMap(nameof(OrderedJobQueueAndWearWorkEndToEnd))) return;
        Map map = Find.CurrentMap;
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.drafter != null && p.apparel != null && !p.WorkTagIsDisabled(WorkTags.Violent));
        ThingDef apparelDef = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d =>
            d.IsApparel && !d.MadeFromStuff && d.tradeability != Tradeability.None && colonist != null && ApparelUtility.HasPartsToWear(colonist, d));
        ThingDef weaponDef = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d =>
            d.IsMeleeWeapon && !d.MadeFromStuff && d.tradeability != Tradeability.None && d.HasComp<CompEquippable>());
        if (colonist == null || apparelDef == null || weaponDef == null)
        {
            TestHelpers.Skip(nameof(OrderedJobQueueAndWearWorkEndToEnd), "needs a colonist, wearable non-stuff apparel, and non-stuff melee weapon");
            return;
        }

        bool wasDrafted = colonist.Drafted;
        Thing apparel = GenSpawn.Spawn(ThingMaker.MakeThing(apparelDef), colonist.Position, map);
        // 放在腳下會在下令當下就裝備完，留不下可檢查的工作。
        IntVec3 weaponCell = GenRadial.RadialCellsAround(colonist.Position, 12f, useCenter: false)
            .Last(c => c.InBounds(map) && c.Standable(map) && colonist.CanReach(c, PathEndMode.OnCell, Danger.Deadly));
        Thing weapon = GenSpawn.Spawn(ThingMaker.MakeThing(weaponDef), weaponCell, map);
        apparel.SetForbidden(value: true, warnOnFail: false);
        try
        {
            _world.ClearTrackedOrderedJobs();
            CommandResult wrongWear = _world.OrderJob(colonist.thingIDNumber, "wear", weapon.thingIDNumber);
            Expect.IsFalse(wrongWear.Success, "wear on a weapon should fail");

            colonist.drafter.Drafted = true;
            IntVec3 dest = CellFinder.StandableCellNear(colonist.Position, map, 3f);

            CommandResult equip = _world.OrderJob(colonist.thingIDNumber, "equip", weapon.thingIDNumber, queue: false);
            CommandResult wear = _world.OrderJob(colonist.thingIDNumber, "wear", apparel.thingIDNumber, queue: true);
            CommandResult move = _world.OrderMoveTo(colonist.thingIDNumber, dest.x, dest.z, queue: true);

            Expect.IsTrue(equip.Success, "equip order failed: " + equip.Message);
            Expect.IsTrue(wear.Success, "wear order failed: " + wear.Message);
            Expect.IsTrue(move.Success, "queued move failed: " + move.Message);
            Expect.IsFalse(apparel.IsForbidden(Faction.OfPlayer), "wear order should unforbid apparel");
            Expect.IsTrue(colonist.CurJob?.def == JobDefOf.Equip || colonist.jobs.jobQueue.Any(q => q.job?.def == JobDefOf.Equip), "equip job should be active or queued");
            Expect.IsTrue(colonist.CurJob?.def == JobDefOf.Wear || colonist.jobs.jobQueue.Any(q => q.job?.def == JobDefOf.Wear), "wear job should be active or queued");
            Expect.IsTrue(colonist.jobs.jobQueue.Any(q => q.job?.def == JobDefOf.Goto && q.job.targetA.Cell == dest)
                          || (colonist.CurJob?.def == JobDefOf.Goto && colonist.CurJob.targetA.Cell == dest),
                "queued move job should be active or queued");

            OrderedJobWaitStatus status = _world.GetOrderedJobWaitStatus();
            Expect.IsTrue(status.HasTracked && status.ActiveCount == 1,
                string.Create(CultureInfo.InvariantCulture, $"expected 1 active tracked colonist, got has={status.HasTracked}, active={status.ActiveCount}"));

            _world.ClearTrackedOrderedJobs();
            Expect.IsFalse(_world.GetOrderedJobWaitStatus().HasTracked, "tracked jobs should be cleared");
        }
        finally
        {
            colonist.jobs.ClearQueuedJobs();
            colonist.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
            colonist.drafter.Drafted = wasDrafted;
            _world.ClearTrackedOrderedJobs();
            if (!apparel.Destroyed) apparel.Destroy();
            if (!weapon.Destroyed) weapon.Destroy();
        }
    }

    [Test]
    public void InstantlyFinishedOrderIsNotTrackedAsActive()
    {
        if (TestHelpers.SkipWithoutMap(nameof(InstantlyFinishedOrderIsNotTrackedAsActive))) return;
        Map map = Find.CurrentMap;
        Pawn colonist = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.drafter != null && !p.WorkTagIsDisabled(WorkTags.Violent));
        ThingDef weaponDef = DefDatabase<ThingDef>.AllDefs.FirstOrDefault(d =>
            d.IsMeleeWeapon && !d.MadeFromStuff && d.tradeability != Tradeability.None && d.HasComp<CompEquippable>());
        if (colonist == null || weaponDef == null)
        {
            TestHelpers.Skip(nameof(InstantlyFinishedOrderIsNotTrackedAsActive), "needs a colonist and a non-stuff melee weapon");
            return;
        }

        bool wasDrafted = colonist.Drafted;
        Thing weapon = GenSpawn.Spawn(ThingMaker.MakeThing(weaponDef), colonist.Position, map);
        try
        {
            _world.ClearTrackedOrderedJobs();
            colonist.drafter.Drafted = true;

            CommandResult equip = _world.OrderJob(colonist.thingIDNumber, "equip", weapon.thingIDNumber, queue: false);

            Expect.IsTrue(equip.Success, "equip order failed: " + equip.Message);
            Expect.IsTrue(colonist.equipment.Primary == weapon, "a weapon underfoot should be equipped at once");
            OrderedJobWaitStatus status = _world.GetOrderedJobWaitStatus();
            Expect.IsTrue(status.HasTracked && status.ActiveCount == 0,
                string.Create(CultureInfo.InvariantCulture, $"finished order should not stay active, got has={status.HasTracked}, active={status.ActiveCount}"));
        }
        finally
        {
            colonist.jobs.ClearQueuedJobs();
            colonist.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
            colonist.drafter.Drafted = wasDrafted;
            _world.ClearTrackedOrderedJobs();
            if (!weapon.Destroyed) weapon.Destroy();
        }
    }
}
