using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using DevTools.Testing;
using RimAgent.Game;
using RimAgent.Knowledge;
using RimWorld;
using Verse;
using Verse.Grammar;

namespace RimAgent.InGameTests;

#pragma warning disable MA0036, S1118 // 同 StartupTests.cs：DevTools 只註冊非 static 的類別
internal sealed partial class StartupTests
{
    private const string MiliraPackageId = "Ancot.MiliraRace";
    private const string MiliraArmor = "Milira_DaedalusArmor";

    /// <summary>
    /// SAG2 自動收錄啟用模組：真實 DefDatabase 與語言檔上能建出文件，不含官方內容與 RimAgent 自己。
    /// 有載入 Milira Race 時，再查 Def 描述、任務文字、事件信件與介面說明各一筆。
    /// </summary>
    [Test]
    public static void ActiveModContentIsIndexedForWikiSearch()
    {
        var timer = Stopwatch.StartNew();
        IReadOnlyList<WikiDocument> docs = ModKnowledgeSource.Knowledge.Build();
        long buildMs = timer.ElapsedMilliseconds;
        var index = new WikiBm25Index(docs);
        Log.Message(TestHelpers.LogPrefix + string.Create(CultureInfo.InvariantCulture,
            $"ModKnowledge {docs.Count} docs, build {buildMs} ms, index {timer.ElapsedMilliseconds - buildMs} ms: ")
            + string.Join("; ", docs.GroupBy(d => d.Infobox["Mod"] + "/" + d.Infobox.GetValueOrDefault("Type", "interface"), StringComparer.Ordinal).Select(g => $"{g.Key}={g.Count()}")));

        var failures = new List<string>();
        HashSet<string> excluded = [.. LoadedModManager.RunningModsListForReading.Where(m => m.IsOfficialMod || m == TestHelpers.RimAgentContent).Select(m => m.Name)];
        failures.AddRange(docs.Where(d => excluded.Contains(d.Infobox["Mod"])).Select(d => "should be excluded: " + d.Title));

        if (ModsConfig.IsActive(MiliraPackageId))
        {
            foreach (string defName in new[] { MiliraArmor, "Milira_AngelismChurch", "Milira_Fortress", "Milira_ChurchIntro", "Milira_MilianCluster" })
            {
                WikiDocument doc = index.FindByTitle(defName);
                if (doc == null) failures.Add("missing " + defName);
                else Log.Message(TestHelpers.LogPrefix + $"ModKnowledge {doc.Title}: {doc.Overview}");
            }
            if (index.FindByTitle(MiliraArmor) is { Sections.Count: 0 } armor && WikiBm25Index.ContainsCjk(armor.Overview)) failures.Add("missing English original of Milira_DaedalusArmor");
            if (!docs.Any(d => d.Sections.Any(s => s.Heading == "Milira.SwitchFlyDesc"))) failures.Add("missing interface text Milira.SwitchFlyDesc");
            failures.AddRange(MissingMiliraRelations(index));
        }
        failures.AddRange(DisplacedWikiHits(docs));
        TestHelpers.AssertNone(failures, "mod knowledge");
    }

    /// <summary>裝甲寫得出研究、工作檯與模組材料，研究寫得出解鎖項目。</summary>
    private static List<string> MissingMiliraRelations(WikiBm25Index index)
    {
        var failures = new List<string>();
        string armor = index.FindByTitle(MiliraArmor)?.Overview ?? string.Empty;
        string research = index.FindByTitle("Milira_Apparel_Daedalus")?.Overview ?? string.Empty;
        failures.AddRange(new[] { "Requires research: ", "(Milira_Apparel_Daedalus)", "Made at: ", "(Milira_SunPlateSteel)" }.Where(t => !armor.Contains(t, StringComparison.Ordinal)).Select(t => "armor lacks " + t));
        if (index.FindByTitle(MiliraArmor)?.Infobox.GetValueOrDefault("Category")?.StartsWith("equipment, apparel", StringComparison.Ordinal) != true) failures.Add("armor lacks its category");
        if (!research.Contains("(Milira_DaedalusArmor)", StringComparison.Ordinal)) failures.Add("research does not list the armor it unlocks");
        Log.Message(TestHelpers.LogPrefix + "ModKnowledge research: " + research);
        return failures;
    }

