using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.Game;

internal sealed partial class RimWorldGameWorld
{
    private const int CombatSearchRadius = 6;
    private const int CombatMaxEnemies = 12;
    private const int CombatMoveOptions = 3;
    private const int CombatMinSpacing = 3;
    /// <summary>可達性檢查最貴，只對分數前幾名做。</summary>
    private const int CombatReachChecks = 10;

    public CombatSituation GetCombatSituation(IReadOnlyList<CombatPost> posts)
    {
        Map map = Map;
        List<Pawn> enemies = [.. map.mapPawns.AllPawnsSpawned
            .Where(p => !p.Dead && !p.Downed && p.HostileTo(Faction.OfPlayer) && !p.Fogged())];
        var situation = new CombatSituation
        {
            Enemies = [.. enemies.Select(p => new ThreatInfo
            {
                Id = p.thingIDNumber,
                Label = p.LabelShort,
                Kind = ResolveThreatKind(p),
                Faction = p.Faction?.Name ?? string.Empty,
                X = p.Position.x,
                Z = p.Position.z
            })]
        };

        var taken = new HashSet<IntVec3>();
        var combatants = new List<Combatant>();
        foreach (CombatPost post in posts ?? [])
        {
            Pawn? pawn = FindColonist(post.PawnId);
            if (pawn == null || !pawn.Spawned || pawn.Map != map) continue;
            combatants.Add(DescribeCombatant(pawn, post, enemies, map, taken));
        }
        situation.Combatants = combatants;
        return situation;
    }

    private static Combatant DescribeCombatant(Pawn pawn, CombatPost post, List<Pawn> enemies, Map map, HashSet<IntVec3> taken)
    {
        Verb? verb = pawn.equipment?.PrimaryEq?.PrimaryVerb;
        bool ranged = pawn.equipment?.Primary?.def.IsRangedWeapon == true && verb != null;
        float range = ranged ? verb!.verbProps.range : 1.5f;
        Combatant combatant = BuildCombatantBase(pawn, ranged, range);
        if (pawn.Downed || !pawn.Drafted || enemies.Count == 0) return combatant;

        List<Pawn> nearby = [.. enemies.OrderBy(e => e.Position.DistanceToSquared(pawn.Position)).Take(CombatMaxEnemies)];
        CombatOption hold = EvaluateCell(pawn.Position, pawn.Position, nearby, range, map);
        hold.Key = "hold";
        hold.Kind = CombatOptionKind.Hold;
        var options = new List<CombatOption> { hold };
        taken.Add(pawn.Position);

        var anchor = new IntVec3(post.AnchorX, 0, post.AnchorZ);
        float postRadiusSq = post.Radius * post.Radius;
        List<CombatOption> allCandidates = [.. GenRadial.RadialCellsAround(pawn.Position, CombatSearchRadius, useCenter: false)
            .Where(c => c.InBounds(map) && c.Standable(map) && !taken.Contains(c)
                && c.DistanceToSquared(anchor) <= postRadiusSq
                && (c.GetFirstPawn(map) is not { } other || other == pawn))
            .Select(c => EvaluateCell(c, pawn.Position, nearby, range, map))];
        List<CombatOption> scored = [.. allCandidates
            .OrderByDescending(o => CandidateScore(o, ranged))
            .Take(CombatReachChecks)
            .Where(o => pawn.CanReach(new IntVec3(o.X, 0, o.Z), PathEndMode.OnCell, Danger.Deadly))];

        AddMoveOptions(options, scored);
        AddFallBackOption(options, pawn, hold, scored, allCandidates, ranged);
        if (!ranged) AddMeleeEngageOption(options, pawn, nearby);

        foreach (CombatOption o in options.Where(o => o.Kind is CombatOptionKind.Move or CombatOptionKind.FallBack))
        {
            taken.Add(new IntVec3(o.X, 0, o.Z));
        }
        combatant.Options = options;
        return combatant;
    }

