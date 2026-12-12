using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimAgent.Game;

/// <summary>
/// lookup_def 的資料來源：數值照遊戲「i」資訊卡（Def.SpecialDisplayStats + StatsReportUtility.StatsToDraw），
/// 模組加的數值與組件資訊自動涵蓋；再補資訊卡沒有的取得方式、用途與研究狀態。
/// </summary>
internal sealed partial class RimWorldGameWorld
{
    private const int MaxListedSources = 6;
    private const int MaxListedNames = 10;

    // 原版私有方法：資訊卡的說明列 + StatDef 數值 + 材料係數。用反射呼叫才能與資訊卡一致；找不到時只剩 SpecialDisplayStats。
    private static readonly MethodInfo? StatsToDrawMethod =
        AccessTools.Method(typeof(StatsReportUtility), "StatsToDraw", [typeof(Def), typeof(ThingDef)]);

    private readonly Dictionary<string, IReadOnlyList<DefInfo>> _lookupCatalogs = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DefInfo> GetLookupCatalog(string kind)
    {
        string key = kind ?? string.Empty;
        if (_lookupCatalogs.TryGetValue(key, out IReadOnlyList<DefInfo>? cached)) return cached;
        if (string.Equals(key, DefLookupKind.Mod, StringComparison.OrdinalIgnoreCase))
        {
            List<DefInfo> mods = [.. LoadedModManager.RunningModsListForReading.Select(m => new DefInfo(m.PackageIdPlayerFacing, m.Name))];
            _lookupCatalogs[key] = mods;
            return mods;
        }
        IEnumerable<Def>? defs = key.ToLowerInvariant() switch
        {
            // 藍圖、框架與屍體會讓名稱比對出一堆同名候選（「muffalo corpse」），不收。
            DefLookupKind.Thing => DefDatabase<ThingDef>.AllDefsListForReading.Where(d =>
                d.category is ThingCategory.Item or ThingCategory.Building or ThingCategory.Plant or ThingCategory.Pawn
                && !d.IsBlueprint && !d.IsFrame && !d.IsCorpse),
            DefLookupKind.Terrain => DefDatabase<TerrainDef>.AllDefsListForReading,
            DefLookupKind.Research => DefDatabase<ResearchProjectDef>.AllDefsListForReading,
            DefLookupKind.Hediff => DefDatabase<HediffDef>.AllDefsListForReading,
            DefLookupKind.Recipe => DefDatabase<RecipeDef>.AllDefsListForReading,
            _ => null
        };
        if (defs == null) return [];
        List<DefInfo> catalog = [.. defs.Select(d => new DefInfo(d.defName, d.label) { Note = CatalogNote(d) })];
        _lookupCatalogs[key] = catalog;
        return catalog;
    }

    public DefLookupInfo? LookupDef(string kind, string defName)
    {
        if (string.Equals(kind, DefLookupKind.Mod, StringComparison.OrdinalIgnoreCase)) return LookupMod(defName);
        Def? def = (kind ?? string.Empty).ToLowerInvariant() switch
        {
            DefLookupKind.Thing => DefDatabase<ThingDef>.GetNamedSilentFail(defName),
            DefLookupKind.Terrain => DefDatabase<TerrainDef>.GetNamedSilentFail(defName),
            DefLookupKind.Research => DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName),
            DefLookupKind.Hediff => DefDatabase<HediffDef>.GetNamedSilentFail(defName),
            DefLookupKind.Recipe => DefDatabase<RecipeDef>.GetNamedSilentFail(defName),
            _ => null
        };
        if (def == null) return null;

        // 用材料做的東西沒給材料時，部分數值算不出來；資訊卡同樣以預設材料顯示。
        ThingDef? stuff = def is ThingDef { MadeFromStuff: true } made ? GenStuff.DefaultStuffFor(made) : null;
        var facts = new List<string>();
        if (def.modContentPack is { IsOfficialMod: false } source)
        {
            facts.Add($"Added by the mod {source.Name}; vanilla knowledge may not apply.");
        }
        if (stuff != null) facts.Add($"Stats assume the default material {stuff.label ?? stuff.defName}.");
        switch (def)
        {
            case ThingDef thing: facts.AddRange(ThingFacts(thing)); break;
            case ResearchProjectDef research: facts.AddRange(ResearchFacts(research)); break;
            case HediffDef hediff: facts.AddRange(HediffFacts(hediff)); break;
            case RecipeDef recipe: facts.AddRange(RecipeDefFacts(recipe)); break;
        }

