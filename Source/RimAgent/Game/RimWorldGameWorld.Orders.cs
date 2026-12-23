using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace RimAgent.Game;

internal sealed partial class RimWorldGameWorld
{
    private static readonly Dictionary<int, HashSet<int>> TrackedOrderedJobs = [];

    public CommandResult SetDrafted(int pawnId, bool drafted)
    {
        Pawn? pawn = FindColonist(pawnId);
        if (pawn == null) return CommandResult.Fail(ColonistNotFound);
        if (pawn.drafter == null) return CommandResult.Fail($"{pawn.LabelShort} cannot be drafted");
        if (pawn.Downed && drafted) return CommandResult.Fail($"{pawn.LabelShort} is downed");
        pawn.drafter.Drafted = drafted;
        return CommandResult.Ok();
    }

    public CommandResult OrderMoveTo(int pawnId, int x, int z, bool queue = false, bool track = true)
    {
        Map map = Map;
        Pawn? pawn = FindColonist(pawnId);
        if (pawn == null) return CommandResult.Fail(ColonistNotFound);
        if (!pawn.Drafted) return CommandResult.Fail($"{pawn.LabelShort} is not drafted");
        var cell = new IntVec3(x, 0, z);
        if (!cell.InBounds(map)) return CommandResult.Fail("cell is outside the map");
        if (!cell.Standable(map)) return CommandResult.Fail("cell is not standable");
        if (!pawn.CanReach(cell, PathEndMode.OnCell, Danger.Deadly)) return CommandResult.Fail($"{pawn.LabelShort} cannot reach that cell");

        return TakeOrderedJob(pawn, JobMaker.MakeJob(JobDefOf.Goto, cell), string.Empty, queue, track);
    }

    public CommandResult OrderAttack(int pawnId, int targetId, bool queue = false, bool track = false)
    {
        Pawn? pawn = FindColonist(pawnId);
        if (pawn == null) return CommandResult.Fail(ColonistNotFound);
        if (!pawn.Drafted) return CommandResult.Fail($"{pawn.LabelShort} is not drafted");
        Thing? target = FindThing(targetId);
        if (target == null) return CommandResult.Fail("target not found on the map");
        // 不打自己人、囚犯與友好派系：模型一次幻覺就能開火，那是外交事件。無派系的野生動物照舊可打（狩獵）。
        if (target.Faction == Faction.OfPlayer) return CommandResult.Fail($"{target.LabelShort} belongs to the colony");
        if (target is Pawn { IsPrisonerOfColony: true }) return CommandResult.Fail($"{target.LabelShort} is the colony's prisoner");
        if (target.Faction != null && !target.HostileTo(Faction.OfPlayer)) return CommandResult.Fail($"{target.LabelShort} belongs to a faction that is not hostile to the colony");

        bool ranged = pawn.equipment?.Primary?.def.IsRangedWeapon == true;
        Job job = JobMaker.MakeJob(ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, target);
        return TakeOrderedJob(pawn, job, string.Empty, queue, track);
    }