    private static Combatant BuildCombatantBase(Pawn pawn, bool ranged, float range)
    {
        Job? job = pawn.CurJob;
        bool forcedMove = job != null && job.playerForced && job.def == JobDefOf.Goto;
        return new Combatant
        {
            PawnId = pawn.thingIDNumber,
            Name = pawn.LabelShort,
            Downed = pawn.Downed,
            Drafted = pawn.Drafted,
            Health = pawn.health.summaryHealth.SummaryHealthPercent,
            Bleeding = pawn.health.hediffSet.BleedRateTotal > 0.01f,
            CriticallyWounded = HealthUtility.TicksUntilDeathDueToBloodLoss(pawn) < GenDate.TicksPerHour * 12,
            Melee = !ranged,
            Weapon = pawn.equipment?.Primary?.LabelShortCap ?? "fists",
            Range = range,
            X = pawn.Position.x,
            Z = pawn.Position.z,
            ForcedX = forcedMove ? job!.targetA.Cell.x : null,
            ForcedZ = forcedMove ? job!.targetA.Cell.z : null
        };
    }

    private static void AddMoveOptions(List<CombatOption> options, List<CombatOption> scored)
    {
        int moveCount = 0;
        foreach (CombatOption move in scored)
        {
            if (moveCount >= CombatMoveOptions) break;
            if (options.Exists(o => Math.Abs(o.X - move.X) + Math.Abs(o.Z - move.Z) < CombatMinSpacing)) continue;
            move.Key = "move_" + (char)('a' + moveCount);
            move.Kind = CombatOptionKind.Move;
            options.Add(move);
            moveCount++;
        }
    }

    private static void AddFallBackOption(
        List<CombatOption> options,
        Pawn pawn,
        CombatOption hold,
        List<CombatOption> scored,
        List<CombatOption> allCandidates,
        bool ranged)
    {
        CombatOption? fallBack = scored
            .Where(o => o.NearestEnemy > hold.NearestEnemy + 2f && !options.Contains(o))
            .OrderByDescending(o => o.Cover).ThenByDescending(o => o.NearestEnemy)
            .FirstOrDefault();
        // 遠程射手被敵人貼臉時，即使沒有高掩體格也要提供拉開距離的後撤選項。
        if (fallBack == null && ranged && hold.NearestEnemy <= 3f)
        {
            fallBack = allCandidates
                .Where(o => o.NearestEnemy > hold.NearestEnemy + 1.5f && !options.Contains(o))
                .OrderByDescending(o => o.NearestEnemy).ThenByDescending(o => o.Cover)
                .Take(4)
                .FirstOrDefault(o => pawn.CanReach(new IntVec3(o.X, 0, o.Z), PathEndMode.OnCell, Danger.Deadly));
        }
        if (fallBack == null) return;
        fallBack.Key = "fall_back";
        fallBack.Kind = CombatOptionKind.FallBack;
        options.Add(fallBack);
    }

    private static void AddMeleeEngageOption(List<CombatOption> options, Pawn pawn, List<Pawn> nearby)
    {
        Pawn? target = nearby.FirstOrDefault(e => pawn.CanReach(e, PathEndMode.Touch, Danger.Deadly));
        if (target == null) return;
        options.Add(new CombatOption
        {
            Key = "engage",
            Kind = CombatOptionKind.Engage,
            TargetId = target.thingIDNumber,
            TargetLabel = target.LabelShort,
            X = target.Position.x,
            Z = target.Position.z,
            NearestEnemy = 0f,
            Travel = target.Position.DistanceTo(pawn.Position)
        });
    }

    private static CombatOption EvaluateCell(IntVec3 cell, IntVec3 from, List<Pawn> enemies, float range, Map map)
    {
        int exposed = 0;
        int inRange = 0;
        float blockSum = 0f;
        float nearest = 0f;
        bool any = false;
        foreach (IntVec3 enemy in enemies.Select(e => e.Position))
        {
            float distance = cell.DistanceTo(enemy);
            nearest = any ? Math.Min(nearest, distance) : distance;
            any = true;
            if (!GenSight.LineOfSight(enemy, cell, map)) continue;
            exposed++;
            blockSum += CoverUtility.CalculateOverallBlockChance(cell, enemy, map);
            if (distance <= range) inRange++;
        }
        return new CombatOption
        {
            X = cell.x,
            Z = cell.z,
            Cover = exposed == 0 ? 1f : blockSum / exposed,
            ExposedTo = exposed,
            TargetsInRange = inRange,
            NearestEnemy = nearest,
            Travel = cell.DistanceTo(from)
        };
    }

    /// <summary>只用來決定哪些格子值得列給決策模型看，不替它做選擇。</summary>
    private static float CandidateScore(CombatOption o, bool ranged)
    {
        float score = o.Cover * 2f - o.Travel * 0.05f;
        if (ranged) score += o.TargetsInRange == 0 ? -1.5f : Math.Min(o.TargetsInRange, 3) * 0.5f;
        return score;
    }
}
