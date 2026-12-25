using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Knowledge;
using RimAgent.Tools;

namespace RimAgent.Tests.Knowledge;

[TestFixture]
public class ModKnowledgeTests
{
    private const string Milira = "Milira Race";
    private const string FlyText = "征召时可以切换行动模式为飞行，每秒额外消耗饱食度，饱食度低于一成时无法飞行。";

    private static readonly ModDefText[] Defs =
    [
        new(Milira, "ThingDef", "Milira_DaedalusArmor", "代达罗斯装甲", "用于在战场上指挥米莉安的装甲。"),
        new(Milira, "SitePartDef", "Milian_ClusterAwake", "米莉安集群", "该区域有一个苏醒的集群。"),
        new(Milira, "SitePartDef", "Milian_ClusterDormant", "米莉安集群", "该区域有一个休眠的集群。"),
        new(Milira, "HediffDef", "Milira_NoText", "空白", " ")
    ];

    private static WikiKnowledgeStore Store(Func<string> stamp, Func<IReadOnlyList<WikiDocument>> build) =>
        new(() => [], enableWatch: false, generated: new GeneratedKnowledge(stamp, build));

    [Test]
    public async Task ModContentIsSearchableByMeaningAndReadableByDefName()
    {
        using WikiKnowledgeStore store = Store(() => "zh", () => ModKnowledgeBuilder.Build(Defs, [new(Milira, "Milira.SwitchFlyDesc", FlyText)]));
        var tools = new WikiKnowledgeTools(store);

        Assert.That(await tools.WikiSearchAsync("指挥米莉安的装甲"), Does.Contain("Milira_DaedalusArmor").And.Contain(Milira));
        Assert.That(await tools.WikiSearchAsync("飞行 饱食度"), Does.Contain("Milira.SwitchFlyDesc"));
        Assert.That(tools.WikiRead("Milira_DaedalusArmor"), Does.Contain("指挥米莉安"));
    }

    [Test]
    public void SameLabelDefsStayDistinctAndEmptyOnesAreSkipped()
    {
        IReadOnlyList<WikiDocument> docs = ModKnowledgeBuilder.Build(Defs, []);

        Assert.That(docs.Select(d => d.Title), Is.EquivalentTo((string[])
        [
            "代达罗斯装甲 (Milira_DaedalusArmor)", "米莉安集群 (Milian_ClusterAwake)", "米莉安集群 (Milian_ClusterDormant)"
        ]));
        Assert.That(new WikiBm25Index(docs).FindByTitle("米莉安集群"), Is.Null);
    }

