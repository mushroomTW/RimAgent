using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DevTools.Testing;
using HarmonyLib;
using RimAgent.Game;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RimAgent.InGameTests;

internal sealed partial class MapWorldTests
{
    [Test]
    public void SetWorkPriorityWritesVanillaSetting()
    {
        if (TestHelpers.SkipWithoutMap(nameof(SetWorkPriorityWritesVanillaSetting))) return;
        Pawn pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.workSettings != null && p.workSettings.EverWork);
        WorkTypeDef workType = pawn == null ? null : DefDatabase<WorkTypeDef>.AllDefsListForReading.FirstOrDefault(w => w.visible && !pawn.WorkTypeIsDisabled(w));
        if (workType == null)
        {
            TestHelpers.Skip(nameof(SetWorkPriorityWritesVanillaSetting), "no colonist with an enabled work type");
            return;
        }

        // GetPriority 在手動優先級關閉時把 1..4 都回報成 3；復原要用存著的原始值。
        DefMap<WorkTypeDef, int> raw = Traverse.Create(pawn.workSettings).Field("priorities").GetValue<DefMap<WorkTypeDef, int>>();
        int original = raw[workType];
        bool originalManual = Current.Game.playSettings.useWorkPriorities;
        int target = original == 1 ? 2 : 1;
        List<Pawn> others = [.. Find.CurrentMap.mapPawns.FreeColonistsSpawned.Where(p => p != pawn && p.workSettings != null)];
        var failures = new List<string>();
        try
        {
            // 先關掉手動優先級，讓命令一定走「開啟」那條路；清掉其他殖民者的工作順序髒標記，看命令有沒有通知到他們。
            Current.Game.playSettings.useWorkPriorities = false;
            foreach (Pawn other in others) Traverse.Create(other.workSettings).Field("workGiversDirty").SetValue(value: false);

            CommandResult result = _world.SetWorkPriority(pawn.thingIDNumber, workType.defName, target);
            if (!result.Success) failures.Add(CommandFailed + result.Error);
            if (!Current.Game.playSettings.useWorkPriorities) failures.Add("manual priorities were not turned on for priority " + target.ToString(CultureInfo.InvariantCulture));
            if (pawn.workSettings.GetPriority(workType) != target)
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"{pawn.LabelShort} {workType.defName}: vanilla priority {pawn.workSettings.GetPriority(workType)}, expected {target}"));
            foreach (Pawn other in others.Where(o => !Traverse.Create(o.workSettings).Field("workGiversDirty").GetValue<bool>()))
                failures.Add($"{other.LabelShort}: work order cache not refreshed after manual priorities turned on");
        }
        finally
        {
            pawn.workSettings.SetPriority(workType, original);
            Current.Game.playSettings.useWorkPriorities = originalManual;
            RimWorldGameWorld.NotifyUseWorkPrioritiesChanged();
        }
        TestHelpers.AssertNone(failures, "set_work_priority");
    }

    [Test]
    public void SetTimeAssignmentWritesVanillaTimetable()
    {
        if (TestHelpers.SkipWithoutMap(nameof(SetTimeAssignmentWritesVanillaTimetable))) return;
        Pawn pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.timetable != null);
        if (pawn == null)
        {
            TestHelpers.Skip(nameof(SetTimeAssignmentWritesVanillaTimetable), "no colonist with a timetable");
            return;
        }
        const int hour = 0;
        TimeAssignmentDef original = pawn.timetable.GetAssignment(hour);
        TimeAssignmentDef target = DefDatabase<TimeAssignmentDef>.AllDefsListForReading.First(d => d != original);
        var failures = new List<string>();
        try
        {
            CommandResult result = _world.SetTimeAssignment(pawn.thingIDNumber, hour, target.defName);
            if (!result.Success) failures.Add(CommandFailed + result.Error);
            if (pawn.timetable.GetAssignment(hour) != target)
                failures.Add($"hour {hour}: vanilla {pawn.timetable.GetAssignment(hour)?.defName}, expected {target.defName}");
        }
        finally
        {
            pawn.timetable.SetAssignment(hour, original);
        }
        TestHelpers.AssertNone(failures, "set_time_assignment");
    }

    [Test]
    public void SetTimeSpeedWritesTickManager()
    {
        if (TestHelpers.SkipWithoutMap(nameof(SetTimeSpeedWritesTickManager))) return;
        TimeSpeed original = Find.TickManager.CurTimeSpeed;
        TimeSpeed target = original == TimeSpeed.Normal ? TimeSpeed.Fast : TimeSpeed.Normal;
        var failures = new List<string>();
        try
        {
            CommandResult result = _world.SetTimeSpeed(target.ToString());
            if (!result.Success) failures.Add(CommandFailed + result.Error);
            if (Find.TickManager.CurTimeSpeed != target) failures.Add($"tick manager at {Find.TickManager.CurTimeSpeed}, expected {target}");
            bool allowUltrafast = _world.TimeSpeeds.Any(s => string.Equals(s.DefName, "Ultrafast", StringComparison.OrdinalIgnoreCase));
            CommandResult ultra = _world.SetTimeSpeed("Ultrafast");
            if (allowUltrafast)
            {
                if (!ultra.Success) failures.Add("Ultrafast was rejected while available: " + ultra.Error);
                else if (Find.TickManager.CurTimeSpeed != TimeSpeed.Ultrafast) failures.Add($"tick manager at {Find.TickManager.CurTimeSpeed}, expected Ultrafast");
            }
            else if (ultra.Success)
            {
                failures.Add("Ultrafast was accepted while unavailable");
            }
        }
        finally
        {
            Find.TickManager.CurTimeSpeed = original;
        }
        TestHelpers.AssertNone(failures, "set_time_speed");
    }

    [Test]
    public void AllowedAreaAndSelfTendWriteVanillaState()
    {
        if (TestHelpers.SkipWithoutMap(nameof(AllowedAreaAndSelfTendWriteVanillaState))) return;
        Map map = Find.CurrentMap;
        Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.playerSettings != null);
        if (pawn == null)
        {
            TestHelpers.Skip(nameof(AllowedAreaAndSelfTendWriteVanillaState), "no colonist with playerSettings");
            return;
        }
        const string areaName = "RimAgentTestArea";
        Area originalArea = pawn.playerSettings.AreaRestrictionInPawnCurrentMap;
        bool originalSelfTend = pawn.playerSettings.selfTend;
        var rect = new CellRectSpec(pawn.Position.x, pawn.Position.z, pawn.Position.x, pawn.Position.z);
        var failures = new List<string>();
        try
        {
            CommandResult added = _world.AddAllowedArea(areaName, rect);
            if (!added.Success) failures.Add("add allowed area failed: " + added.Error);

            CommandResult assigned = _world.SetColonistArea(pawn.thingIDNumber, areaName);
            if (!assigned.Success || !string.Equals(pawn.playerSettings.AreaRestrictionInPawnCurrentMap?.Label, areaName, StringComparison.OrdinalIgnoreCase))
                failures.Add("set colonist area failed: " + assigned.Error);

            CommandResult tend = _world.SetSelfTend(pawn.thingIDNumber, !originalSelfTend);
            if (!tend.Success || pawn.playerSettings.selfTend == originalSelfTend)
                failures.Add("set self-tend failed: " + tend.Error);

            CommandResult cleared = _world.SetColonistArea(pawn.thingIDNumber, string.Empty);
            if (!cleared.Success || pawn.playerSettings.AreaRestrictionInPawnCurrentMap != null)
                failures.Add("clear colonist area failed: " + cleared.Error);

            CommandResult deleted = _world.DeleteAllowedArea(areaName);
            if (!deleted.Success) failures.Add("delete allowed area failed: " + deleted.Error);
        }
        finally
        {
            pawn.playerSettings.AreaRestrictionInPawnCurrentMap = originalArea;
            pawn.playerSettings.selfTend = originalSelfTend;
            Area_Allowed leftover = map.areaManager.AllAreas.OfType<Area_Allowed>()
                .FirstOrDefault(a => string.Equals(a.Label, areaName, StringComparison.OrdinalIgnoreCase));
            leftover?.Delete();
        }
        TestHelpers.AssertNone(failures, "allowed area & self-tend");
    }

    [Test]
    public void HediffLookupNamesTheSurgeryThatInstallsIt()
    {
        if (DefDatabase<RecipeDef>.GetNamedSilentFail("InstallPegLeg") == null)
        {
            TestHelpers.Skip(nameof(HediffLookupNamesTheSurgeryThatInstallsIt), "no InstallPegLeg recipe");
            return;
        }
        var tools = new RimAgent.Tools.DefLookupTools(_world);
        string hediff = tools.LookupDef("PegLeg", DefLookupKind.Hediff);
        string surgery = tools.LookupDef("InstallPegLeg", DefLookupKind.Recipe);

        var failures = new List<string>();
        if (!hediff.Contains("InstallPegLeg", StringComparison.Ordinal)) failures.Add("hediff lookup does not name the surgery: " + hediff);
        if (!surgery.Contains("schedule_surgery", StringComparison.Ordinal)) failures.Add("recipe lookup does not point at schedule_surgery: " + surgery);
        if (!surgery.Contains(ThingDefOf.WoodLog.label, StringComparison.Ordinal)) failures.Add("recipe lookup does not list the wood ingredient: " + surgery);
        TestHelpers.AssertNone(failures, "peg leg surgery lookup");
    }

    [Test]
    public void StockpileFilterTakesACategoryAndAFailedCallChangesNothing()
    {
        if (TestHelpers.SkipWithoutMap(nameof(StockpileFilterTakesACategoryAndAFailedCallChangesNothing))) return;
        Map map = Find.CurrentMap;
        IntVec3 cell = map.AllCells.FirstOrDefault(c => c.Standable(map) && c.GetEdifice(map) == null && map.zoneManager.ZoneAt(c) == null);
        var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        zone.AddCell(cell);
        try
        {
            ThingFilter filter = zone.settings.filter;
            filter.SetDisallowAll();
            var failures = new List<string>();
            if (!_world.StorageCategories.Any(c => c.DefName == ThingCategoryDefOf.Foods.defName)) failures.Add("StorageCategories lacks Foods");

            var tools = new RimAgent.Tools.ZoneTools(_world);
            string conflict = tools.SetZoneFilter(zone.ID.ToString(CultureInfo.InvariantCulture), ThingCategoryDefOf.Foods.label + ", " + ThingDefOf.RawPotatoes.label, ThingDefOf.RawPotatoes.label);
            if (!conflict.StartsWith("Error:", StringComparison.Ordinal)) failures.Add("conflict was not refused: " + conflict);
            if (filter.Allows(ThingDefOf.MealSimple)) failures.Add("a refused call still allowed the Foods category");

            string text = tools.SetZoneFilter(zone.ID.ToString(CultureInfo.InvariantCulture), ThingCategoryDefOf.Foods.label, ThingDefOf.RawPotatoes.label);
            if (!filter.Allows(ThingDefOf.MealSimple)) failures.Add("Foods category did not allow simple meals: " + text);
            if (filter.Allows(ThingDefOf.RawPotatoes)) failures.Add("the item disallowed with its category stayed allowed: " + text);

            RimAgent.Tools.Result<DefInfo> steel = RimAgent.Tools.DefResolver.Resolve("鋼鐵", [new DefInfo("Steel", "钢铁")], "item");
            if (steel.Value?.DefName != "Steel") failures.Add("Traditional name did not fold onto the Simplified label; is the variant table embedded? " + steel.Error);
            TestHelpers.AssertNone(failures, "stockpile category filter");
        }
        finally
        {
            zone.Delete();
        }
    }

    [Test]
    public void SurgeryWithUnknownPartListsTheParts()
    {
        if (TestHelpers.SkipWithoutMap(nameof(SurgeryWithUnknownPartListsTheParts))) return;
        RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail("RemoveBodyPart");
        Pawn pawn = recipe == null ? null : Find.CurrentMap.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => recipe.Worker.GetPartsToApplyOn(p, recipe).Any());
        if (pawn == null)
        {
            TestHelpers.Skip(nameof(SurgeryWithUnknownPartListsTheParts), "no colonist with a removable body part");
            return;
        }

        int billsBefore = pawn.BillStack.Count;
        string expected = recipe.Worker.GetPartsToApplyOn(pawn, recipe).First().LabelCap;
        CommandResult result = _world.ScheduleSurgery(new SurgeryRequest { PawnId = pawn.thingIDNumber, RecipeDefName = recipe.defName, BodyPartLabel = "no such part" });

        var failures = new List<string>();
        if (result.Success) failures.Add("surgery on an unknown part was scheduled");
        if (!result.Message.Contains(expected, StringComparison.Ordinal)) failures.Add($"error does not list the part {expected}: {result.Message}");
        if (pawn.BillStack.Count != billsBefore) failures.Add("a bill was added");
        TestHelpers.AssertNone(failures, "schedule_surgery unknown part");
    }
}