        return new DefLookupInfo
        {
            Kind = (kind ?? string.Empty).ToLowerInvariant(),
            DefName = def.defName,
            Label = def.label ?? def.defName,
            Description = (def.description ?? string.Empty).StripTags().Trim(),
            Stats = InfoCardStats(def, stuff),
            Facts = facts
        };
    }

    private static List<DefStatEntry> InfoCardStats(Def def, ThingDef? stuff)
    {
        var entries = new List<StatDrawEntry>();
        StatRequest req = def is BuildableDef buildable ? StatRequest.For(buildable, stuff) : StatRequest.ForEmpty();
        AddSafely(entries, () => def.SpecialDisplayStats(req));
        // StatsToDraw 第一個一定是說明列（DescriptionEntry），說明已另外輸出，跳過。
        if (StatsToDrawMethod != null) AddSafely(entries, () => (StatsToDrawMethod.Invoke(null, [def, stuff]) as IEnumerable<StatDrawEntry>)?.Skip(1) ?? []);

        var stats = new List<(int Order, int Priority, DefStatEntry Entry)>();
        foreach (StatDrawEntry e in entries)
        {
            try
            {
                if (!e.ShouldDisplay()) continue;
                stats.Add((e.category?.displayOrder ?? int.MaxValue, e.DisplayPriorityWithinCategory, new DefStatEntry
                {
                    Category = e.category?.defName ?? "Other",
                    CategoryLabel = e.category != null ? e.category.LabelCap.ToString() : "Other",
                    Label = e.LabelCap ?? string.Empty,
                    Value = (e.ValueString ?? string.Empty).StripTags()
                }));
            }
            catch (Exception)
            {
                // 少數模組數值在沒有實體 Thing 時算不出來；略過那一列，其餘照常。
            }
        }
        // 同資訊卡：類別順序 → 類別內優先度（大的在前）→ 名稱。
        return [.. stats.OrderBy(s => s.Order).ThenByDescending(s => s.Priority).ThenBy(s => s.Entry.Label, StringComparer.CurrentCulture).Select(s => s.Entry)];
    }

    /// <summary>逐筆取出；某些組件假設有實體 Thing 而在列舉中途拋例外，保留已取得的部分。</summary>
    private static void AddSafely(List<StatDrawEntry> into, Func<IEnumerable<StatDrawEntry>> source)
    {
        try
        {
            foreach (StatDrawEntry e in source()) into.Add(e);
        }
        catch (Exception)
        {
            // 原版的 StatDrawEntry 可能在某些 def 上拋出（例如缺少圖表資源）；忽略該個別 stat，繼續下一個。
        }
    }

    private static IEnumerable<string> ThingFacts(ThingDef def)
    {
        List<ThingDef> things = DefDatabase<ThingDef>.AllDefsListForReading;
        List<RecipeDef> making = [.. DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.products != null && r.products.Any(p => p.thingDef == def))];

        foreach (string fact in RecipeFacts(making, def)) yield return fact;
        foreach (string fact in PlantFacts(things, def)) yield return fact;
        foreach (string fact in MineableFacts(things, def)) yield return fact;
        foreach (string fact in AnimalProductFacts(things, def)) yield return fact;
        foreach (string fact in TraderFacts(def)) yield return fact;
        foreach (string fact in IngredientFacts(def)) yield return fact;
        foreach (string fact in BuildFacts(things, def)) yield return fact;
        if (ThingReadinessFact(def, making) is { } readiness) yield return readiness;
    }

    private static IEnumerable<string> RecipeFacts(List<RecipeDef> making, ThingDef def)
    {
        foreach (RecipeDef recipe in making.Take(MaxListedSources)) yield return RecipeFact(recipe, def);
        if (making.Count > MaxListedSources) yield return string.Create(CultureInfo.InvariantCulture, $"{making.Count - MaxListedSources} more recipes also make it.");
    }

    private static IEnumerable<string> PlantFacts(List<ThingDef> things, ThingDef def)
    {
        string? plants = NameList(things.Where(d => d.plant?.harvestedThingDef == def), d => string.Create(CultureInfo.InvariantCulture, $"{Name(d)} (yield {d.plant.harvestYield:0.#})"));
        if (plants != null) yield return "Harvested from: " + plants + ".";
    }

    private static IEnumerable<string> MineableFacts(List<ThingDef> things, ThingDef def)
    {
        string? rocks = NameList(things.Where(d => d.building?.mineableThing == def), d => string.Create(CultureInfo.InvariantCulture, $"{Name(d)} (yield {d.building.mineableYield})"));
        if (rocks != null) yield return "Mined from: " + rocks + ".";
    }

    private static IEnumerable<string> AnimalProductFacts(List<ThingDef> things, ThingDef def)
    {
        // 屍體 ThingDef 也帶 race，會讓每種動物出現兩次。
        List<ThingDef> races = [.. things.Where(d => d.race != null && !d.IsCorpse)];
        var animal = new List<string>();
        AddNames(animal, "butchering", races.Where(d => d.race.meatDef == def || d.race.leatherDef == def));
        AddNames(animal, "milking", races.Where(d => d.GetCompProperties<CompProperties_Milkable>()?.milkDef == def));
        AddNames(animal, "shearing", races.Where(d => d.GetCompProperties<CompProperties_Shearable>()?.woolDef == def));
        AddNames(animal, "eggs from", races.Where(d => d.GetCompProperties<CompProperties_EggLayer>()?.eggUnfertilizedDef == def));
        if (animal.Count > 0) yield return "From animals: " + string.Join("; ", animal) + ".";
    }

    private static IEnumerable<string> TraderFacts(ThingDef def)
    {
        if (def.category == ThingCategory.Item && def.tradeability.TraderCanSell()) yield return "Traders can sell it.";
    }

    private static IEnumerable<string> IngredientFacts(ThingDef def)
    {
        string? ingredientIn = NameList(DefDatabase<RecipeDef>.AllDefsListForReading.Where(r =>
            r.ingredients != null && r.ingredients.Any(i => i.IsFixedIngredient && i.FixedIngredient == def)), r => r.label ?? r.defName);
        if (ingredientIn != null) yield return "Ingredient of recipes: " + ingredientIn + ".";
    }

    private static IEnumerable<string> BuildFacts(List<ThingDef> things, ThingDef def)
    {
        string? builds = NameList(things.Where(d => d.BuildableByPlayer && CostsInclude(d, def))
            .Cast<BuildableDef>()
            .Concat(DefDatabase<TerrainDef>.AllDefsListForReading.Where(d => d.BuildableByPlayer && CostsInclude(d, def))), Name);
        if (builds != null) yield return "Used to build: " + builds + ".";
    }

    private static string RecipeFact(RecipeDef recipe, ThingDef product)
    {
        List<string> benches = Benches(recipe);
        var parts = new List<string> { benches.Count > 0 ? "at " + string.Join(", ", benches.Take(4)) : "no workbench lists it" };
        parts.AddRange(RecipeRequirements(recipe));
        int count = recipe.products.First(p => p.thingDef == product).count;
        return string.Create(CultureInfo.InvariantCulture, $"Made by \"{recipe.label ?? recipe.defName}\" ({string.Join("; ", parts)}) -> {count}.");
    }

    private static List<string> Benches(RecipeDef recipe) => [.. recipe.AllRecipeUsers.Select(Name).Distinct(StringComparer.Ordinal)];

    private static IEnumerable<string> RecipeRequirements(RecipeDef recipe)
    {
        if (!recipe.ingredients.NullOrEmpty()) yield return "ingredients " + string.Join(", ", recipe.ingredients.Select(i => i.SummaryFor(recipe)));
        if (!recipe.skillRequirements.NullOrEmpty()) yield return "needs " + string.Join(", ", recipe.skillRequirements.Select(s => s.Summary));
        List<ResearchProjectDef> research = [.. new[] { recipe.researchPrerequisite }.Concat(recipe.researchPrerequisites ?? []).Where(r => r != null).Distinct()];
        if (research.Count > 0) yield return "research " + string.Join(", ", research.Select(ResearchWithStatus));
    }

    private static IEnumerable<string> RecipeDefFacts(RecipeDef recipe)
    {
        if (recipe.IsSurgery)
        {
            string? parts = NameList((recipe.appliedOnFixedBodyParts ?? []).Select(p => p.label ?? p.defName)
                .Concat((recipe.appliedOnFixedBodyPartGroups ?? []).Select(g => g.label ?? g.defName)), p => p);
            yield return "Surgery: schedule it on a colonist with schedule_surgery" + (parts != null ? " (body parts: " + parts + ")" : string.Empty) + ".";
        }
        else
        {
            List<string> benches = Benches(recipe);
            yield return benches.Count > 0 ? "Bill at " + string.Join(", ", benches.Take(4)) + "; add it with add_bill." : "No workbench lists it.";
        }
        foreach (string requirement in RecipeRequirements(recipe)) yield return char.ToUpperInvariant(requirement[0]) + requirement[1..] + ".";
        string? products = NameList(recipe.products ?? [], p => string.Create(CultureInfo.InvariantCulture, $"{Name(p.thingDef)} x{p.count}"));
        if (products != null) yield return "Makes: " + products + ".";
        if (recipe.addsHediff != null) yield return "Adds: " + Name(recipe.addsHediff) + ".";
        if (recipe.removesHediff != null) yield return "Removes: " + Name(recipe.removesHediff) + ".";
        if (!recipe.IsSurgery && RecipeReadinessFact(recipe) is { } readiness) yield return readiness;
    }

    private static string? ThingReadinessFact(ThingDef def, List<RecipeDef> making)
    {
        if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap is not { } map) return null;
        if (making.Count == 0 && !def.BuildableByPlayer) return null;
        int? owned = def.category == ThingCategory.Item ? MapStockCount(map, def) : (int?)null;
        List<(string Label, int Count)>? benches = making.Count > 0
            ? CountBenches(map, making.Take(MaxListedSources).SelectMany(r => r.AllRecipeUsers))
            : null;
        List<(string Label, int Have, int Need)>? materials = null;
        if (def.BuildableByPlayer && !def.CostList.NullOrEmpty())
        {
            materials = [.. def.CostList.Select(c => (Name(c.thingDef), MapStockCount(map, c.thingDef), c.count))];
        }
        else if (making.Count > 0)
        {
            materials = FixedIngredientStock(map, making[0]);
        }
        return DefLookupInfo.FormatColonyReadiness(owned, benches, materials);
    }

    private static string? RecipeReadinessFact(RecipeDef recipe)
    {
        if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap is not { } map) return null;
        List<(string Label, int Count)> benches = CountBenches(map, recipe.AllRecipeUsers);
        List<(string Label, int Have, int Need)> materials = FixedIngredientStock(map, recipe);
        return DefLookupInfo.FormatColonyReadiness(ownedCount: null, benches, materials);
    }

    private static List<(string Label, int Count)> CountBenches(Map map, IEnumerable<ThingDef> benchDefs)
    {
        List<ThingDef> distinct = [.. benchDefs.Where(b => b != null).Distinct().Take(4)];
        if (distinct.Count == 0) return [];
        List<Building> buildings = map.listerBuildings.allBuildingsColonist;
        return [.. distinct.Select(b => (Name(b), buildings.Count(x => x.def == b)))];
    }

    private static List<(string Label, int Have, int Need)> FixedIngredientStock(Map map, RecipeDef recipe)
    {
        if (recipe.ingredients.NullOrEmpty()) return [];
        var list = new List<(string Label, int Have, int Need)>();
        foreach (IngredientCount ing in recipe.ingredients)
        {
            if (!ing.IsFixedIngredient || ing.FixedIngredient == null) continue;
            int need = ing.CountRequiredOfFor(ing.FixedIngredient, recipe);
            if (need <= 0) continue;
            list.Add((Name(ing.FixedIngredient), MapStockCount(map, ing.FixedIngredient), need));
        }
        return list;
    }

    private static int MapStockCount(Map map, ThingDef def) =>
        def.CountAsResource
            ? map.resourceCounter.GetCount(def)
            : map.listerThings.ThingsOfDef(def).Sum(t => t.stackCount);

    private static IEnumerable<string> ResearchFacts(ResearchProjectDef def)
    {
        string? status = ResearchStatus(def);
        if (status != null) yield return status;
        yield return string.Create(CultureInfo.InvariantCulture, $"Cost: {def.CostApparent:0}") + (def.knowledgeCategory != null ? $" ({def.knowledgeCategory.label} knowledge)" : string.Empty) + $"; tech level {def.techLevel.ToString().ToLowerInvariant()}.";
        List<ResearchProjectDef> prerequisites = [.. (def.prerequisites ?? []).Concat(def.hiddenPrerequisites ?? []).Distinct()];
        yield return prerequisites.Count == 0 ? "Prerequisites: none." : "Prerequisites: " + string.Join(", ", prerequisites.Select(ResearchWithStatus)) + ".";
        if (def.requiredResearchBuilding != null) yield return "Needs research bench: " + Name(def.requiredResearchBuilding) + ".";
        if (!def.requiredResearchFacilities.NullOrEmpty()) yield return "Needs bench facilities: " + string.Join(", ", def.requiredResearchFacilities.Select(Name)) + ".";
        if (def.TechprintCount > 0) yield return string.Create(CultureInfo.InvariantCulture, $"Needs {def.TechprintCount} techprint(s)") + (Current.ProgramState == ProgramState.Playing ? string.Create(CultureInfo.InvariantCulture, $", {def.TechprintsApplied} applied.") : ".");
        string? unlocks = NameList(def.UnlockedDefs ?? [], d => d.label ?? d.defName);
        if (unlocks != null) yield return "Unlocks: " + unlocks + ".";
    }

    private static IEnumerable<string> HediffFacts(HediffDef def)
    {
        if (def.lethalSeverity > 0f) yield return string.Create(CultureInfo.InvariantCulture, $"Lethal at severity {def.lethalSeverity:0.##}.");
        if (def.tendable) yield return "Can be tended by a doctor.";
        if (def.chronic) yield return "Chronic.";
        List<RecipeDef> recipes = DefDatabase<RecipeDef>.AllDefsListForReading;
        // 義肢、木腿這類 hediff 是手術裝上的，描述不提；模型查到這裡若沒有手術名，會以為要先研究、自己做義肢。
        string? installs = NameList(recipes.Where(r => r.addsHediff == def), RecipeName);
        if (installs != null) yield return "Installed by surgery: " + installs + "; schedule it with schedule_surgery.";
        string? removes = NameList(recipes.Where(r => r.removesHediff == def), RecipeName);
        if (removes != null) yield return "Removed by surgery: " + removes + ".";
        if (def.CompProps<HediffCompProperties_Immunizable>() != null) yield return "The body builds immunity against it; it is a race between immunity and severity.";
        if (def.stages != null && def.stages.Count > 1)
        {
            yield return "Stages: " + string.Join(", ", def.stages.Select(s =>
                string.Create(CultureInfo.InvariantCulture, $"{(string.IsNullOrEmpty(s.label) ? "-" : s.label)} from {s.minSeverity:0.##}{(s.lifeThreatening ? " (life-threatening)" : string.Empty)}"))) + ".";
        }
    }

    private static bool CostsInclude(BuildableDef def, ThingDef material) => def.CostList != null && def.CostList.Any(c => c.thingDef == material);

    private static string? ResearchStatus(ResearchProjectDef def)
    {
        if (Current.ProgramState != ProgramState.Playing) return null;
        if (def.IsFinished) return "Status: finished.";
        if (def.ProgressReal > 0f) return string.Create(CultureInfo.InvariantCulture, $"Status: in progress, {def.ProgressApparentString} / {def.CostApparent:0}.");
        return "Status: not started" + (def.CanStartNow ? ", can start now." : ".");
    }

    private static string ResearchWithStatus(ResearchProjectDef r)
    {
        string status;
        if (Current.ProgramState == ProgramState.Playing)
        {
            status = r.IsFinished ? " (done)" : " (NOT done)";
        }
        else
        {
            status = string.Empty;
        }
        return Name(r) + status;
    }

    private static string Name(Def d) => d.label ?? d.defName;

    private static string RecipeName(RecipeDef r) => $"{Name(r)} ({r.defName})";

    private static string CatalogNote(Def def) => def switch
    {
        ThingDef thing => thing.category.ToString().ToLowerInvariant(),
        RecipeDef recipe => recipe.IsSurgery ? "surgery" : "bill",
        _ => string.Empty
    };

    private static void AddNames(List<string> into, string how, IEnumerable<ThingDef> sources)
    {
        string? names = NameList(sources, Name);
        if (names != null) into.Add(how + " " + names);
    }

    private static string? NameList<T>(IEnumerable<T> items, Func<T, string> name)
    {
        List<string> names = [.. items.Select(name).Distinct(StringComparer.Ordinal)];
        if (names.Count == 0) return null;
        string head = string.Join(", ", names.Take(MaxListedNames));
        return names.Count > MaxListedNames ? string.Create(CultureInfo.InvariantCulture, $"{head} and {names.Count - MaxListedNames} more") : head;
    }
}
