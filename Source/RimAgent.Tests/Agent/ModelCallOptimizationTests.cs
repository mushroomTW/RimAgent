using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;
using RimLLM;

namespace RimAgent.Tests;

/// <summary>模型呼叫優化：分類器句內快取、即時查詢、分任務 reasoning、自主與玩家共用同一模型、技能按需讀取。</summary>
[TestFixture]
public class ModelCallOptimizationTests
{
    private FakeGameWorld _world;
    private ScriptedChatClient _client;
    private ToolPermissions _permissions;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
        _client = new ScriptedChatClient();
        _permissions = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Work);
    }

    [Test]
    public async Task SameQuestionTwiceCallsClassifierModelOnce()
    {
        var classifierClient = new ScriptedChatClient().Reply("{\"risk\":\"low\",\"authorized\":true}");
        var classifier = new RiskClassifier(classifierClient, systemPrompt: () => "prompt");
        var question = new RiskQuestion
        {
            Instruction = "set Ali's doctor to 1",
            ToolName = "set_work_priorities",
            Arguments = "assignments=Ali:doctor=1",
            Preview = "would set Ali's doctor priority 3 -> 1."
        };

        RiskVerdict first = await classifier.ClassifyAsync(question, CancellationToken.None);
        RiskVerdict second = await classifier.ClassifyAsync(question, CancellationToken.None);

        Assert.That(first.Failed, Is.False);
        Assert.That(first.NeedsConfirmation, Is.False);
        Assert.That(second.Failed, Is.False);
        Assert.That(second.NeedsConfirmation, Is.False);
        Assert.That(classifierClient.CallCount, Is.EqualTo(1), "同樣的問題只燒一次模型");
    }

    [Test]
    public async Task FailedVerdictsAreNotCached()
    {
        var classifierClient = new ScriptedChatClient()
            .Throw(new TimeoutException("down"))
            .Reply("{\"risk\":\"low\",\"authorized\":true}");
        var classifier = new RiskClassifier(classifierClient, systemPrompt: () => "prompt");
        var question = new RiskQuestion { Instruction = "x", ToolName = "t", Arguments = "a", Preview = "p" };

        RiskVerdict first = await classifier.ClassifyAsync(question, CancellationToken.None);
        RiskVerdict second = await classifier.ClassifyAsync(question, CancellationToken.None);

        Assert.That(first.Failed, Is.True);
        Assert.That(second.Failed, Is.False);
        Assert.That(classifierClient.CallCount, Is.EqualTo(2), "失敗不進快取，下一次重問模型");
    }

    [Test]
    public async Task RetriedCommandInOneInstructionClassifiesOnce()
    {
        _world.Traders.Add(new TraderInfo
        {
            Kind = TraderInfo.OrbitalKind, Id = "PassingShip_1", Name = "Starweaver", Faction = "Outlanders", Silver = 1200,
            Goods = [new TradeGoodsInfo { DefName = "ComponentSpacer", Label = "spacer component", Count = 8, MarketValue = 55 }]
        });
        _world.Resources = new ResourceSnapshot { Items = [new ResourceInfo { DefName = "Silver", Label = "silver", Count = 500 }] };
        _permissions.Set(ToolCategory.Trade, value: true);
        var agentClient = new ScriptedChatClient();
        var classifierClient = new ScriptedChatClient();
        agentClient.CallTool("execute_trade", new { trader = "PassingShip_1", buys = "spacer component x1", sells = "", negotiator = "Ali" })
                   .CallTool("execute_trade", new { trader = "PassingShip_1", buys = "spacer component x1", sells = "", negotiator = "Ali" })
                   .Reply("Done.");
        classifierClient.Reply("{\"risk\": \"low\", \"reason\": \"safe\"}");
        var session = new ColonyAgentSession(agentClient, _world, () => _permissions, 8,
            () => AgentMode.Auto, instructions: null, mcp: null, classifierClient, classifierPrompt: () => "prompt");

        await session.SendAsync("buy spacer components");

        Assert.That(classifierClient.CallCount, Is.EqualTo(1), "同一句重試相同命令不重問分類器");
        Assert.That(_world.Calls.Count, Is.EqualTo(2), "命令本身照樣執行兩次");
    }

    [Test]
    public async Task ClassifierCacheDoesNotCrossInstructions()
    {
        _world.Things.Add(FakeGameWorld.MakeThing(501, "Plant_Grass", "grass", ThingKind.Plant, 30, 10));
        _permissions.Set(ToolCategory.Build, value: true);
        var agentClient = new ScriptedChatClient();
        var classifierClient = new ScriptedChatClient();
        agentClient.CallTool("designate_area", new { kind = "cut_plants", useSelection = false, x1 = 30, z1 = 10, x2 = 35, z2 = 15, filter = "" }).Reply("one")
                   .CallTool("designate_area", new { kind = "cut_plants", useSelection = false, x1 = 30, z1 = 10, x2 = 35, z2 = 15, filter = "" }).Reply("two");
        classifierClient.Reply("{\"risk\": \"low\"}")
                        .Reply("{\"risk\": \"low\"}");
        var session = new ColonyAgentSession(agentClient, _world, () => _permissions, 8,
            () => AgentMode.Auto, instructions: null, mcp: null, classifierClient, classifierPrompt: () => "prompt");

        await session.SendAsync("cut plants");
        await session.SendAsync("cut plants");

        Assert.That(classifierClient.CallCount, Is.EqualTo(2), "換一句指令就重問");
    }

    [Test]
    public async Task RepeatedQueryReadsWorldTwiceAndLogsBoth()
    {
        _client.CallTool("list_colonists", new { })
               .CallTool("list_colonists", new { }).Do(() => _world.Colonists[0].Name = "Changed by player")
               .Reply("there they are.");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);

        await session.SendAsync("who is here? who is here?");

        Assert.That(_world.ColonistQueryCount, Is.EqualTo(2), "重複查詢仍讀取即時世界");
        // CA1859：使用 List<T> 而非 IReadOnlyList<T>。
        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools.Count, Is.EqualTo(2), "行動紀錄照記兩次");
        Assert.That(tools[0].Result, Does.Not.Contain("Changed by player"));
        Assert.That(tools[1].Result, Does.Contain("Changed by player"));
        Assert.That(tools.TrueForAll(t => !t.Failed), Is.True);
    }

    [Test]
    public async Task FailedQueryIsNotCached()
    {
        _client.CallTool("get_colonist_wellbeing", new { colonist = "Nobody" })
               .CallTool("get_colonist_wellbeing", new { colonist = "Nobody" })
               .CallTool("get_colonist_wellbeing", new { colonist = "Nobody" })
               .Reply("unknown.");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);

        await session.SendAsync("how is Nobody? how is Nobody?");

        // CA1859：使用 List<T> 而非 IReadOnlyList<T>。
        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools.TrueForAll(t => t.Failed), Is.True, "查詢失敗均有記錄");
        Assert.That(tools[1].Result, Does.Not.Contain("already failed"), "允許原樣重試一次");
        Assert.That(tools[2].Result, Does.Not.Contain("already failed"), "查詢失敗後世界仍可能自行變化");
    }

    [Test]
    public async Task IdenticalFailedCallIsBlockedEvenWithReorderedArguments()
    {
        _client.CallTool("set_schedule", new { colonists = "Nobody", startHour = 22, endHour = 6, assignment = "Sleep" })
               .CallTool("set_schedule", new { endHour = 6, colonists = "Nobody", assignment = "Sleep", startHour = 22 })
               .CallTool("set_schedule", new { assignment = "Sleep", endHour = 6, colonists = "Nobody", startHour = 22 })
               .Reply("gave up.");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => AgentMode.Execute);

        await session.SendAsync("let Nobody sleep at night");

        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools[0].Failed, Is.True);
        Assert.That(tools[1].Result, Does.Not.Contain("already failed"), "換了參數順序的第一次重試照常執行");
        Assert.That(tools[2].Result, Does.StartWith(ToolText.ErrorPrefix).And.Contain("already failed").And.Contain("Previous result"));
        Assert.That(tools[2].BudgetConsumed, Is.False, "擋下的重送不扣自主額度");
    }

    [Test]
    public async Task FullAccessBlocksRepeatedIdenticalFailedCalls()
    {
        _client.CallTool("set_schedule", new { colonists = "Nobody", startHour = 22, endHour = 6, assignment = "Sleep" })
               .CallTool("set_schedule", new { colonists = "Nobody", startHour = 22, endHour = 6, assignment = "Sleep" })
               .CallTool("set_schedule", new { colonists = "Nobody", startHour = 22, endHour = 6, assignment = "Sleep" })
               .Reply("done");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => AgentMode.Autonomous);

        await session.SendAsync("let Nobody sleep");

        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools, Has.Count.EqualTo(3));
        Assert.That(tools[1].Result, Does.Not.Contain("already failed"), "允許原樣重試一次");
        Assert.That(tools[2].Result, Does.StartWith(ToolText.ErrorPrefix).And.Contain("already failed"), "完全自主模式同樣阻擋第 3 次同參數連錯");
    }

    [Test]
    public async Task FailedCallMayRunAgainAfterASuccessfulCommand()
    {
        _client.CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" })
               .CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" })
               .CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" })
               .CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" })
               .Reply("done.");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => AgentMode.Autonomous);

        await session.SendAsync("set doctors");

        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools[2].Failed, Is.False);
        Assert.That(tools[3].Result, Does.Not.Contain("already failed"), "世界改過之後失敗紀錄作廢，照常重跑");
    }

    [Test]
    public async Task FailedCallGuardDoesNotCrossInstructions()
    {
        _client.CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" })
               .CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" }).Reply("one")
               .CallTool("set_work_priorities", new { assignments = "Nobody:doctor=1" }).Reply("two");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => AgentMode.Autonomous);

        await session.SendAsync("first");
        await session.SendAsync("second");

        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools[2].Result, Does.Not.Contain("already failed"), "上一句失敗兩次，新的一句照常執行");
    }

    [Test]
    public async Task BatchedQueriesShareOneFollowUpRoundTrip()
    {
        _client.CallTools(("list_colonists", new { }), ("get_colony_overview", new { }))
               .Reply("overview done.");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);

        string reply = await session.SendAsync("status report");

        Assert.That(reply, Is.EqualTo("overview done."));
        Assert.That(session.Transcript.Snapshot().Count(e => e.Kind == TranscriptKind.Tool), Is.EqualTo(2));
        Assert.That(_client.CallCount, Is.EqualTo(2), "一批查詢只要一次跟進呼叫");
    }

    [Test]
    public void ReasoningOverrideAppliesToOneRunOnly()
    {
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8);
        session.Reasoning = ReasoningLevel.High;

        RimLLMChatOptions overridden = session.CreateRunOptions(ReasoningLevel.Low);
        RimLLMChatOptions preset = session.CreateRunOptions();

        Assert.That(overridden.Reasoning?.Effort, Is.EqualTo(ReasoningEffort.Low));
        Assert.That(preset.Reasoning?.Effort, Is.EqualTo(ReasoningEffort.High));
        Assert.That(session.Reasoning, Is.EqualTo(ReasoningLevel.High), "覆寫只影響當次，不改會話設定");
    }

    [Test]
    public void SkillIndexListsNamesWithoutBodies()
    {
        var skills = new AgentSkillCatalog([new AgentInlineSkill("raid-defense", "fight", "Draft everyone and hold the line.")]);

        string text = AgentPromptComposer.ComposeWithSkillIndex("CORE", playerNotes: null, conduct: null, skills.Index);

        Assert.That(text, Does.Contain("raid-defense").And.Contain("fight").And.Contain("load_skill"));
        Assert.That(text, Does.Not.Contain("Draft everyone"));
    }

    [Test]
    public void RegistryOffersLoadSkillOnlyWhenSkillsProvided()
    {
        var withSkills = new AgentToolRegistry(new FakeGameWorld(), new AgentTranscript(), undo: null, gate: null,
            skills: () => new AgentSkillCatalog([new AgentInlineSkill("s", "d", "b")]));
        var withoutSkills = new AgentToolRegistry(new FakeGameWorld(), new AgentTranscript());

        Assert.That(withSkills.Descriptors.Any(d => d.Name == "load_skill"), Is.True);
        Assert.That(withSkills.Descriptors.Any(d => d.Name == "read_skill_resource"), Is.True);
        Assert.That(withoutSkills.Descriptors.Any(d => d.Name == "load_skill"), Is.False);
        Assert.That(withoutSkills.Descriptors.Any(d => d.Name == "read_skill_resource"), Is.False);
    }

    /// <summary>AF 的 load_skill 名稱比對分大小寫、找不到也不列可用名稱；轉接層要補上這兩件事。</summary>
    [Test]
    public async Task LoadSkillReturnsBodyIgnoringCaseAndRejectsUnknown()
    {
        var skills = new AgentSkillCatalog([new AgentInlineSkill("raid-defense", "fight", "Draft everyone.")]);
        _client.CallTool("load_skill", new { skillName = "Raid-Defense" })
               .CallTool("load_skill", new { skillName = "nope" })
               .Reply("noted.");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8,
            skillsProvider: () => skills);

        await session.SendAsync("check skills");

        // CA1859：使用 List<T> 而非 IReadOnlyList<T>。
        List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools[0].Result, Does.Contain("Draft everyone."));
        Assert.That(tools[0].Failed, Is.False);
        Assert.That(tools[1].Failed, Is.True);
        Assert.That(tools[1].Result, Does.Contain("raid-defense"));
    }

    [Test]
    public async Task ReadSkillResourceNormalizesCaseAndSlashesAndListsAvailableOnMiss()
    {
        string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RimAgentSkillRes_" + Guid.NewGuid().ToString("N"));
        try
        {
            string dir = System.IO.Path.Combine(tempRoot, "rimworld-mechanics", "references");
            System.IO.Directory.CreateDirectory(dir);
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(tempRoot, "rimworld-mechanics", "SKILL.md"),
                "---\nname: rimworld-mechanics\ndescription: Formulas.\n---\nSee references/raid-points.md.");
            await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(dir, "raid-points.md"), "Cap is 10000.");

            AgentSkillCatalog skills = AgentSkillCatalog.Load(tempRoot);
            _client.CallTool("read_skill_resource", new { skillName = "RimWorld-Mechanics", resourceName = @".\references\RAID-POINTS.md" })
                   .CallTool("read_skill_resource", new { skillName = "rimworld-mechanics", resourceName = "references/missing.md" })
                   .Reply("got it.");
            var session = new ColonyAgentSession(_client, _world, () => _permissions, 8,
                skillsProvider: () => skills);

            await session.SendAsync("check raid cap");

            List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
            Assert.That(tools[0].Failed, Is.False, tools[0].Result);
            Assert.That(tools[0].Result, Does.Contain("Cap is 10000."));
            Assert.That(tools[1].Failed, Is.True);
            Assert.That(tools[1].Result, Does.Contain("references/raid-points.md"));
        }
        finally
        {
            if (System.IO.Directory.Exists(tempRoot)) System.IO.Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>對話中途切模式，模型會照舊模式的經驗行事；下一句要說一次，之後不再重複，也不動系統提示詞。</summary>
    [Test]
    public async Task ModeChangeIsAnnouncedOnceOnTheNextInstruction()
    {
        AgentMode mode = AgentMode.Confirm;
        _client.Reply("a").Reply("b").Reply("c");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => mode);

        await session.SendAsync("one");
        mode = AgentMode.Auto;
        await session.SendAsync("two");
        await session.SendAsync("three");

        string LastUser(int call) => _client.ReceivedMessages[call].Last(m => m.Role == ChatRole.User).Text;
        Assert.That(LastUser(0), Does.Not.Contain("changed the mode"));
        Assert.That(LastUser(1), Does.Contain("from Confirm to Auto").And.EndWith("two"));
        Assert.That(LastUser(2), Does.Not.Contain("changed the mode"));
        Assert.That(_client.ReceivedOptions[1].Instructions, Does.Not.Contain("changed the mode"));
    }

    [Test]
    public async Task ModeChangeNoticeSurvivesAFailedRequest()
    {
        AgentMode mode = AgentMode.Confirm;
        _client.Reply("a").Throw(new InvalidOperationException("boom")).Reply("c");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => mode);

        await session.SendAsync("one");
        mode = AgentMode.Auto;
        await session.SendAsync("two");
        await session.SendAsync("three");

        string LastUser(int call) => _client.ReceivedMessages[call].Last(m => m.Role == ChatRole.User).Text;
        Assert.That(LastUser(2), Does.Contain("from Confirm to Auto").And.EndWith("three"), "失敗那句模型沒看到通知，下一句要再附");
    }

    [Test]
    public async Task ClearedConversationIsNotToldAboutAnEarlierMode()
    {
        AgentMode mode = AgentMode.Confirm;
        _client.Reply("a").Reply("b");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8, () => mode);

        await session.SendAsync("one");
        session.Clear();
        mode = AgentMode.Auto;
        await session.SendAsync("two");

        Assert.That(_client.ReceivedMessages[1].Last(m => m.Role == ChatRole.User).Text, Does.Not.Contain("changed the mode"));
    }

    [Test]
    public void EmptySkillListStillOffersLoadSkill()
    {
        var registry = new AgentToolRegistry(new FakeGameWorld(), new AgentTranscript(), undo: null, gate: null,
            skills: () => AgentSkillCatalog.Empty);

        Assert.That(registry.Descriptors.Any(d => d.Name == "load_skill"), Is.True,
            "正式環境永遠帶技能提供者，工具數恆為 60（含零技能時）");
    }

    [Test]
    public async Task QueryCacheInvalidatedAfterCommand()
    {
        _client.CallTool("list_colonists", new { })
               .CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" })
               .CallTool("list_colonists", new { })
               .Reply("done.");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8,
            () => AgentMode.Autonomous);

        await session.SendAsync("report then set then report");

        Assert.That(_world.ColonistQueryCount, Is.EqualTo(3),
            "兩次查詢各碰一次世界，加上命令解析的一次");
        Assert.That(session.Transcript.Snapshot()
            .Count(e => e.Kind == TranscriptKind.Tool && e.ToolName == "list_colonists"), Is.EqualTo(2));
    }

    /// <summary>自主任務不另選模型：與玩家指令走同一個 Agent 模型。</summary>
    [Test]
    public async Task AutonomousRunUsesAgentModelLikePlayerRun()
    {
        _client.Reply("巡檢完成。").Reply("巡檢完成。");
        var session = new ColonyAgentSession(_client, _world, () => _permissions, 8)
        {
            PreferredModel = "flagship:model"
        };

        await session.SendAsync("例行巡檢");
        await session.SendAsync("例行巡檢", autonomous: true);

        Assert.That(_client.ReceivedOptions, Has.Count.EqualTo(2));
        Assert.That(_client.ReceivedOptions[0].ModelId, Is.EqualTo("flagship:model"));
        Assert.That(_client.ReceivedOptions[1].ModelId, Is.EqualTo("flagship:model"),
            "自主旗標不換模型");
    }
}
