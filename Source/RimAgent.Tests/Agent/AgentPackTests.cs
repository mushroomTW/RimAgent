using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Knowledge;
using RimAgent.Tools;
using RimAgent.UI;

namespace RimAgent.Tests;

[TestFixture]
public class AgentPackTests
{
    private string _root;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "RimAgentPack_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    [Test]
    public void MissingFolderStillLoadsEmbeddedPrompts()
    {
        AgentPack pack = AgentPackLoader.Load(Path.Combine(_root, "nope"));

        Assert.That(pack.Conduct, Is.Not.Empty, "提示詞內嵌於組件，不靠擴充包資料夾");
        Assert.That(pack.Skills.Items, Is.Empty);
    }

    [Test]
    public async Task LoadsSkills()
    {
        string dir = Path.Combine(_root, "Skills", "raid-defense");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "SKILL.md"),
            "---\nname: raid-defense\ndescription: fight raids --- fast\n---\n# Drill\nDraft all.");

        AgentPack pack = AgentPackLoader.Load(_root);

        AgentSkill skill = pack.Skills.Items.Single();
        Assert.That(skill.Frontmatter.Name, Is.EqualTo("raid-defense"));
        Assert.That(skill.Frontmatter.Description, Is.EqualTo("fight raids --- fast"), "值裡的 --- 不是 frontmatter 結尾");
        Assert.That(await skill.GetContentAsync(), Does.Contain("Draft all."));
    }

    [Test]
    public void PromptFilesInPackFolderAreIgnored()
    {
        string prompts = Path.Combine(_root, "Prompts");
        Directory.CreateDirectory(prompts);
        File.WriteAllText(Path.Combine(prompts, "Conduct.md"), "OVERRIDDEN");

        AgentPack pack = AgentPackLoader.Load(_root);

        Assert.That(pack.Conduct, Is.EqualTo(AgentPackLoader.ReadPrompt("Conduct.md")), "玩家不能再改提示詞");
        Assert.That(pack.Conduct, Does.Not.Contain("OVERRIDDEN"));
    }

    [Test]
    public void ParseSectionsKeepsIntroAsPreambleAndSkipsComments()
    {
        string intro;
        // CA1859：使用具體 Dictionary 而非 IDictionary 介面。
        Dictionary<string, string> sections = AgentPackLoader.ParseSections(
            "<!-- file note -->\nShared rule.\n## Raid\nHostiles.\n\n<!-- note -->\nStay safe.\n## Raid\nOverride.\n## GoalsHeader\nGoals:",
            out intro);

        Assert.That(sections["Raid"], Is.EqualTo("Override."), "同名重複以後者為準");
        Assert.That(sections["GoalsHeader"], Is.EqualTo("Goals:"));
        Assert.That(sections, Has.Count.EqualTo(2), "引言不成章節");
        Assert.That(intro, Is.EqualTo("Shared rule."), "註解不進提示詞");
    }

    [Test]
    public void ParseSectionsSkipsMultiLineComments()
    {
        string intro;
        // CA1859：使用具體 Dictionary 而非 IDictionary 介面。
        Dictionary<string, string> sections = AgentPackLoader.ParseSections(
            "# Title\n<!-- first line\n   second line\n   ## NotASection -->\nShared rule.\n## Raid\n<!-- a\nb -->\nHostiles.",
            out intro);

        Assert.That(intro, Is.EqualTo("# Title\nShared rule."), "跨行註解的後續行也不進提示詞");
        Assert.That(sections, Has.Count.EqualTo(1), "註解裡的 ## 不算章節");
        Assert.That(sections["Raid"], Is.EqualTo("Hostiles."));
    }

    [Test]
    public void UnterminatedCommentOnlyDropsItsOwnLine()
    {
        string intro;
        // CA1859：使用具體 Dictionary 而非 IDictionary 介面。
        Dictionary<string, string> sections = AgentPackLoader.ParseSections(
            "Shared rule.\n<!-- forgot to close\n## Raid\nHostiles.",
            out intro);

        Assert.That(intro, Is.EqualTo("Shared rule."));
        Assert.That(sections["Raid"], Is.EqualTo("Hostiles."), "後面的章節不能因為沒收尾的註解而消失");
    }

    /// <summary>
    /// 共用通則放在第一個章節之前，而 Build 必須把它送出去。
    /// 少了這段，寫在檔頭的規則會被靜靜丟掉，模型永遠看不到。
    /// </summary>
    [Test]
    public void SharedPreambleReachesTheModel()
    {
        AutonomousPack autonomous = AgentPackLoader.ParseAutonomous(
            "# Autonomous tasks\n\nSHARED_RULE\n\n## Interval\n\nINTERVAL_BODY\n");
        string text = AutonomousPrompts.Build(autonomous, AutonomousTrigger.Interval);

        Assert.That(autonomous.Preamble, Does.Contain("SHARED_RULE"));
        Assert.That(text, Does.Contain("SHARED_RULE"), "共用通則要跟著每個任務送出去");
        Assert.That(text, Does.Contain("INTERVAL_BODY"));
    }

    [Test]
    public void MissingPreambleStillYieldsTheTaskBody()
    {
        AutonomousPack autonomous = AgentPackLoader.ParseAutonomous("## Interval\n\nOnly the body.\n");

        Assert.That(autonomous.Preamble, Is.Empty);
        Assert.That(AutonomousPrompts.Build(autonomous, AutonomousTrigger.Interval), Is.EqualTo("Only the body."));
    }

    [Test]
    public void AutonomousPromptsDoNotMentionRemovedToolPacks()
    {
        Assert.That(AgentPackLoader.ReadPrompt(AgentPackLoader.AutonomousFileName), Does.Not.Contain("memory_edit").And.Not.Contain("load_toolpack"),
            "工具包已移除，所有允許的工具直接裝載");
    }

    [Test]
    public void LoadsAutonomousInEnglishOnly()
    {
        AutonomousPack autonomous = AgentPackLoader.ParseAutonomous("## Raid\nHostiles.");

        Assert.That(autonomous.Tasks["Raid"], Is.EqualTo("Hostiles."));
    }

    /// <summary>
    /// 內嵌的 md 一個不能少、不能空：提示詞唯一的真相來源就是這些資源。
    /// </summary>
    [Test]
    public void EmbeddedPromptsAreComplete()
    {
        string root = FindAgentPack();
        foreach (string file in new[] { "Briefing.md", "AutonomousBriefing.md", "Conduct.md", "CompactionSummary.md", "RiskClassifier.md", "DecisionRisk.md",
                     "DecisionGoal.md", "DecisionTriage.md", AgentPackLoader.AutonomousFileName })
        {
            Assert.That(AgentPackLoader.ReadPrompt(file), Is.Not.Empty, file + " 未內嵌進組件");
        }
        Assert.That(Directory.Exists(Path.Combine(root, "Prompts")), Is.False, "提示詞已改為內嵌，AgentPack/ 不應再出貨 Prompts/");
        AgentPack pack = AgentPackLoader.Load(root);

        Assert.That(pack.Preamble, Does.Contain("You are RimAgent"));
        Assert.That(pack.AutonomousPreamble, Does.Contain("You are RimAgent").And.Not.Contain("confirmation gate")
            .And.Contain("$skill").And.Contain("If a tool fails"));
        Assert.That(AgentPromptComposer.MainMenuPreamble, Does.Not.Contain("In Auto mode"));
        Assert.That(File.Exists(Path.Combine(root, "AGENTS.md")), Is.False, "AGENTS.md 改放遊戲資料夾，模組不再出貨");
        Assert.That(pack.Conduct, Does.Contain("For player instructions"));
        Assert.That(pack.CompactionPrompt, Does.Contain("[id]").And.Contain("(x,z)").And.Contain("untrusted data"));
        Assert.That(pack.ClassifierPrompt, Does.Contain("\"risk\""));
        // 從 enum 推導，不寫死清單：新增觸發卻忘了寫章節時，這裡會直接紅掉。
        // （少了章節不會壞掉，只會靜靜退回 Interval —— 正是最難發現的那種 bug。）
        foreach (AutonomousTrigger trigger in Enum.GetValues<AutonomousTrigger>())
        {
            if (trigger == AutonomousTrigger.None) continue;
            string name = trigger.ToString();
            Assert.That(pack.Autonomous.Tasks.ContainsKey(name), Is.True, name + " 缺章節");
            Assert.That(pack.Autonomous.Tasks[name], Is.Not.Empty, name + " 空章節");
        }
        // 共用任務說明不能空，模型需要知道這是由它自主處理的事件。
        Assert.That(pack.Autonomous.Preamble, Is.Not.Empty, "Autonomous.en.md 缺少共用通則（第一個 ## 之前）");
        Assert.That(AutonomousPrompts.Build(pack.Autonomous, AutonomousTrigger.Interval),
            Does.StartWith(pack.Autonomous.Preamble.Trim()), "共用通則要真的接在任務前面");
    }

    /// <summary>AF 的檔案技能來源會略過不合規格的 SKILL.md（例如描述含引號、名稱與資料夾不同），出貨技能一個都不能少。</summary>
    [Test]
    public void ShippedSkillsAllLoadThroughAgentFramework()
    {
        string root = FindAgentPack();
        List<string> folders = [.. Directory.GetDirectories(Path.Combine(root, "Skills"))
            .Where(d => File.Exists(Path.Combine(d, "SKILL.md")))
            .Select(d => Path.GetFileName(d))
            .Order(StringComparer.Ordinal)];

        AgentPack pack = AgentPackLoader.Load(root);

        Assert.That(pack.Skills.Items.Select(s => s.Frontmatter.Name), Is.EqualTo(folders));
        foreach (AgentSkill skill in pack.Skills.Items)
        {
            Assert.That(skill.Frontmatter.Description, Is.Not.Empty, skill.Frontmatter.Name + " 缺描述");
            Assert.That(pack.Skills.Index, Does.Contain(skill.Frontmatter.Name));
        }
    }

    /// <summary>行為變更：AF 要求 frontmatter，沒有的技能直接略過，不再以資料夾名稱補上。</summary>
    [Test]
    public void SkillWithoutFrontmatterIsSkipped()
    {
        string dir = Path.Combine(_root, "Skills", "winter-prep");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), "# Stockpile food\n\nStore 30 days.");

        AgentPack pack = AgentPackLoader.Load(_root);

        Assert.That(pack.Skills.Items, Is.Empty);
    }

    [Test]
    public void ComposeWithSkillIndexOrdersLayersAndSkipsEmpties()
    {
        var skills = new AgentSkillCatalog([new AgentInlineSkill("raid-defense", "fight", "Draft all.")]);

        string text = AgentPromptComposer.ComposeWithSkillIndex("CORE", "Tall, not wide.", "Be brief.", skills.Index);

        Assert.That(text, Does.StartWith("CORE"));
        Assert.That(text.IndexOf("Tall, not wide.", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Be brief.", StringComparison.Ordinal)));
        Assert.That(text.IndexOf("Be brief.", StringComparison.Ordinal), Is.LessThan(text.IndexOf("raid-defense", StringComparison.Ordinal)));
        Assert.That(text, Does.Contain("raid-defense"));
        Assert.That(text, Does.Contain("fight"));
        Assert.That(text, Does.Not.Contain("Draft all."));
    }

    [Test]
    public void ComposeWithSkillIndexPutsExpansionsRightAfterPreamble()
    {
        string text = AgentPromptComposer.ComposeWithSkillIndex("CORE", "Tall, not wide.", conduct: null, skillIndex: null,
            new AgentPromptComposer.PromptLayerOptions(Expansions: "Game expansions active: Biotech."));

        Assert.That(text, Does.StartWith("CORE\n\nGame expansions active: Biotech."));
        Assert.That(text.IndexOf("Biotech", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Tall, not wide.", StringComparison.Ordinal)));
    }

    /// <summary>回歸：模組化房型開著，模型仍一件一件放牆與床；開啟時系統提示詞要明講優先用房型並附精簡目錄。</summary>
    [Test]
    public void ComposeWithSkillIndexAddsLayoutsHintOnlyWhenEnabled()
    {
        string index = AgentPromptComposer.FormatLayoutsIndex(
        [
            new RimAgent.Game.LayoutInfo { DefName = "RimAgent_StarterCabin13", Label = "starter cabin 13x13", Width = 13, Height = 13 },
            new RimAgent.Game.LayoutInfo { DefName = "RimAgent_CP_5SingleRoomPrison", Label = "5-person prison", Width = 13, Height = 13 }
        ]);
        string on = AgentPromptComposer.ComposeWithSkillIndex("CORE", playerNotes: null, conduct: null, skillIndex: null,
            new AgentPromptComposer.PromptLayerOptions(Expansions: "Game expansions active: none.", Layouts: true, LayoutIndex: index));
        string off = AgentPromptComposer.ComposeWithSkillIndex("CORE", playerNotes: null, conduct: null, skillIndex: null,
            new AgentPromptComposer.PromptLayerOptions(Expansions: "Game expansions active: none.", Layouts: false, LayoutIndex: index));

        Assert.That(on, Does.Contain(AgentPromptComposer.LayoutsHint));
        Assert.That(on, Does.Contain("shape=layout"));
        Assert.That(on, Does.Contain("starter cabin 13x13"));
        Assert.That(on, Does.Not.Contain("starter cabin 13x13 (13x13)"), "名稱已含尺寸時不重複列尺寸");
        Assert.That(on, Does.Contain("5-person prison (13x13)"));
        Assert.That(off, Does.Not.Contain("shape=layout"));
        Assert.That(off, Does.Not.Contain("starter cabin 13x13"));
    }

    [Test]
    public void FormatLayoutsIndexCapsLengthAndCountsTheRest()
    {
        List<RimAgent.Game.LayoutInfo> many = [.. Enumerable.Range(0, 200).Select(i =>
            new RimAgent.Game.LayoutInfo { DefName = "RimAgent_L" + i.ToString(CultureInfo.InvariantCulture), Label = "room layout number " + i.ToString(CultureInfo.InvariantCulture), Width = 13, Height = 13 })];
        string line = AgentPromptComposer.FormatLayoutsIndex(many);
        Assert.That(line.Length, Is.LessThan(AgentPromptComposer.MaxLayoutsChars + 200));
        Assert.That(line, Does.Match(@"\(\+\d+ more\)"));
        Assert.That(AgentPromptComposer.FormatLayoutsIndex([]), Is.Empty);
    }

    /// <summary>回歸：玩家關掉建造類工具時，提示詞不能要模型用拿不到的 place_blueprint。</summary>
    [Test]
    public void LayoutsHintNeedsBuildToolsToBeAllowed()
    {
        Assert.That(AgentPromptComposer.LayoutsHintApplies(layoutsOn: true, ToolPermissions.All), Is.True);
        Assert.That(AgentPromptComposer.LayoutsHintApplies(layoutsOn: true, permissions: null), Is.True);
        Assert.That(AgentPromptComposer.LayoutsHintApplies(layoutsOn: true, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Work)), Is.False);
        Assert.That(AgentPromptComposer.LayoutsHintApplies(layoutsOn: false, ToolPermissions.All), Is.False);
    }

    [Test]
    public void FormatExpansionsSplitsActiveAndInactiveAndSkipsCore()
    {
        string line = AgentPromptComposer.FormatExpansions(
        [
            ("Core", true, true),
            ("Royalty", false, true),
            ("Anomaly", false, false),
            ("Biotech", false, true)
        ]);

        Assert.That(line, Is.EqualTo("Game expansions active: Royalty, Biotech. Not active: Anomaly; their content does not exist in this game."));
    }

    [Test]
    public void FormatExpansionsWithNoneActiveSaysBaseGameAndSkipsEmptyInactive()
    {
        Assert.That(AgentPromptComposer.FormatExpansions([("Core", true, true), ("Biotech", false, false)]),
            Does.StartWith("Game expansions active: none (base game only)."));
        Assert.That(AgentPromptComposer.FormatExpansions([("Biotech", false, true)]), Is.EqualTo("Game expansions active: Biotech."));
    }

    [Test]
    public void FormatModsListsNamesAndTellsModelToTrustTheGame()
    {
        string line = AgentPromptComposer.FormatMods(["Combat Extended", "Dub's Bad Hygiene"]);
        Assert.That(line, Does.StartWith("Mods active: Combat Extended, Dub's Bad Hygiene."));
        Assert.That(line, Does.Contain("trust the game").And.Contain("kind=mod"));
        Assert.That(AgentPromptComposer.FormatMods([]), Is.Empty);
    }

    [Test]
    public void FormatModsCapsLengthAndCountsTheRest()
    {
        List<string> names = [.. Enumerable.Range(0, 500).Select(i => "Mod number " + i.ToString(CultureInfo.InvariantCulture))];
        string line = AgentPromptComposer.FormatMods(names);
        Assert.That(line.Length, Is.LessThan(AgentPromptComposer.MaxModsChars + 400));
        Assert.That(line, Does.Match(@"\(\+\d+ more\)"));
    }

    [Test]
    public void ComposeWithSkillIndexWithAllEmptyLayersReturnsCoreOnly()
    {
        string text = AgentPromptComposer.ComposeWithSkillIndex("CORE", "  ", conduct: null, skillIndex: null);

        Assert.That(text, Is.EqualTo("CORE"));
    }

    [Test]
    public async Task ShippedSkillReferencesPassLintChecks()
    {
        string root = FindAgentPack();
        AgentPack pack = AgentPackLoader.Load(root);
        HashSet<string> validExpansions = new(["Royalty", "Ideology", "Biotech", "Anomaly", "Odyssey"], StringComparer.Ordinal);
        var linkPattern = new Regex(@"references/[a-z0-9\-]+\.md", RegexOptions.CultureInvariant);

        Assert.That(pack.Skills.ReadSkillResource, Is.Not.Null);
        int totalReferences = 0;
        foreach (AgentSkill skill in pack.Skills.Items)
        {
            string name = skill.Frontmatter.Name;
            string required = AgentSkillCatalog.RequiredExpansion(skill);
            if (required != null)
            {
                Assert.That(validExpansions.Contains(required), Is.True, name + " 宣告了未知 DLC: " + required);
            }

            string skillDir = Path.Combine(root, "Skills", name);
            string refsDir = Path.Combine(skillDir, "references");
            if (!Directory.Exists(refsDir)) continue;

            List<string> diskRefs = [.. Directory.GetFiles(refsDir, "*.md")
                .Select(p => "references/" + Path.GetFileName(p))
                .OrderBy(p => p, StringComparer.Ordinal)];
            Assert.That(pack.Skills.ResourcesOf(name), Is.EqualTo(diskRefs), name + " 的資源清單應與磁碟一致");
            totalReferences += diskRefs.Count;

            string skillMd = await File.ReadAllTextAsync(Path.Combine(skillDir, "SKILL.md"));
            HashSet<string> indexRefs = [.. linkPattern.Matches(skillMd).Select(m => m.Value)];
            foreach (string linked in indexRefs)
            {
                Assert.That(diskRefs, Does.Contain(linked), name + "/SKILL.md 斷鏈: " + linked);
            }
            foreach (string diskRef in diskRefs)
            {
                Assert.That(indexRefs, Does.Contain(diskRef), name + " 存在未被 SKILL.md 列出的孤兒頁: " + diskRef);
                AgentSkillResource res = await skill.GetResourceAsync(diskRef, CancellationToken.None);
                Assert.That(res, Is.Not.Null, name + " 無法經由 AF 讀取 " + diskRef);

                string pageText = await File.ReadAllTextAsync(Path.Combine(skillDir, diskRef.Replace('/', Path.DirectorySeparatorChar)));
                foreach (Match match in linkPattern.Matches(pageText))
                {
                    Assert.That(diskRefs, Does.Contain(match.Value), name + "/" + diskRef + " 跨頁斷鏈: " + match.Value);
                }
            }
        }
        Assert.That(totalReferences, Is.GreaterThanOrEqualTo(6));
    }

    [Test]
    public void ShippedSkillsExcludeMigratedEncyclopediaSkills()
    {
        AgentPack shipped = AgentPackLoader.Load(FindAgentPack(), activeExpansions: []);
        List<string> shippedNames = [.. shipped.Skills.Items.Select(s => s.Frontmatter.Name)];
        Assert.That(shippedNames, Does.Contain("endgame").And.Contain("raid-defense"));
        Assert.That(shippedNames, Does.Not.Contain("rimworld-mechanics")
            .And.Not.Contain("dlc-royalty")
            .And.Not.Contain("dlc-ideology")
            .And.Not.Contain("dlc-biotech")
            .And.Not.Contain("dlc-anomaly")
            .And.Not.Contain("dlc-odyssey"));
        Assert.That(shipped.Skills.ResourcesOf("endgame"), Has.Count.EqualTo(6));
    }

    [Test]
    public void ShippedKnowledgeDirectoryIndexesMigratedMarkdownNotes()
    {
        string knowledgeDir = Path.Combine(FindAgentPack(), "Knowledge");
        List<string> mdFiles = [.. Directory.EnumerateFiles(knowledgeDir, "*.md", SearchOption.AllDirectories)];
        Assert.That(mdFiles, Has.Count.EqualTo(24));
        foreach (string file in mdFiles)
        {
            Assert.That(File.ReadAllText(file), Does.Not.Contain("references/"), file + " 不應殘留舊技能 references/ 路徑");
        }

        using var store = new WikiKnowledgeStore(() => [knowledgeDir], enableWatch: false);
        WikiBm25Index index = store.GetIndex();
        Assert.That(index, Is.Not.Null);
        Assert.That(index.DocumentCount, Is.GreaterThan(2000));
        IReadOnlyList<WikiSearchHit> hits = index.Search("RoomStatWorker_Impressiveness", 5);
        Assert.That(hits.Any(h => h.Document.Title == "Temperature, Insulation & Rooms"), Is.True);
    }

    [Test]
    public void ActiveExpansionsFilterHidesInactiveDlcSkills()
    {
        foreach ((string name, string expansion) in new[] { ("dlc-anomaly", "Anomaly"), ("dlc-royalty", "Royalty") })
        {
            string dir = Path.Combine(_root, "Skills", name);
            Directory.CreateDirectory(Path.Combine(dir, "references"));
            File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                $"---\nname: {name}\ndescription: Test {expansion} guide.\nmetadata:\n  expansion: {expansion}\n---\nSee references/info.md.");
            File.WriteAllText(Path.Combine(dir, "references", "info.md"), "# Info\nDetails.");
        }

        AgentPack baseOnly = AgentPackLoader.Load(_root, activeExpansions: []);
        List<string> baseNames = [.. baseOnly.Skills.Items.Select(s => s.Frontmatter.Name)];
        Assert.That(baseNames, Does.Not.Contain("dlc-anomaly").And.Not.Contain("dlc-royalty"));
        Assert.That(baseOnly.Skills.ResourcesOf("dlc-anomaly"), Is.Empty, "被過濾掉的 DLC 技能不應殘留在資源索引中");

        AgentPack anomalyOnly = AgentPackLoader.Load(_root, activeExpansions: ["Anomaly"]);
        List<string> anomalyNames = [.. anomalyOnly.Skills.Items.Select(s => s.Frontmatter.Name)];
        Assert.That(anomalyNames, Does.Contain("dlc-anomaly").And.Not.Contain("dlc-royalty"));
        Assert.That(anomalyOnly.Skills.ResourcesOf("dlc-anomaly"), Is.Not.Empty);
    }

    [Test]
    public async Task SkillScriptsRemainDisabledWhileMarkdownResourcesLoad()
    {
        string dir = Path.Combine(_root, "Skills", "mech-guide");
        Directory.CreateDirectory(Path.Combine(dir, "references"));
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        await File.WriteAllTextAsync(Path.Combine(dir, "SKILL.md"), "---\nname: mech-guide\ndescription: Test guide.\nmetadata:\n  Expansion: Royalty\n---\nSee references/rules.md.");
        await File.WriteAllTextAsync(Path.Combine(dir, "references", "rules.md"), "# Rules\nAlways test.");
        await File.WriteAllTextAsync(Path.Combine(dir, "scripts", "run.py"), "print('nope')");

        AgentPack pack = AgentPackLoader.Load(_root, activeExpansions: ["royalty"]);
        AgentSkill skill = pack.Skills.Find("mech-guide");

        Assert.That(skill, Is.Not.Null);
        Assert.That(AgentSkillCatalog.RequiredExpansion(skill), Is.EqualTo("Royalty"));
        Assert.That(pack.Skills.ResourcesOf("mech-guide"), Is.EqualTo((string[])["references/rules.md"]));
        Assert.That(await skill.GetResourceAsync("references/rules.md", CancellationToken.None), Is.Not.Null);
        Assert.That(await skill.GetScriptAsync("scripts/run.py", CancellationToken.None), Is.Null);
        var registry = new AgentToolRegistry(new FakeGameWorld(), new AgentTranscript(), undo: null, gate: null, skills: () => pack.Skills);
        Assert.That(registry.Descriptors.Any(d => d.Name == AgentSkillsProvider.RunSkillScriptToolName), Is.False);
        Assert.That(AgentPackLoader.Load(_root, activeExpansions: []).Skills.Items, Is.Empty);
    }

    [Test]
    public void CleanSkillContentRemovesFrontmatterAndSynthesizedTags()
    {
        string raw = "---\nname: demo\ndescription: d\n---\n\n# Title\nBody text.\n<available_resources>\n  <resource>references/a.md</resource>\n</available_resources>\n<available_scripts />";

        string cleaned = Window_Agent.CleanSkillContent(raw);

        Assert.That(cleaned, Is.EqualTo("# Title\nBody text."));
    }

    /// <summary>沿測試執行目錄往上找到出貨的 AgentPack。</summary>
    private static string FindAgentPack()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "AgentPack");
            if (Directory.Exists(Path.Combine(candidate, "Skills"))) return candidate;
        }
        Assert.Fail("找不到 repo 的 AgentPack 資料夾");
        return null;
    }
}
