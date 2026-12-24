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
            foreach (string defName in new[] { "Milira_DaedalusArmor", "Milira_AngelismChurch", "Milira_Fortress", "Milira_ChurchIntro", "Milira_MilianCluster" })
            {
                WikiDocument doc = index.FindByTitle(defName);
                if (doc == null) failures.Add("missing " + defName);
                else Log.Message(TestHelpers.LogPrefix + $"ModKnowledge {doc.Title}: {doc.Overview}");
            }
            if (LanguageDatabase.activeLanguage != LanguageDatabase.defaultLanguage && index.FindByTitle("Milira_DaedalusArmor")?.Sections.Count != 1) failures.Add("missing English original of Milira_DaedalusArmor");
            if (!docs.Any(d => d.Sections.Any(s => s.Heading == "Milira.SwitchFlyDesc"))) failures.Add("missing interface text Milira.SwitchFlyDesc");
        }
        failures.AddRange(DisplacedWikiHits(docs));
        TestHelpers.AssertNone(failures, "mod knowledge");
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
            LanguageDatabase.defaultLanguage = new LoadedLanguage(originalDefault.folderName);

            IReadOnlyList<WikiDocument> docs = ModKnowledgeSource.Knowledge.Build();

            var failures = new List<string>();
            if (docs.Any(d => d.Overview == "Replaced by a later mod.")) failures.Add("replaced def was indexed");
            if (!docs.Any(d => d.Overview == derived.description)) failures.Add("def of a derived type was not indexed");
            if (LanguageDatabase.defaultLanguage.keyedReplacements.Count == 0) failures.Add("default language was not loaded");
            TestHelpers.AssertNone(failures, "mod knowledge defs");
        }
        finally
        {
            LanguageDatabase.defaultLanguage = originalDefault;
            defs.RemoveRange(originalCount, defs.Count - originalCount);
            if (DefDatabase<QuestScriptDef>.GetNamedSilentFail("RimAgentTest_BrokenQuest") is { } added)
                GenGeneric.InvokeStaticMethodOnGenericType(typeof(DefDatabase<>), typeof(QuestScriptDef), "Remove", added);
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
        string[] queries = ["突击步枪", "瘟疫 治疗", "太阳能发电机", "机械师 带宽", "如何招募囚犯", "心灵敏感度", "charge rifle", "mechanoid cluster", "shield belt", "infection immunity", "geothermal generator", "royal title permits"];
        List<string> before = [.. queries.Select(q => index.Search(q, 1)[0].Document.Title)];
        index.UpsertSource("mods", docs);
        List<string> after = [.. queries.Select(q => index.Search(q, 1)[0].Document.Title)];
        return [.. queries.Select((q, i) => (q, i)).Where(x => before[x.i] != after[x.i]).Select(x => $"{x.q}: {before[x.i]} -> {after[x.i]}")];
    }
}