    /// <summary>生態區關聯兩個方向都有；以原版 Def 驗證，不需要加動植物的模組。</summary>
    [Test]
    public static void ModKnowledgeRelatesWildlifeToBiomes()
    {
        RecipeLinks noRecipes = Links([]);
        BiomeDef biome = BiomeDefOf.TemperateForest;
        ThingDef animal = biome.AllWildAnimals.First().race;
        ThingDef plant = biome.AllWildPlants[0];

        var failures = new List<string>();
        failures.AddRange(new[] { animal, plant }
            .Where(d => !Targets(d, "Found in biomes").Any(t => t.Contains(biome.defName, StringComparison.Ordinal)))
            .Select(d => $"{d.defName} lacks {biome.defName}"));
        if (!Targets(biome, "Wild animals").Any(t => t.Contains(animal.defName, StringComparison.Ordinal))) failures.Add("biome lacks " + animal.defName);
        if (!Targets(biome, "Wild plants").Any(t => t.Contains(plant.defName, StringComparison.Ordinal))) failures.Add("biome lacks " + plant.defName);
        TestHelpers.AssertNone(failures, "mod knowledge biomes");

        IEnumerable<string> Targets(Def def, string relation) => ModKnowledgeRelations.Of(def, noRecipes).Where(r => r.Name == relation).SelectMany(r => r.Targets);
    }

    private static RecipeLinks Links(RecipeDef[] making, ThingDef product = null) =>
        new(making.ToLookup(_ => product), Array.Empty<ThingDef>().ToLookup(_ => (RecipeDef)null));