    public CommandResult OrderHold(int pawnId)
    {
        Pawn? pawn = FindColonist(pawnId);
        if (pawn == null) return CommandResult.Fail(ColonistNotFound);
        if (!pawn.Drafted) return CommandResult.Fail($"{pawn.LabelShort} is not drafted");
        Job? job = pawn.CurJob;
        if (job is { playerForced: true } && (job.def == JobDefOf.Goto || job.def == JobDefOf.AttackMelee || job.def == JobDefOf.AttackStatic))
        {
            pawn.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: true, canReturnToPool: true);
        }
        return CommandResult.Ok();
    }

    public CommandResult OrderJob(int pawnId, string job, int targetId, bool queue = false)
    {
        Pawn? pawn = FindColonist(pawnId);
        if (pawn == null) return CommandResult.Fail(ColonistNotFound);
        if (pawn.Downed) return CommandResult.Fail($"{pawn.LabelShort} is downed");
        if (!pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) return CommandResult.Fail($"{pawn.LabelShort} cannot use their hands");
        Thing? target = FindThing(targetId);
        if (target == null) return CommandResult.Fail("target not found on the map");
        if (!pawn.CanReach(target, PathEndMode.ClosestTouch, Danger.Deadly)) return CommandResult.Fail($"{pawn.LabelShort} cannot reach {target.LabelShort}");

        return job switch
        {
            "rescue" => OrderRescue(pawn, target as Pawn, queue),
            "capture" => OrderCapture(pawn, target as Pawn, queue),
            "tend" => OrderTend(pawn, target as Pawn, queue),
            "strip" => OrderStrip(pawn, target, queue),
            "equip" => OrderEquip(pawn, target, queue),
            "wear" => OrderWear(pawn, target, queue),
            "enter_casket" => OrderEnterCasket(pawn, target, queue),
            _ => CommandResult.Fail($"unknown job \"{job}\""),
        };
    }

    // 以下檢查照遊戲的右鍵選單（FloatMenuOptionProvider_*），只拒絕會惹惱派系或需要玩家另外確認的情況。
    private static CommandResult OrderRescue(Pawn pawn, Pawn? patient, bool queue)
    {
        if (patient == null) return CommandResult.Fail("only pawns can be rescued");
        // 任務地圖上等人救的難民走「提供幫助」，救了就加入。
        if (patient.mindState.WillJoinColonyIfRescued)
        {
            return TakeOrderedJob(pawn, JobMaker.MakeJob(JobDefOf.OfferHelp, patient), $"offering help to {patient.LabelShort}; they join once helped", queue, track: true);
        }
        if (!patient.Downed) return CommandResult.Fail($"{patient.LabelShort} is not downed");
        if (patient.Faction != null && patient.Faction.HostileTo(Faction.OfPlayer)) return CommandResult.Fail($"{patient.LabelShort} is hostile; use capture to take them prisoner");
        if (patient.IsPrisonerOfColony || patient.IsSlaveOfColony) return CommandResult.Fail($"{patient.LabelShort} is the colony's prisoner or slave; wardens and doctors handle them");
        if (!HealthAIUtility.CanRescueNow(pawn, patient, forced: true)) return CommandResult.Fail($"{pawn.LabelShort} cannot rescue {patient.LabelShort} right now");
        if (patient.playerSettings?.medCare == MedicalCareCategory.NoCare) return CommandResult.Fail($"{patient.LabelShort}'s medical care is set to no care");

        Building_Bed? bed = RestUtility.FindBedFor(patient, pawn, checkSocialProperness: false)
                            ?? RestUtility.FindBedFor(patient, pawn, checkSocialProperness: false, ignoreOtherReservations: true);
        if (bed == null) return CommandResult.Fail(patient.RaceProps.Animal ? "no free animal bed" : "no free bed for them; build or free a bed first");
        Job rescue = JobMaker.MakeJob(JobDefOf.Rescue, patient, bed);
        rescue.count = 1;
        return TakeOrderedJob(pawn, rescue, string.Create(CultureInfo.InvariantCulture, $"carrying {patient.LabelShort} to {bed.LabelShort} at ({bed.Position.x}, {bed.Position.z})"), queue, track: true);
    }

    private static CommandResult OrderCapture(Pawn pawn, Pawn? prisoner, bool queue)
    {
        if (prisoner == null) return CommandResult.Fail("only pawns can be captured");
        if (!prisoner.CanBeCaptured()) return CommandResult.Fail($"{prisoner.LabelShort} cannot be captured (they must be downed and not already the colony's)");
        // 抓非敵對派系的人會惹惱整個派系，那是外交決定，不讓模型一句話就做。
        if (prisoner.Faction != null && prisoner.Faction != Faction.OfPlayer && !prisoner.Faction.Hidden && !prisoner.Faction.HostileTo(Faction.OfPlayer))
        {
            return CommandResult.Fail($"capturing {prisoner.LabelShort} would anger {prisoner.Faction.Name}; refused");
        }
        if (!HealthAIUtility.CanRescueNow(pawn, prisoner, forced: true)) return CommandResult.Fail($"{pawn.LabelShort} cannot capture {prisoner.LabelShort} right now");

        Building_Bed? bed = RestUtility.FindBedFor(prisoner, pawn, checkSocialProperness: false, ignoreOtherReservations: false, GuestStatus.Prisoner)
                            ?? RestUtility.FindBedFor(prisoner, pawn, checkSocialProperness: false, ignoreOtherReservations: true, GuestStatus.Prisoner);
        if (bed == null) return CommandResult.Fail("no free prisoner bed; set a bed for prisoners first");
        Job capture = JobMaker.MakeJob(JobDefOf.Capture, prisoner, bed);
        capture.count = 1;
        string note = string.Create(CultureInfo.InvariantCulture, $"taking {prisoner.LabelShort} to {bed.LabelShort} at ({bed.Position.x}, {bed.Position.z})");
        if (!prisoner.guest.Recruitable) note += "; they are unrecruitable";
        return TakeOrderedJob(pawn, capture, note, queue, track: true);
    }

    private static CommandResult OrderTend(Pawn doctor, Pawn? patient, bool queue)
    {
        if (!ValidateTendOrder(doctor, patient, out string? failReason))
        {
            return CommandResult.Fail(failReason);
        }

        // 找藥與建工作同 WorkGiver_Tend：藥在別人身上（背包、架子）時第三個目標是它的持有者。
        Thing? medicine = HealthAIUtility.FindBestMedicine(doctor, patient);
        Job tend = CreateTendJob(patient, medicine);
        tend.count = 1;
        tend.draftedTend = doctor.Drafted;
        return TakeOrderedJob(doctor, tend, $"tending {patient.LabelShort} " + (medicine == null ? "without medicine" : "with " + medicine.def.label), queue, track: true);
    }

    private static bool ValidateTendOrder(Pawn doctor, [NotNullWhen(true)] Pawn? patient, [NotNullWhen(false)] out string? failReason)
    {
        failReason = null;
        if (patient == null) { failReason = "only pawns can be tended"; return false; }
        if (doctor.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) { failReason = $"{doctor.LabelShort} is incapable of doctoring"; return false; }
        if (!patient.health.HasHediffsNeedingTend()) { failReason = $"{patient.LabelShort} does not need tending"; return false; }
        bool ours = patient.IsColonist || patient.IsQuestLodger() || patient.IsPrisonerOfColony || patient.IsSlaveOfColony
                    || (patient.Faction == Faction.OfPlayer && patient.IsAnimal);
        if (!patient.Downed && (patient.HostileTo(doctor.Faction) || !ours)) { failReason = $"{patient.LabelShort} will not accept treatment"; return false; }
        if (patient == doctor && doctor.playerSettings != null && !doctor.playerSettings.selfTend) { failReason = $"self-tend is disabled for {doctor.LabelShort}"; return false; }
        if (patient.InAggroMentalState && !patient.health.hediffSet.HasHediff(HediffDefOf.Scaria)) { failReason = $"{patient.LabelShort} is in an aggressive mental state"; return false; }
        return true;
    }

    private static Job CreateTendJob(Pawn patient, Thing? medicine)
    {
        if (medicine == null)
        {
            return JobMaker.MakeJob(JobDefOf.TendPatient, patient);
        }
        if (medicine.SpawnedParentOrMe != medicine)
        {
            return JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine, medicine.SpawnedParentOrMe);
        }
        return JobMaker.MakeJob(JobDefOf.TendPatient, patient, medicine);
    }

    private static CommandResult OrderStrip(Pawn pawn, Thing target, bool queue)
    {
        if (!StrippableUtility.CanBeStrippedByColony(target)) return CommandResult.Fail($"{target.LabelShort} cannot be stripped by the colony");
        if (target is Pawn living && living.HasExtraHomeFaction()) return CommandResult.Fail($"{target.LabelShort} is quest-related");
        Pawn? owner = target as Pawn ?? (target as Corpse)?.InnerPawn;
        if (owner?.Faction != null && owner.Faction != Faction.OfPlayer && !owner.Faction.HostileTo(Faction.OfPlayer))
        {
            return CommandResult.Fail($"stripping {target.LabelShort} would hurt relations with {owner.Faction.Name}; refused");
        }
        return TakeOrderedJobUnforbiddingTarget(pawn, JobMaker.MakeJob(JobDefOf.Strip, target), target,
            $"stripping {target.LabelShort}", queue);
    }

    private static CommandResult OrderEquip(Pawn pawn, Thing item, bool queue)
    {
        if (item is Apparel)
        {
            return CommandResult.Fail($"{item.LabelShort} is apparel; equip only picks up weapons. Use order_job with job=wear instead");
        }
        if (pawn.equipment == null || !item.HasComp<CompEquippable>()) return CommandResult.Fail($"{item.LabelShort} is not a weapon or equipment");
        if (item.def.IsWeapon && pawn.WorkTagIsDisabled(WorkTags.Violent)) return CommandResult.Fail($"{pawn.LabelShort} is incapable of violence");
        if (item.def.IsRangedWeapon && pawn.WorkTagIsDisabled(WorkTags.Shooting)) return CommandResult.Fail($"{pawn.LabelShort} is incapable of shooting");
        if (item.IsBurning()) return CommandResult.Fail($"{item.LabelShort} is burning");
        if (pawn.IsQuestLodger() && !EquipmentUtility.QuestLodgerCanEquip(item, pawn)) return CommandResult.Fail($"{pawn.LabelShort} cannot equip it (quest-related)");
        if (!EquipmentUtility.CanEquip(item, pawn, out string reason, checkBonded: false)) return CommandResult.Fail(reason);
        // 靈魂綁定武器在遊戲裡要玩家按確認，不代答。
        if (EquipmentUtility.AlreadyBondedToWeapon(item, pawn) || !EquipmentUtility.GetPersonaWeaponConfirmationText(item, pawn).NullOrEmpty())
        {
            return CommandResult.Fail($"{item.LabelShort} is a persona weapon; bonding needs the player's confirmation in-game");
        }
        return TakeOrderedJobUnforbiddingTarget(pawn, JobMaker.MakeJob(JobDefOf.Equip, item), item,
            $"equipping {item.LabelShort}", queue);
    }

    private static CommandResult OrderWear(Pawn pawn, Thing item, bool queue)
    {
        if (item is not Apparel apparel) return CommandResult.Fail($"{item.LabelShort} is not apparel; use equip for weapons");
        if (pawn.apparel == null) return CommandResult.Fail($"{pawn.LabelShort} cannot wear apparel");
        if (apparel.IsBurning()) return CommandResult.Fail($"{apparel.LabelShort} is burning");
        if (pawn.apparel.WouldReplaceLockedApparel(apparel)) return CommandResult.Fail($"{pawn.LabelShort} cannot replace locked apparel");
        if (pawn.IsMutant && pawn.mutant.Def.disableApparel) return CommandResult.Fail($"{pawn.LabelShort} cannot wear apparel ({pawn.mutant.Def.LabelCap})");
        if (!ApparelUtility.HasPartsToWear(pawn, apparel.def)) return CommandResult.Fail($"{pawn.LabelShort} lacks the body parts to wear {apparel.LabelShort}");
        if (!EquipmentUtility.CanEquip(apparel, pawn, out string reason)) return CommandResult.Fail(reason);
        // 替換裝備會損失機兵頻寬時原版會跳確認框，不代答。
        Apparel? replaced = ApparelUtility.GetApparelReplacedByNewApparel(pawn, apparel);
        if (replaced != null && ModsConfig.BiotechActive
            && MechanitorUtility.IsMechanitor(pawn) && pawn.apparel.Wearing(replaced)
            && MechanitorUtility.TryGetMechsLostFromDroppingThing(pawn, replaced, out _, out _))
        {
            return CommandResult.Fail($"wearing {apparel.LabelShort} would replace {replaced.LabelShort} and lose mech bandwidth; that needs the player's confirmation in-game");
        }
        return TakeOrderedJobUnforbiddingTarget(pawn, JobMaker.MakeJob(JobDefOf.Wear, apparel), apparel,
            $"wearing {apparel.LabelShort}", queue);
    }

    private static CommandResult OrderEnterCasket(Pawn pawn, Thing target, bool queue)
    {
        if (target is not Building_CryptosleepCasket casket) return CommandResult.Fail($"{target.LabelShort} is not a cryptosleep casket");
        if (pawn.IsQuestLodger()) return CommandResult.Fail("guests cannot use cryptosleep caskets");
        if (casket.HasAnyContents) return CommandResult.Fail($"{casket.LabelShort} is already occupied");
        if (!pawn.CanReach(casket, PathEndMode.InteractionCell, Danger.Deadly)) return CommandResult.Fail($"{pawn.LabelShort} cannot reach {casket.LabelShort}");
        // 心靈羈絆的伴侶就在附近時，遊戲會跳確認（分開會有負面效果），不代答。
        if (ModsConfig.BiotechActive
            && pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.PsychicBond) is Hediff_PsychicBond bond
            && ThoughtWorker_PsychicBondProximity.NearPsychicBondedPerson(pawn, bond))
        {
            return CommandResult.Fail($"entering would separate {pawn.LabelShort} from their psychic bond partner; that needs the player's confirmation in-game");
        }
        return TakeOrderedJob(pawn, JobMaker.MakeJob(JobDefOf.EnterCryptosleepCasket, casket),
            string.Create(CultureInfo.InvariantCulture, $"entering {casket.LabelShort} at ({casket.Position.x}, {casket.Position.z})"), queue, track: true);
    }

    private static CommandResult TakeOrderedJobUnforbiddingTarget(Pawn pawn, Job job, Thing target, string note, bool queue)
    {
        bool wasForbidden = target.IsForbidden(Faction.OfPlayer);
        target.SetForbidden(value: false, warnOnFail: false);
        bool accepted = false;
        try
        {
            CommandResult result = TakeOrderedJob(pawn, job, note, queue, track: true);
            accepted = result.Success;
            return result;
        }
        finally
        {
            if (!accepted && wasForbidden) target.SetForbidden(value: true, warnOnFail: false);
        }
    }

    private static CommandResult TakeOrderedJob(Pawn pawn, Job job, string note, bool queue, bool track)
    {
        job.playerForced = true;
        if (!pawn.jobs.TryTakeOrderedJob(job, JobTag.Misc, requestQueueing: queue))
        {
            return CommandResult.Fail($"{pawn.LabelShort} refused the order");
        }
        if (track) TrackOrderedJob(pawn, job, queue);
        return CommandResult.Ok(note);
    }

    private static void TrackOrderedJob(Pawn pawn, Job job, bool queue)
    {
        int trackedId;
        if (pawn.CurJob == job || pawn.jobs.jobQueue.Contains(job))
        {
            trackedId = job.loadID;
        }
        else if (pawn.CurJob?.JobIsSameAs(pawn, job) == true)
        {
            trackedId = pawn.CurJob.loadID;
        }
        else
        {
            // 目標就在腳下時，工作在 TryTakeOrderedJob 內就做完：留空集合表示已完成，不能改追蹤當下無關的工作。
            if (!queue || !TrackedOrderedJobs.ContainsKey(pawn.thingIDNumber)) TrackedOrderedJobs[pawn.thingIDNumber] = [];
            return;
        }
        RecordTrackedJobId(pawn.thingIDNumber, trackedId, replaceExisting: !queue);
    }

    private static void RecordTrackedJobId(int pawnId, int jobLoadId, bool replaceExisting)
    {
        if (replaceExisting || !TrackedOrderedJobs.TryGetValue(pawnId, out HashSet<int>? ids))
        {
            TrackedOrderedJobs[pawnId] = [jobLoadId];
            return;
        }
        ids.Add(jobLoadId);
    }

    private static IEnumerable<int> EnumeratePawnJobIds(Pawn pawn)
    {
        if (pawn.CurJob != null) yield return pawn.CurJob.loadID;
        foreach (QueuedJob queued in pawn.jobs.jobQueue)
        {
            if (queued?.job != null) yield return queued.job.loadID;
        }
    }

    private static HashSet<int> CapturePawnJobIds(Pawn pawn) => [.. EnumeratePawnJobIds(pawn)];

    private static void TrackNewFloatMenuJobs(Pawn pawn, HashSet<int> before)
    {
        HashSet<int> current = CapturePawnJobIds(pawn);
        List<int> added = [.. current.Where(id => !before.Contains(id))];
        if (added.Count == 0) return;
        // 只保留仍在執行的舊追蹤 ID，不依賴鍵盤狀態判斷是否排隊。
        if (!TrackedOrderedJobs.TryGetValue(pawn.thingIDNumber, out HashSet<int>? tracked))
        {
            tracked = [];
            TrackedOrderedJobs[pawn.thingIDNumber] = tracked;
        }
        tracked.IntersectWith(current);
        foreach (int id in added) tracked.Add(id);
    }

    public void ClearTrackedOrderedJobs() => TrackedOrderedJobs.Clear();

    public OrderedJobWaitStatus GetOrderedJobWaitStatus()
    {
        if (TrackedOrderedJobs.Count == 0) return new OrderedJobWaitStatus();
        int active = 0;
        var summary = new List<string>();
        foreach (KeyValuePair<int, HashSet<int>> entry in TrackedOrderedJobs)
        {
            Pawn? pawn = FindColonist(entry.Key);
            if (pawn == null || !pawn.Spawned || pawn.Dead || pawn.Downed)
            {
                if (pawn != null) summary.Add($"{pawn.LabelShort}: {(pawn.Downed ? "downed" : "unavailable")}");
                continue;
            }
            if (HasAnyTrackedJob(pawn, entry.Value))
            {
                active++;
            }
            else
            {
                string activity = pawn.CurJob?.GetReport(pawn) ?? "idle";
                summary.Add($"{pawn.LabelShort}: {activity}");
            }
        }
        return new OrderedJobWaitStatus
        {
            HasTracked = true,
            ActiveCount = active,
            FinishedSummary = summary
        };
    }

    private static bool HasAnyTrackedJob(Pawn pawn, HashSet<int> trackedIds) =>
        EnumeratePawnJobIds(pawn).Any(trackedIds.Contains);

    public CommandResult SetForbidden(CellRectSpec? area, string labelContains, bool forbidden)
    {
        Map map = Map;
        bool hasNeedle = !string.IsNullOrEmpty(labelContains);
        var changed = new List<Thing>();
        // HaulableEver 涵蓋物品與屍體；迷霧裡的東西玩家還看不到，不動。
        foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).Where(t => CanSetForbidden(t, area, hasNeedle, labelContains, forbidden)).ToList())
        {
            t.SetForbidden(forbidden, warnOnFail: false);
            changed.Add(t);
        }
        if (changed.Count == 0)
        {
            string state = forbidden ? "allowed" : "forbidden";
            return CommandResult.Fail($"no visible item or corpse there is currently {state}" + (hasNeedle ? $" matching \"{labelContains}\"" : string.Empty));
        }
        IEnumerable<string> labels = changed.Take(10).Select(t => t.LabelShort);
        return CommandResult.Ok($"{changed.Count} item(s): {string.Join(", ", labels)}{(changed.Count > 10 ? ", …" : string.Empty)}");
    }

    private static bool CanSetForbidden(Thing t, CellRectSpec? area, bool hasNeedle, string labelContains, bool targetForbidden)
    {
        if (!t.Spawned || t.Fogged()) return false;
        if (area.HasValue && !area.Value.Contains(t.Position.x, t.Position.z)) return false;
        if (t.TryGetComp<CompForbiddable>() == null || t.IsForbidden(Faction.OfPlayer) == targetForbidden) return false;
        if (hasNeedle && !MatchesLabel(t, labelContains)) return false;
        return true;
    }
}