    [Test]
    public void InterfaceTextNeedsAContentModAndEnoughLength()
    {
        IReadOnlyList<WikiDocument> docs = ModKnowledgeBuilder.Build(Defs,
        [
            new(Milira, "Milira.SwitchFlyDesc", FlyText),
            new(Milira, "Milira.Fly", "飞行"),
            new("Smart Speed", "SmartSpeed.Desc", new string('a', 200))
        ]);

        WikiDocument text = docs.Single(d => d.Sections.Count > 0);
        Assert.That(text.Sections.Select(s => s.Heading), Is.EqualTo((string[])["Milira.SwitchFlyDesc"]));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WikiArticleKeepsItsTitleOverAModDef(bool modFirst)
    {
        var index = new WikiBm25Index();
        IReadOnlyList<WikiDocument> mod = ModKnowledgeBuilder.Build([new("Some Mod", "ThingDef", "Mod_Steel", "Steel", "Modded steel.")], []);
        WikiDocument[] wiki = [new() { Title = "Steel", Overview = "Vanilla steel." }];
        index.UpsertSource(modFirst ? "mod" : "wiki", modFirst ? mod : wiki);
        index.UpsertSource(modFirst ? "wiki" : "mod", modFirst ? wiki : mod);

        Assert.That(index.FindByTitle("Steel")?.Overview, Is.EqualTo("Vanilla steel."));
        Assert.That(index.FindByTitle("Mod_Steel")?.Overview, Is.EqualTo("Modded steel."));
    }

    [Test]
    public void LanguageChangeReplacesModContentOnTheNextCall()
    {
        string language = "en";
        int builds = 0;
        using WikiKnowledgeStore store = Store(() => language, () =>
        {
            builds++;
            return ModKnowledgeBuilder.Build([new("M", "ThingDef", "M_Item", language == "en" ? "lance" : "骑枪", "text " + language)], []);
        });
        var tools = new WikiKnowledgeTools(store);

        Assert.That(tools.WikiRead("lance"), Does.Contain("text en"));
        _ = tools.WikiRead("lance");
        Assert.That(builds, Is.EqualTo(1));

        language = "zh";
        Assert.That(tools.WikiRead("骑枪"), Does.Contain("text zh"));
        Assert.That(tools.WikiRead("lance"), Does.Contain("not found"));
    }

    [Test]
    public async Task TranslatedDefIsAlsoSearchableInEnglish()
    {
        ModDefText armor = new(Milira, "ThingDef", "Milira_DaedalusArmor", "代达罗斯装甲", "用于在战场上指挥米莉安的装甲。", "daedalus armor", "Armor for commanding Milians in battle.");
        using WikiKnowledgeStore store = Store(() => "zh", () => ModKnowledgeBuilder.Build([armor], []));
        var tools = new WikiKnowledgeTools(store);

        Assert.That(await tools.WikiSearchAsync("commanding battle"), Does.Contain("Milira_DaedalusArmor"));
        Assert.That(tools.WikiRead("daedalus armor"), Does.Contain("指挥米莉安"));
    }

    [TestCase("Броня Дедала", "Броня для командования в бою.", "командования")]
    [TestCase("다이달로스 갑옷", "전장에서 지휘하는 갑옷이다.", "갑옷")]
    [TestCase("ダイダロスアーマー", "せんじょうでしきするためのアーマー。", "アーマー")]
    public void NonLatinLanguagesAreSearchable(string label, string text, string query)
    {
        var index = new WikiBm25Index(ModKnowledgeBuilder.Build([new(Milira, "ThingDef", "Milira_DaedalusArmor", label, text)], []));

        Assert.That(index.Search(query, 1), Has.Count.EqualTo(1));
        Assert.That(index.FindByTitle(label), Is.Not.Null);
    }

    [Test]
    public void FailingModContentKeepsTheWikiAvailable()
    {
        var warnings = new List<string>();
        int builds = 0;
        using var store = new WikiKnowledgeStore(() => [], enableWatch: false, warn: warnings.Add, generated: new GeneratedKnowledge(() => "en", () =>
        {
            builds++;
            throw new InvalidOperationException("broken def");
        }));

        Assert.That(store.GetIndex(), Is.Not.Null);
        _ = store.GetIndex();
        Assert.That(builds, Is.EqualTo(1));
        Assert.That(warnings, Has.One.Contains("broken def"));
    }

    [Test]
    public async Task VanillaEvidenceDoesNotLinkToModEntries()
    {
        var index = new WikiBm25Index();
        index.UpsertSource("wiki",
        [
            new() { Title = "Plasma lance", Overview = "Fires a charge that needs repair at a bench." },
            new() { Title = "Repair", Overview = "Restores hit points." }
        ]);
        index.UpsertSource("mod", ModKnowledgeBuilder.Build(
        [
            new(Milira, "HediffDef", "Milira_Charge", "charge", "Speed bonus."),
            new(Milira, "ThingDef", "Milira_Wing", "wing", "Feathered limb.")
        ], []));

        WikiMultiHopResult result = await new WikiSag2Retriever(index, queryExpander: null).RetrieveMultiHopAsync("plasma lance");

        Assert.That(result.AssociativeTerms, Does.Contain("Repair"));
        Assert.That(result.AssociativeTerms, Does.Not.Contain("charge (Milira_Charge)"));
    }

    [Test]
    public void ModEvidenceStillLinksToOtherModEntries()
    {
        var index = new WikiBm25Index(ModKnowledgeBuilder.Build(
        [
            new(Milira, "ThingDef", "Milira_Suit", "seraph suit", "Commands a milian knight."),
            new(Milira, "ThingDef", "Milira_Knight", "milian knight", "A walking weapon.")
        ], []));

        Assert.That(index.ExtractAssociativeTerms(index.SearchBlocks("seraph suit", 1), "seraph suit"), Does.Contain("milian knight (Milira_Knight)"));
    }

    [Test]
    public void RelationsFollowTheDescriptionAndLongListsAreCapped()
    {
        WikiDocument doc = ModKnowledgeBuilder.Build(
        [
            new(Milira, "ResearchProjectDef", "Milira_Tech", "tech", "Opens the forge.", Relations:
            [
                new("Requires research", []),
                new("Unlocks", [.. Enumerable.Range(1, 14).Select(i => "thing" + i.ToString(CultureInfo.InvariantCulture))])
            ])
        ], []).Single();

        Assert.That(doc.Overview, Is.EqualTo("Opens the forge.\nUnlocks: thing1, thing2, thing3, thing4, thing5, thing6, thing7, thing8, thing9, thing10, thing11, thing12 and 2 more"));
    }

    [Test]
    public async Task SearchFollowsRelationsFromAnItemToItsBenchAndResearch()
    {
        ModRelation[] relations = [new("Requires research", ["日晷科技 (Milira_Sundial)"]), new("Made at", ["天火熔炉 (Milira_Furnace)"])];
        ModDefText[] defs =
        [
            new(Milira, "ThingDef", "Milira_Lance", "辉光骑枪", "近战武器。", Relations: relations),
            new(Milira, "ResearchProjectDef", "Milira_Sundial", "日晷科技", "收集阳光。"),
            new(Milira, "ThingDef", "Milira_Furnace", "天火熔炉", "冶炼合金。")
        ];

        Assert.That(await LinkedTerms(defs), Is.SupersetOf((string[])["日晷科技 (Milira_Sundial)", "天火熔炉 (Milira_Furnace)"]));
        Assert.That(await LinkedTerms([.. defs.Select(d => d with { Relations = null })]), Has.None.Contains("(Milira_"));

        static async Task<IReadOnlyList<string>> LinkedTerms(ModDefText[] defs)
        {
            var retriever = new WikiSag2Retriever(new WikiBm25Index(ModKnowledgeBuilder.Build(defs, [])), queryExpander: null);
            return (await retriever.RetrieveMultiHopAsync("辉光骑枪", topK: 1)).AssociativeTerms;
        }
    }

    [Test]
    public void CategoryMakesADefSearchableByWhatItIs()
    {
        var index = new WikiBm25Index(ModKnowledgeBuilder.Build(
        [
            new(Milira, "ThingDef", "Milira_Suit", "daedalus suit", "Senses every Milian.", Category: "equipment, apparel"),
            new(Milira, "ThingDef", "Milira_Pod", "daedalus pod", "Senses every Milian.", Category: "building")
        ], []));

        Assert.That(index.Search("equipment", 5).Select(h => h.Document.Title), Is.EqualTo((string[])["daedalus suit (Milira_Suit)"]));
    }

    [Test]
    public void DefsSharingADefNameAcrossTypesAreAllReadable()
    {
        using WikiKnowledgeStore store = Store(() => "en", () => ModKnowledgeBuilder.Build(
        [
            new(Milira, "AbilityDef", "Milira_Harmonic", "harmonic", "Casts a field."),
            new(Milira, "HediffDef", "Milira_Harmonic", "harmonic", "Shares senses.")
        ], []));
        var tools = new WikiKnowledgeTools(store);

        Assert.That(tools.WikiRead("Milira_Harmonic"), Does.Contain("Did you mean").And.Contain("AbilityDef").And.Contain("HediffDef"));
        Assert.That(tools.WikiRead("harmonic (Milira_Harmonic, AbilityDef)"), Does.Contain("Casts a field."));
        Assert.That(tools.WikiRead("harmonic (Milira_Harmonic, HediffDef)"), Does.Contain("Shares senses."));
    }
}