    /// <summary>一次建好的配方與工作檯對照，要和遊戲逐一配方查到的相同。</summary>
    [Test]
    public static void ModKnowledgeBenchesMatchTheGame()
    {
        RecipeLinks links = RecipeLinks.FromDatabase();
        TestHelpers.AssertNone(
            [.. DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => !links.Benches[r].ToHashSet().SetEquals(r.AllRecipeUsers)).Select(r => r.defName)],
            "mod knowledge benches");
    }

    /// <summary>同一產物的多種配方是擇一：只有每種都要的才算必需，其餘另外標明。</summary>
    [Test]
    public static void ModKnowledgeKeepsAlternativeRecipesApart()
    {
        var shared = new ResearchProjectDef { defName = "RimAgentTest_Shared" };
        var basic = new ResearchProjectDef { defName = "RimAgentTest_Basic" };
        var advanced = new ResearchProjectDef { defName = "RimAgentTest_Advanced" };
        var product = new ThingDef { defName = "RimAgentTest_Product", category = ThingCategory.Item };
        RecipeDef[] recipes =
        [
            new() { defName = "RimAgentTest_BasicRecipe", researchPrerequisites = [shared, basic] },
            new() { defName = "RimAgentTest_AdvancedRecipe", researchPrerequisites = [shared, advanced] }
        ];

        // Def 以快取的名稱雜湊比較相等；沒經過載入流程的要自己算，否則全都視為相同。
        foreach (Def def in (Def[])[shared, basic, advanced, product, .. recipes]) def.ResolveDefNameHash();

        var failures = new List<string>();
        Expect(recipes, "Requires research: RimAgentTest_Shared; Research for some recipes only: RimAgentTest_Basic, RimAgentTest_Advanced");
        Expect(recipes[..1], "Requires research: RimAgentTest_Shared, RimAgentTest_Basic");
        TestHelpers.AssertNone(failures, "mod knowledge recipes");

        void Expect(RecipeDef[] making, string expected)
        {
            string actual = string.Join("; ", ModKnowledgeRelations.Of(product, Links(making, product)).Where(r => r.Targets.Count > 0).Select(r => $"{r.Name}: {string.Join(", ", r.Targets)}"));
            if (actual != expected) failures.Add($"expected [{expected}] but got [{actual}]");
        }
    }

    #pragma warning disable S2094 // 測試只需要一個自訂的 Def 子類別
    private sealed class DerivedThingDef : ThingDef;
    #pragma warning restore S2094

    /// <summary>被後面的模組取代的 Def 不收；讀取時丟例外的 Def 只略過自己；英文語言檔尚未載入時會先載入。</summary>
    [Test]
    public static void ModKnowledgeSkipsReplacedAndBrokenDefs()
    {
        ModContentPack mod = LoadedModManager.RunningModsListForReading.First(m => !m.IsOfficialMod && m != TestHelpers.RimAgentContent);
        var defs = (List<Def>)mod.AllDefs;
        int originalCount = defs.Count;
        LoadedLanguage originalDefault = LanguageDatabase.defaultLanguage;
        try
        {
            mod.AddDef(new ThingDef { defName = ThingDefOf.Steel.defName, category = ThingCategory.Item, label = "steel", description = "Replaced by a later mod." });
            var broken = new QuestScriptDef { defName = "RimAgentTest_BrokenQuest", questDescriptionRules = new RulePack { include = [null] } };
            mod.AddDef(broken);
            DefDatabase<QuestScriptDef>.Add(broken);
            var derived = new DerivedThingDef { defName = "RimAgentTest_Derived", category = ThingCategory.Item, label = "derived", description = "Declared with a mod's own Def subclass." };
            mod.AddDef(derived);
            DefDatabase<ThingDef>.Add(derived);
            var brokenRecipe = new RecipeDef { defName = "RimAgentTest_BrokenRecipe", label = "broken recipe", description = "Its ingredient list is broken.", ingredients = [null], products = [null] };
            mod.AddDef(brokenRecipe);
            DefDatabase<RecipeDef>.Add(brokenRecipe);
            LanguageDatabase.defaultLanguage = new LoadedLanguage(originalDefault.folderName);

            IReadOnlyList<WikiDocument> docs = ModKnowledgeSource.Knowledge.Build();

            var failures = new List<string>();
            if (docs.Any(d => d.Overview == "Replaced by a later mod.")) failures.Add("replaced def was indexed");
            if (!docs.Any(d => d.Overview == derived.description)) failures.Add("def of a derived type was not indexed");
            if (!docs.Any(d => d.Overview.StartsWith(brokenRecipe.description, StringComparison.Ordinal))) failures.Add("def with broken relations lost its description");
            if (LanguageDatabase.defaultLanguage.keyedReplacements.Count == 0) failures.Add("default language was not loaded");
            TestHelpers.AssertNone(failures, "mod knowledge defs");
        }
        finally
        {
            LanguageDatabase.defaultLanguage = originalDefault;
            defs.RemoveRange(originalCount, defs.Count - originalCount);
            if (DefDatabase<QuestScriptDef>.GetNamedSilentFail("RimAgentTest_BrokenQuest") is { } added)
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), typeof(QuestScriptDef), "Remove", added);
            if (DefDatabase<RecipeDef>.GetNamedSilentFail("RimAgentTest_BrokenRecipe") is { } addedRecipe)
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), typeof(RecipeDef), "Remove", addedRecipe);
            if (DefDatabase<ThingDef>.GetNamedSilentFail("RimAgentTest_Derived") is { } addedThing)
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), typeof(ThingDef), "Remove", addedThing);
        }
    }

    /// <summary>原版問題的第一名不該因為加入模組內容而換成模組條目。</summary>
    private static List<string> DisplacedWikiHits(IReadOnlyList<WikiDocument> docs)
    {
        string bundle = Path.Combine(TestHelpers.RimAgentContent.RootDir, "AgentPack", "Knowledge", "wiki_knowledge.json");
        using var store = new WikiKnowledgeStore(bundle);
        WikiBm25Index index = store.GetIndex();
        string[] queries = ["突击步枪", "瘟疫 治疗", "太阳能发电机", "机械师 带宽", "如何招募囚犯", "心灵敏感度", "charge rifle", "mechanoid cluster", "shield belt", "infection immunity", "geothermal generator", "royal title permits", "机械加工台", "machining table", "microelectronics", "钢铁", "temperate forest"];
        List<string> before = [.. queries.Select(q => index.Search(q, 1)[0].Document.Title)];
        index.UpsertSource("mods", docs);
        List<string> after = [.. queries.Select(q => index.Search(q, 1)[0].Document.Title)];
        return [.. queries.Select((q, i) => (q, i)).Where(x => before[x.i] != after[x.i]).Select(x => $"{x.q}: {before[x.i]} -> {after[x.i]}")];
    }
}
