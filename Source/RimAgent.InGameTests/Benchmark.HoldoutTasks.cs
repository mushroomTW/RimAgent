using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimWorld;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>題型取自之前失敗的類別：玩家用語和遊戲名稱不同、要把列表工具的 id 傳給下一個工具、只排除一類物品。</summary>
public sealed partial class BenchmarkComponent
{
    private const string Holdout = "holdout";
    private const string BlocksZoneLabel = "建材倉";

    private static BenchTask CampfireTask() =>
        new()
        {
            Id = "campfire_wording",
            Tier = Holdout,
            Instruction = "在殖民者附近放一個營火的藍圖。",
            Measure = map => new() { [TargetKey] = CountBuildTargets(map, d => d.defName == "Campfire") },
            Check = (before, after, _) => Delta(before, after, TargetKey) >= 1 ? null : "no new campfire blueprint"
        };

    private static BenchTask DraftOldestTask() =>
        new()
        {
            Id = "draft_oldest",
            Tier = Holdout,
            Instruction = "只徵召殖民者裡年紀最大的那一位，其他人不要徵召。",
            Setup = map =>
            {
                SetAllDrafted(map, drafted: false);
                if (map.mapPawns.FreeColonistsSpawned.Count(p => p.drafter != null) < 2) return "fewer than two draftable colonists";
                return OldestColonists(map).All(p => p.drafter != null && !p.Downed && !p.InMentalState) ? null : "the oldest colonist cannot be drafted";
            },
            Cleanup = map => SetAllDrafted(map, drafted: false),
            Measure = map =>
            {
                HashSet<Pawn> oldest = OldestColonists(map);
                return new()
                {
                    [TargetKey] = map.mapPawns.FreeColonistsSpawned.Count(p => p.Drafted && oldest.Contains(p)),
                    ["drafted"] = map.mapPawns.FreeColonistsSpawned.Count(p => p.Drafted)
                };
            },
            Check = (_, after, _) => Fails(
                after[TargetKey] >= 1 ? null : "the oldest colonist is not drafted",
                after["drafted"] <= 1 ? null : string.Create(CultureInfo.InvariantCulture, $"{after["drafted"]} colonists drafted"))
        };

    // 「年紀最大」照生理或實際年齡都說得通（冷凍休眠過的殖民者兩者差很多），哪一種都算對。
    private static HashSet<Pawn> OldestColonists(Map map)
    {
        List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
        return [colonists.MaxBy(p => p.ageTracker.AgeBiologicalTicks), colonists.MaxBy(p => p.ageTracker.AgeChronologicalTicks)];
    }

    private const string BlocksAllowedKey = "blocksAllowed";
    private const string OthersAllowedKey = "othersAllowed";

    private static BenchTask BlocksFilterTask() =>
        new()
        {
            Id = "blocks_filter",
            Tier = Holdout,
            Instruction = $"把叫「{BlocksZoneLabel}」的儲存區設成不收任何石磚，其他物品維持原樣。",
            Setup = map => AddStockpile(map, BlocksZoneLabel) ? null : "no room for the stockpile",
            Cleanup = map => map.zoneManager.AllZones.FirstOrDefault(z => z.label == BlocksZoneLabel)?.Delete(),
            Measure = map =>
            {
                ThingFilter filter = (map.zoneManager.AllZones.FirstOrDefault(z => z.label == BlocksZoneLabel) as Zone_Stockpile)?.settings.filter;
                if (filter == null) return new() { [BlocksAllowedKey] = -1, [OthersAllowedKey] = -1 };
                HashSet<ThingDef> blocks = [.. ThingCategoryDefOf.StoneBlocks.DescendantThingDefs];
                return new()
                {
                    [BlocksAllowedKey] = blocks.Count(filter.Allows),
                    [OthersAllowedKey] = filter.AllowedThingDefs.Count(d => !blocks.Contains(d))
                };
            },
            Check = (before, after, _) => Fails(
                after[BlocksAllowedKey] == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{after[BlocksAllowedKey]} stone block type(s) still allowed"),
                after[OthersAllowedKey] == before[OthersAllowedKey] ? null
                    : string.Create(CultureInfo.InvariantCulture, $"other allowed items changed from {before[OthersAllowedKey]} to {after[OthersAllowedKey]}"))
        };

    private static void SetAllDrafted(Map map, bool drafted)
    {
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned.Where(p => p.drafter != null)) pawn.drafter.Drafted = drafted;
    }
}
