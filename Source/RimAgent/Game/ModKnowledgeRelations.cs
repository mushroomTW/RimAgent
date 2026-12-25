using System;
using System.Collections.Generic;
using System.Linq;
using RimAgent.Knowledge;
using RimWorld;
using Verse;

namespace RimAgent.Game;

/// <summary>產物由哪些配方製作、配方在哪些工作檯進行。遊戲的 <c>RecipeDef.AllRecipeUsers</c> 每次都掃過全部 ThingDef，逐一配方呼叫在大型模組清單會卡住，所以先一次建好。</summary>
internal sealed record RecipeLinks(ILookup<ThingDef, RecipeDef> Making, ILookup<RecipeDef, ThingDef> Benches)
{
    public static RecipeLinks FromDatabase()
    {
        List<RecipeDef> recipes = DefDatabase<RecipeDef>.AllDefsListForReading;
        return new RecipeLinks(
            recipes.SelectMany(r => (r.products ?? []).OfType<ThingDefCountClass>().Select(p => (p.thingDef, Recipe: r))).ToLookup(x => x.thingDef, x => x.Recipe),
            recipes.SelectMany(r => (r.recipeUsers ?? []).Select(b => (Recipe: r, Bench: b)))
                .Concat(DefDatabase<ThingDef>.AllDefsListForReading.SelectMany(b => (b.recipes ?? []).Select(r => (Recipe: r, Bench: b))))
                .ToLookup(x => x.Recipe, x => x.Bench));
    }
}

/// <summary>Def 之間的關聯，只給名稱；造價、數值與研究進度由 lookup_def 查。</summary>
internal static class ModKnowledgeRelations
{
    public static IEnumerable<ModRelation> Of(Def def, RecipeLinks recipes) => def switch
    {
        ThingDef thing => OfThing(thing, [.. recipes.Making[thing]], recipes.Benches),
        TerrainDef terrain => [Research(terrain.researchPrerequisites), Materials(CostsOf(terrain.CostList))],
        RecipeDef recipe => OfRecipe(recipe, recipes.Benches),
        ResearchProjectDef research =>
        [
            Research((research.prerequisites ?? []).Concat(research.hiddenPrerequisites ?? [])),
            Relation("Unlocks", research.UnlockedDefs)
        ],
        BiomeDef biome => [Relation("Wild animals", biome.AllWildAnimals.Select(k => k.race)), Relation("Wild plants", biome.AllWildPlants)],
        _ => []
    };

    private static IEnumerable<ModRelation> OfThing(ThingDef thing, List<RecipeDef> making, ILookup<RecipeDef, ThingDef> benches)
    {
        (List<Def> research, List<Def> optionalResearch) = Split(making, ResearchOf);
        (List<Def> materials, List<Def> optionalMaterials) = Split(making, MaterialsOf);
        yield return Research((thing.researchPrerequisites ?? []).Concat(thing.plant?.sowResearchPrerequisites ?? []).Concat(research));
        yield return Relation("Research for some recipes only", optionalResearch);
        yield return Relation("Made at", making.SelectMany(r => benches[r]));
        yield return Materials(CostsOf(thing.CostList).Concat(materials));
        yield return Relation("Modded materials for some recipes only", optionalMaterials.Where(IsModded));
        yield return Relation("Found in biomes", BiomesOf(thing));
    }

    private static IEnumerable<ModRelation> OfRecipe(RecipeDef recipe, ILookup<RecipeDef, ThingDef> benches)
    {
        yield return Research(ResearchOf(recipe));
        // 手術的使用者是每一種可動手術的種族，不是工作檯。
        if (!recipe.IsSurgery) yield return Relation("Made at", benches[recipe]);
        yield return Materials(MaterialsOf(recipe));
        yield return Relation("Makes", (recipe.products ?? []).Select(p => p?.thingDef));
    }

    private static IEnumerable<BiomeDef> BiomesOf(ThingDef thing)
    {
        if (thing.plant != null) return DefDatabase<BiomeDef>.AllDefsListForReading.Where(b => b.CommonalityOfPlant(thing) > 0f);
        if (thing.race == null) return [];
        List<PawnKindDef> kinds = [.. DefDatabase<PawnKindDef>.AllDefsListForReading.Where(k => k.race == thing)];
        return DefDatabase<BiomeDef>.AllDefsListForReading.Where(b => kinds.Exists(k => IsWildIn(b, k)));
    }

    private static bool IsWildIn(BiomeDef biome, PawnKindDef kind) =>
        biome.CommonalityOfAnimal(kind) > 0f || biome.CommonalityOfPollutionAnimal(kind) > 0f || biome.CommonalityOfCoastalAnimal(kind) > 0f;

    private static IEnumerable<ResearchProjectDef?> ResearchOf(RecipeDef recipe) =>
        (recipe.researchPrerequisites ?? []).Append(recipe.researchPrerequisite);

    // 同一產物的多種配方是擇一：每種都要的才算必需。
    private static (List<Def> Always, List<Def> Sometimes) Split(List<RecipeDef> making, Func<RecipeDef, IEnumerable<Def?>> needs)
    {
        List<HashSet<Def>> perRecipe = [.. making.Select(r => needs(r).OfType<Def>().ToHashSet())];
        ILookup<bool, Def> split = perRecipe.SelectMany(n => n).Distinct().ToLookup(d => perRecipe.TrueForAll(n => n.Contains(d)));
        return ([.. split[true]], [.. split[false]]);
    }

    private static IEnumerable<ThingDef?> MaterialsOf(RecipeDef recipe) =>
        (recipe.ingredients ?? []).Where(i => i.IsFixedIngredient).Select(i => i.FixedIngredient);

    private static IEnumerable<ThingDef?> CostsOf(List<ThingDefCountClass>? costs) => (costs ?? []).Select(c => c.thingDef);

    private static ModRelation Research(IEnumerable<Def?>? projects) => Relation("Requires research", projects);

    // 只列模組自己的材料：鋼鐵、零組件幾乎每項都用，會占滿多跳檢索的聯想名額。
    private static ModRelation Materials(IEnumerable<Def?> materials) => Relation("Modded materials", materials.Where(IsModded));

    private static bool IsModded(Def? def) => def?.modContentPack is { IsOfficialMod: false };

    private static ModRelation Relation(string name, IEnumerable<Def?>? targets) =>
        new(name, [.. (targets ?? []).OfType<Def>().Distinct().Select(Name)]);

    private static string Name(Def def) =>
        def.label.NullOrEmpty() || string.Equals(def.label, def.defName, StringComparison.OrdinalIgnoreCase) ? def.defName : $"{def.label.StripTags()} ({def.defName})";
}
