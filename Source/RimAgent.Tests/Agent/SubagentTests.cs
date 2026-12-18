using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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

/// <summary>子代理委派（delegate_task）與模型槽（子代理、分類器、/compact 摘要）。</summary>
[TestFixture]
public partial class SubagentTests
{
    [System.Text.RegularExpressions.GeneratedRegex(@"\d+")]
    private static partial System.Text.RegularExpressions.Regex DigitsRegex { get; }

    private FakeGameWorld _world;

    private static readonly AgentSubagent Scout = new()
    {
        Name = "scout",
        Description = "look around",
        Categories = [ToolCategory.Observe, ToolCategory.Work],
        ReadOnly = true,
        Body = "SCOUT BODY"
    };

    /// <summary>delegate_task 只派非唯讀子代理；測委派流程時用同名但非唯讀的版本。</summary>
    private static readonly AgentSubagent DelegatedScout = new()
    {
        Name = "scout",
        Description = "look around",
        Categories = [ToolCategory.Observe, ToolCategory.Work],
        ReadOnly = false,
        Body = "SCOUT BODY"
    };

    private static readonly AgentSubagent Steward = new()
    {
        Name = "steward",
        Description = "assign work",
        Categories = [ToolCategory.Observe, ToolCategory.Work],
        ReadOnly = false,
        Reasoning = ReasoningLevel.High,
        Body = "STEWARD BODY"
    };

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
    }

    private ColonyAgentSession NewSession(IChatClient client, ToolPermissions permissions, AgentMode mode,
        IReadOnlyList<AgentSubagent> subagents, ModelRouting routing = null, IChatClient classifierClient = null)
    {
        return new ColonyAgentSession(client, _world, () => permissions, 8, () => mode,
            classifierClient: classifierClient, classifierPrompt: () => "prompt",
            subagentsProvider: () => subagents, routing: routing);
    }

    [Test]
    public void ParseSubagentReadsFrontmatter()
    {
        AgentSubagent parsed = AgentPackLoader.ParseSubagent("folder",
            "---\nname: Builder\ndescription: builds things\ncategories: Build, zone, Agents, Nonsense, 3\nread_only: true\nreasoning: low\n---\nBuild well.");

        Assert.That(parsed.Name, Is.EqualTo("builder"), "名稱轉小寫當鍵");
        Assert.That(parsed.Description, Is.EqualTo("builds things"));
        Assert.That(parsed.Categories, Is.EqualTo([ToolCategory.Build, ToolCategory.Zone]),
            "不分大小寫；Agents、寫錯的名稱與數字都剔除");
        Assert.That(parsed.ReadOnly, Is.True);
        Assert.That(parsed.Reasoning, Is.EqualTo(ReasoningLevel.Low));
        Assert.That(parsed.Body, Is.EqualTo("Build well."));
    }

    [Test]
    public void ParseSubagentWithoutFrontmatterDefaultsToObserve()
    {
        AgentSubagent parsed = AgentPackLoader.ParseSubagent("Helper", "# Helper\nDo the thing.");

        Assert.That(parsed.Name, Is.EqualTo("helper"), "沒有 frontmatter 用資料夾名");
        Assert.That(parsed.Categories, Is.EqualTo([ToolCategory.Observe]));
        Assert.That(parsed.ReadOnly, Is.False);
        Assert.That(parsed.Reasoning, Is.Null, "沒寫就用設定頁的子代理預設");
        Assert.That(parsed.Description, Is.EqualTo("Helper"));
    }

    [Test]
    public void LoaderReadsAgentsFolderAndSkipsDuplicates()
    {
        string root = Path.Combine(Path.GetTempPath(), "RimAgentSubagents_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "SubAgents", "a-scout"));
            Directory.CreateDirectory(Path.Combine(root, "SubAgents", "b-copy"));
            Directory.CreateDirectory(Path.Combine(root, "SubAgents", "c-empty"));
            File.WriteAllText(Path.Combine(root, "SubAgents", "a-scout", "AGENT.md"), "---\nname: scout\n---\nLook.");
            File.WriteAllText(Path.Combine(root, "SubAgents", "b-copy", "AGENT.md"), "---\nname: Scout\n---\nDuplicate.");

            AgentPack pack = AgentPackLoader.Load(root);

            Assert.That(pack.Subagents.Select(s => s.Name), Is.EqualTo(["scout"]), "同名只留第一個，沒有 AGENT.md 的資料夾略過");
            Assert.That(pack.Subagents[0].Body, Is.EqualTo("Look."));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void SubagentPromptCarriesExpansionsBeforeBody()
    {
        var subagent = new AgentSubagent { Name = "scout", Body = "BODY" };

        string prompt = SubagentTools.BuildPrompt(subagent, "Game expansions active: Biotech.");

        Assert.That(prompt, Does.EndWith("Game expansions active: Biotech.\n\nBODY"));
        Assert.That(SubagentTools.BuildPrompt(subagent), Does.Not.Contain("Game expansions"));
    }

    [Test]
    public void ShippedExploreIsReadOnly()
    {
        AgentPack pack = AgentPackLoader.Load(Path.Combine(FindRepositoryRoot(), "AgentPack"));

        AgentSubagent explore = pack.Subagents.Single(s => s.Name == "explore");
        Assert.That(explore.ReadOnly, Is.True);
        Assert.That(explore.Categories, Does.Not.Contain(ToolCategory.Mcp), "查詢子代理不碰外部 MCP 程式");
        Assert.That(explore.Categories, Does.Not.Contain(ToolCategory.Memory), "explore 子代理不直接存取記憶工具");
        Assert.That(explore.Categories, Does.Not.Contain(ToolCategory.Combat), "Combat 類別沒有查詢工具");
        Assert.That(explore.Categories, Does.Not.Contain(ToolCategory.Time), "Time 類別沒有查詢工具");
        Assert.That(explore.Body, Is.Not.Empty);
    }

    [Test]
    public async Task SubagentWithMemoryCategoryReceivesMemoryInstructionsAndIndex()
    {
        var memory = new AgentMemoryStore();
        await memory.WriteAsync("preferences.md", "Keep bedrooms 5x5.");
        await memory.WriteAsync(AgentMemoryStore.IndexFileName, "- **preferences.md**: Colony preferences");
        var archivist = new AgentSubagent
        {
            Name = "archivist",
            Description = "check memory",
            Categories = [ToolCategory.Observe, ToolCategory.Memory],
            ReadOnly = false,
            Body = "ARCHIVIST BODY"
        };
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "archivist", tasks = new[] { "Check preferences." } })
            .Reply("Checked.")
            .Reply("Done.");
        var session = new ColonyAgentSession(client, _world,
            () => ToolPermissions.For(ToolCategory.Observe, ToolCategory.Memory, ToolCategory.Agents),
            8, () => AgentMode.Confirm, memory: memory, subagentsProvider: () => [archivist]);

        await session.SendAsync("check colony preferences");

        string childSystem = client.ReceivedMessages[1][0].Text;
        Assert.That(childSystem, Does.Contain("ARCHIVIST BODY"));
        Assert.That(childSystem, Does.Contain(MemoryTools.Instructions));
        Assert.That(childSystem, Does.Contain("- **preferences.md**: Colony preferences"));
    }

    [Test]
    public async Task SubagentWithoutMemoryCategoryDoesNotReceiveMemoryInstructions()
    {
        var memory = new AgentMemoryStore();
        await memory.WriteAsync(AgentMemoryStore.IndexFileName, "- **preferences.md**: Colony preferences");
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "Who lives here?" } })
            .Reply("Only Alice.")
            .Reply("Alice is alone.");
        var session = new ColonyAgentSession(client, _world,
            () => ToolPermissions.For(ToolCategory.Observe, ToolCategory.Memory, ToolCategory.Agents),
            8, () => AgentMode.Confirm, memory: memory, subagentsProvider: () => [DelegatedScout]);

        await session.SendAsync("who is here?");

        string childSystem = client.ReceivedMessages[1][0].Text;
        Assert.That(childSystem, Does.Not.Contain("Saved memory").And.Not.Contain("preferences.md"));
    }

    [Test]
    public void DelegateToolIsOfferedOnlyWithPermissionAndSubagents()
    {
        var client = new ScriptedChatClient().Reply("ok");
        var withAgents = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents);

        RimLLMChatOptions offered = NewSession(client, withAgents, AgentMode.Confirm, [Steward]).CreateRunOptions();
        RimLLMChatOptions readOnlyOnly = NewSession(client, withAgents, AgentMode.Confirm, [Scout]).CreateRunOptions();
        RimLLMChatOptions noPermission = NewSession(client, ToolPermissions.For(ToolCategory.Observe), AgentMode.Confirm, [Steward]).CreateRunOptions();
        RimLLMChatOptions noSubagents = NewSession(client, withAgents, AgentMode.Confirm, []).CreateRunOptions();
        var hiding = new ToolPermissions { Hidden = new HashSet<string>(StringComparer.Ordinal) { SubagentTools.ToolName } };
        foreach (ToolCategory category in Enum.GetValues<ToolCategory>()) hiding.Set(category, withAgents.Allows(category));
        RimLLMChatOptions hidden = NewSession(client, hiding, AgentMode.Confirm, [Steward]).CreateRunOptions();

        Assert.That(hidden.Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.ToolName));
        Assert.That(hidden.Instructions, Does.Not.Contain("- steward"));
        Assert.That(offered.Tools.Select(t => t.Name), Does.Contain(SubagentTools.ToolName));
        Assert.That(offered.Instructions, Does.Contain("- steward: assign work"));
        Assert.That(readOnlyOnly.Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.ToolName), "唯讀子代理走背景工具");
        Assert.That(noPermission.Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.ToolName));
        Assert.That(noPermission.Instructions ?? string.Empty, Does.Not.Contain("Subagents"));
        Assert.That(noSubagents.Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.ToolName));
    }

    [Test]
    public async Task ReadOnlySubagentIsOfferedOnlyThroughBackgroundTools()
    {
        var client = new ScriptedChatClient().Reply("ok").Reply("ok").Reply("ok");
        var withAgents = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents);
        var hiding = new ToolPermissions { Hidden = new HashSet<string>(StringComparer.Ordinal) { SubagentTools.BackgroundStartToolName } };
        foreach (ToolCategory category in Enum.GetValues<ToolCategory>()) hiding.Set(category, withAgents.Allows(category));

        await NewSession(client, withAgents, AgentMode.Confirm, [Scout]).SendAsync("look");
        await NewSession(client, ToolPermissions.For(ToolCategory.Observe), AgentMode.Confirm, [Scout]).SendAsync("look");
        await NewSession(client, hiding, AgentMode.Confirm, [Scout]).SendAsync("look");

        Assert.That(client.ReceivedOptions[0].Tools.Select(t => t.Name), Does.Contain(SubagentTools.BackgroundStartToolName).And.Not.Contain(SubagentTools.ToolName));
        Assert.That(client.ReceivedOptions[0].Instructions, Does.Contain("Background subagents").And.Contain("scout"));
        Assert.That(client.ReceivedOptions[1].Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.BackgroundStartToolName));
        Assert.That(client.ReceivedOptions[2].Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.BackgroundStartToolName));
    }

    /// <summary>主 Agent 開了背景任務就先收尾：LoopAgent 要再叫它等任務並取結果，不能讓這句帶著還在跑的任務結束。</summary>
    [Test]
    public async Task LoopWaitsForBackgroundTaskBeforeTheInstructionEnds()
    {
        var client = new BackgroundProbeClient(finishChildOnMainCall: 3);
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Scout]);

        string reply = await session.SendAsync("who lives here?");

        Assert.That(reply, Is.EqualTo("Alice is alone."));
        Assert.That(client.MainCalls, Is.EqualTo(5));
        Assert.That(client.MainInputs[2], Does.Contain("background task(s) running"), "第二輪由 LoopAgent 帶著未完成任務的提醒叫起");
        Assert.That(client.ChildPrompt, Does.Contain("SCOUT BODY"));
        Assert.That(client.ChildInput, Is.EqualTo("Who lives here?"));
        IReadOnlyList<TranscriptEntry> entries = session.Transcript.Snapshot();
        TranscriptEntry started = entries.Single(e => e.ToolName == SubagentTools.BackgroundStartToolName);
        Assert.That(started.ToolCategory, Is.EqualTo(ToolCategory.Agents));
        Assert.That(entries.Single(e => e.ToolName == "background_agents_get_task_results").Result, Does.Contain("Only Alice."));
    }

    /// <summary>主 Agent 不等就收尾、LoopAgent 次數也用完時，這句結束要取消背景任務，不能讓它在指令之間繼續呼叫模型。</summary>
    [Test]
    public async Task BackgroundTasksAreCancelledWhenTheInstructionEnds()
    {
        var client = new BackgroundProbeClient(finishChildOnMainCall: int.MaxValue);
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Scout]);

        await session.SendAsync("who lives here?");

        Assert.That(await client.ChildCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(client.MainCalls, Is.EqualTo(5), "首輪加上三次提醒後停止");
    }

    /// <summary>AF 以 Task.Run 啟動背景任務：指令可能在子代理真正開跑前就結束，這時仍要取消，不能拿到下一句的停止權杖。</summary>
    [Test]
    public async Task BackgroundTaskThatStartsAfterTheInstructionEndedIsStillCancelled()
    {
        var client = new BackgroundProbeClient(finishChildOnMainCall: int.MaxValue);
        var transcript = new AgentTranscript();
        var registry = new AgentToolRegistry(_world, transcript);
        var permissions = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents);
        var subagents = new SubagentTools(client, registry, transcript, () => [Scout], () => permissions);
        AIAgent agent = subagents.CreateBackgroundAgent(Scout, registry.SelectForSubagent(permissions, Scout.Categories, readOnly: true));

        subagents.CancelBackground();
        Task run = agent.RunAsync("Who lives here?");

        Assert.That(await client.ChildCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
        await Assert.CatchAsync<OperationCanceledException>(async () => await run);
    }

    /// <summary>停止權杖在建 provider 時取得：上一句結束時取消的權杖不能沿用到下一句的背景任務。</summary>
    [Test]
    public async Task BackgroundTaskInALaterInstructionIsNotCancelledByTheEarlierOne()
    {
        var client = new SecondInstructionBackgroundClient();
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Scout]);

        await session.SendAsync("hello");
        await session.SendAsync("who lives here?");

        Assert.That(await client.ChildFinished.Task.WaitAsync(TimeSpan.FromSeconds(5)), Is.True, "背景任務一開跑就被上一句的取消擋下");
    }

    /// <summary>回傳只留最後一輪：首輪寫的目標狀態不能因 LoopAgent 補跑那輪沒寫而遺失。</summary>
    [Test]
    public async Task GoalStatusFromAnEarlierLoopRoundIsKept()
    {
        var client = new BackgroundProbeClient(finishChildOnMainCall: int.MaxValue, firstReply: "Done.\n[[GOAL:COMPLETE]]");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Scout]);

        string reply = await session.SendAsync("finish the goal", goalRun: true);

        Assert.That(client.MainCalls, Is.GreaterThan(2), "背景任務沒完成，LoopAgent 會補跑");
        Assert.That(GoalProgress.ParseStatus(reply), Is.EqualTo(GoalTurnStatus.Complete));
    }

    /// <summary>LoopAgent 每輪的 FICC 步數重算；整句步數用完就不再補跑。</summary>
    [Test]
    public async Task LoopStopsOnceTheInstructionStepLimitIsUsed()
    {
        var client = new BackgroundProbeClient(finishChildOnMainCall: int.MaxValue);
        var permissions = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents);
        var session = new ColonyAgentSession(client, _world, () => permissions, 1, () => AgentMode.Confirm,
            subagentsProvider: () => [Scout]);

        await session.SendAsync("who lives here?");

        Assert.That(client.MainCalls, Is.EqualTo(2), "一步用完後只剩收尾那次請求，不再帶背景任務提醒重跑");
    }

    [Test]
    public void SubagentToolsAreScopedToCategoriesPermissionsAndReadOnly()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        var permissions = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Build);

        List<AgentToolDescriptor> byName = [.. registry.Descriptors];
        IList<AITool> readOnly = registry.SelectForSubagent(permissions, [ToolCategory.Observe, ToolCategory.Work], readOnly: true);
        IList<AITool> full = registry.SelectForSubagent(permissions, [ToolCategory.Observe], readOnly: false);

        Assert.That(readOnly, Is.Not.Empty);
        foreach (AITool tool in readOnly)
        {
            AgentToolDescriptor d = byName.Single(x => x.Name == tool.Name);
            Assert.That(d.Category, Is.EqualTo(ToolCategory.Observe), "Work 沒被玩家允許、Build 沒被子代理宣告");
            Assert.That(d.Risk, Is.EqualTo(ToolRisk.Query), tool.Name);
        }
        Assert.That(full.Select(t => t.Name), Does.Contain("set_research"), "非唯讀子代理拿得到該類別的命令");
        Assert.That(readOnly.Count(t => t.Name == ToolOutputTools.ToolName), Is.EqualTo(1),
            "主 Agent 與子代理共用一個 read_tool_output，不能重複公告");
    }

    [Test]
    public void ReadOnlySubagentReceivesWebToolsWhenAllowed()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        var allowed = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Web);
        var disallowed = ToolPermissions.For(ToolCategory.Observe);

        List<string> withWeb = [.. registry.SelectForSubagent(allowed, [ToolCategory.Observe, ToolCategory.Web], readOnly: true).Select(t => t.Name)];
        List<string> withoutWeb = [.. registry.SelectForSubagent(disallowed, [ToolCategory.Observe, ToolCategory.Web], readOnly: true).Select(t => t.Name)];

        Assert.That(withWeb, Does.Contain("web_search").And.Contain("web_fetch"));
        Assert.That(withoutWeb, Does.Not.Contain("web_search").And.Not.Contain("web_fetch"));
    }

    [Test]
    public void HiddenToolsAreGoneForMainAgentScriptsAndSubagents()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        var permissions = new ToolPermissions { Hidden = new HashSet<string>(System.StringComparer.Ordinal) { "inspect_area" } };
        permissions.Set(ToolCategory.Observe, value: true);

        IEnumerable<AITool>[] lists =
        [
            registry.SelectForMainAgent(permissions).Advertised,
            registry.Select(permissions),
            registry.SelectForSubagent(permissions, [ToolCategory.Observe], readOnly: true)
        ];
        foreach (IEnumerable<AITool> tools in lists)
        {
            Assert.That(tools.Select(t => t.Name), Does.Not.Contain("inspect_area").And.Contain("get_map_overview"));
        }
        Assert.That(registry.Select(ToolPermissions.All).Select(t => t.Name), Does.Contain("inspect_area"));
    }

    [Test]
    public async Task SubagentToolOutputStoreIsIsolatedFromTheMainAgent()
    {
        for (int i = 0; i < 200; i++)
        {
            _world.Things.Add(FakeGameWorld.MakeThing(1000 + i, "MineableSteel",
                "compacted steel deposit with a deliberately long label for this test", ThingKind.Mineable, i % 50, i / 50));
        }
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "Find the steel." } })
            .CallTool("find_things", new { kind = "mineable", name = "", x1 = -1, z1 = -1, x2 = -1, z2 = -1, limit = 200 })
            .CallTool(ToolOutputTools.ToolName, new { id = "out_1", offset = 0, find = "(25,1)" })
            .Reply("Found the steel.")
            .CallTool(ToolOutputTools.ToolName, new { id = "out_1", offset = 0, find = "" })
            .Reply("Main agent cannot read the subagent output.");
        ColonyAgentSession session = NewSession(client,
            ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents), AgentMode.Confirm, [DelegatedScout]);

        await session.SendAsync("survey the steel");

        TranscriptEntry[] reads = [.. session.Transcript.Snapshot().Where(e => e.ToolName == ToolOutputTools.ToolName)];
        Assert.That(reads, Has.Length.EqualTo(2));
        Assert.That(reads[0].Failed, Is.False, "子代理應讀到自己的 out_1");
        Assert.That(reads[0].Result, Does.Contain("(25,1)"));
        Assert.That(reads[1].Failed, Is.True, "主 Agent 不應讀到子代理的 out_1");
    }

    [Test]
    public async Task DelegateRejectsReportWhenProviderStripsTools()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "Who lives here?" } })
            .ReplyWithToolsStripped("There are ten colonists.")
            .Reply("Could not inspect the colony.");
        ColonyAgentSession session = NewSession(client,
            ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents), AgentMode.Confirm, [DelegatedScout]);

        await session.SendAsync("survey the colony");

        TranscriptEntry delegated = session.Transcript.Snapshot().Single(e => e.ToolName == SubagentTools.ToolName);
        Assert.That(delegated.Failed, Is.True);
        Assert.That(delegated.Result, Does.Contain("could not use tools").And.Not.Contain("ten colonists"));
    }

    [Test]
    public async Task DelegateRunsSubagentInFreshContextWithItsModelAndLabelsItsTools()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "Who lives here?" } })
            .CallTool("list_colonists", arguments: null)
            .Reply("Only Alice.")
            .Reply("Alice is alone.");
        var routing = new ModelRouting
        {
            SubagentModel = name => name == "scout" ? "p:cheap" : null,
            SubagentReasoning = () => ReasoningLevel.Low
        };
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [DelegatedScout], routing);
        session.PreferredModel = "p:main";

        string reply = await session.SendAsync("who is in the colony?");

        Assert.That(reply, Is.EqualTo("Alice is alone."));
        IList<ChatMessage> childFirst = client.ReceivedMessages[1];
        Assert.That(childFirst.Count, Is.EqualTo(2), "子代理只看得到自己的提示詞與任務，看不到主對話");
        Assert.That(childFirst[0].Role, Is.EqualTo(ChatRole.System));
        Assert.That(childFirst[0].Text, Does.Contain("SCOUT BODY"));
        Assert.That(childFirst[1].Text, Is.EqualTo("Who lives here?"));
        ChatOptions childOptions = client.ReceivedOptions[1];
        Assert.That(childOptions.ModelId, Is.EqualTo("p:cheap"), "子代理走自己的模型槽");
        Assert.That(childOptions.Reasoning?.Effort, Is.EqualTo(ReasoningEffort.Low));
        Assert.That(childOptions.Tools.Select(t => t.Name), Does.Not.Contain(SubagentTools.ToolName), "只委派一層");
        Assert.That(client.ReceivedOptions[0].ModelId, Is.EqualTo("p:main"), "主 Agent 仍用自己的模型");

        IReadOnlyList<TranscriptEntry> entries = session.Transcript.Snapshot();
        TranscriptEntry delegated = entries.Single(e => e.ToolName == SubagentTools.ToolName);
        TranscriptEntry listed = entries.Single(e => e.ToolName == "list_colonists");
        Assert.That(delegated.Result, Is.EqualTo("[scout] Only Alice."));
        Assert.That(delegated.ToolCategory, Is.EqualTo(ToolCategory.Agents));
        Assert.That(listed.Agent, Is.EqualTo("scout"), "子代理的工具紀錄要標上名稱");
        Assert.That(delegated.Agent, Is.Empty);
        Assert.That(entries.ToList().IndexOf(delegated), Is.LessThan(entries.ToList().IndexOf(listed)), "委派紀錄排在子代理的工具之前");
        Assert.That(session.History.Any(m => m.Text.Contains("Who lives here?", StringComparison.Ordinal) && m.Role == ChatRole.System), Is.False);
    }

    [Test]
    public async Task SubagentStoppedAtTheStepLimitSaysSoInsteadOfReturningRawToolCalls()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "Look everywhere." } });
        for (int i = 0; i < SubagentTools.MaxSteps; i++) client.CallTool("list_colonists", arguments: null);
        client.Reply("<tool_call> <function=list_colonists> </function> </tool_call>")
              .Reply("The scout ran out of steps.");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [DelegatedScout]);

        await session.SendAsync("survey the colony");

        TranscriptEntry delegated = session.Transcript.Snapshot().Single(e => e.ToolName == SubagentTools.ToolName);
        Assert.That(delegated.Result, Does.Not.Contain("<tool_call>"));
        Assert.That(delegated.Result, Does.Contain("stopped at the subagent step limit"));
    }

    [Test]
    public async Task SubagentReasoningFromAgentFileOverridesSlot()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "steward", tasks = new[] { "check" } })
            .Reply("checked")
            .Reply("done");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Steward], new ModelRouting { SubagentReasoning = () => ReasoningLevel.Off });

        await session.SendAsync("go");

        Assert.That(client.ReceivedOptions[1].Reasoning?.Effort, Is.EqualTo(ReasoningEffort.High));
    }

    [Test]
    public async Task SubagentCommandsStillGoThroughTheConfirmationGate()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "steward", tasks = new[] { "Make Ali a doctor." } })
            .CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" })
            .Reply("Held for confirmation.")
            .Reply("Waiting for you to confirm.");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Work, ToolCategory.Agents),
            AgentMode.Confirm, [Steward]);

        await session.SendAsync("make Ali a doctor");

        Assert.That(session.HasPendingConfirmation, Is.True, "委派不是後門：確認模式照擋");
        Assert.That(_world.Calls.Where(c => c.StartsWith("SetWorkPriority", StringComparison.Ordinal)), Is.Empty);
        await session.ConfirmAsync();
        Assert.That(_world.Calls.Where(c => c.StartsWith("SetWorkPriority", StringComparison.Ordinal)), Is.Not.Empty, "按下確認執行子代理捕捉的原呼叫");
    }

    [Test]
    public void ReadOnlySubagentExcludesUnapprovedWebToolsInConfirmMode()
    {
        var gate = new ConfirmationGate(() => AgentMode.Confirm);
        var registry = new AgentToolRegistry(_world, new AgentTranscript(), undo: null, gate);
        IList<AITool> tools = registry.SelectForSubagent(ToolPermissions.All, [ToolCategory.Observe, ToolCategory.Web], readOnly: true);

        Assert.That(tools.Select(t => t.Name), Does.Not.Contain("web_search").And.Not.Contain("web_fetch"),
            "確認模式下未核准的 Web 工具不得給唯讀背景子代理，以免污染主會話確認列");
    }

    [Test]
    public async Task DelegateRejectsReadOnlySubagent()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "look" } })
            .Reply("ok");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Steward, Scout]);

        await session.SendAsync("go");

        TranscriptEntry delegated = session.Transcript.Snapshot().Single(e => e.ToolName == SubagentTools.ToolName);
        Assert.That(delegated.Failed, Is.True);
        Assert.That(delegated.Result, Does.Contain(SubagentTools.BackgroundStartToolName));
        Assert.That(client.CallCount, Is.EqualTo(2), "被拒絕的委派不起子代理的模型呼叫");
    }

    [Test]
    public async Task NonReadOnlyTasksRunOneAfterAnother()
    {
        var client = new ParallelProbeClient(expectedChildren: 2, agent: "steward");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [Steward]);

        await session.SendAsync("look twice");

        TranscriptEntry delegated = session.Transcript.Snapshot().Single(e => e.ToolName == SubagentTools.ToolName);
        Assert.That(delegated.Result, Does.Contain("[steward task 1] alone").And.Contain("[steward task 2] peers-seen"),
            "依序執行：第一個任務跑完才輪到第二個");
    }

    [Test]
    public async Task UnknownSubagentAndTooManyTasksAreRejected()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "ghost", tasks = new[] { "x" } })
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "1", "2", "3", "4", "5" } })
            .Reply("gave up");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Confirm, [DelegatedScout]);

        await session.SendAsync("go");

        List<TranscriptEntry> calls = [.. session.Transcript.Snapshot().Where(e => e.ToolName == SubagentTools.ToolName)];
        Assert.That(calls[0].Failed, Is.True);
        Assert.That(calls[0].Result, Does.Contain("unknown subagent 'ghost'").And.Contain("scout"));
        Assert.That(calls[1].Result, Does.Contain("at most 4 tasks"));
        Assert.That(client.CallCount, Is.EqualTo(3), "被拒絕的委派不起子代理的模型呼叫");
    }

    [Test]
    public async Task ClassifierUsesItsReasoningSlot()
    {
        _world.Zones.Add(new ZoneInfo { Id = 1, Label = "Storage", Kind = "Stockpile", CellCount = 20 });
        var agentClient = new ScriptedChatClient()
            .CallTool("delete_zone", new { zone = "1" })
            .Reply("Done.");
        var classifierClient = new ScriptedChatClient().Reply("{\"risk\": \"low\"}");
        var session = new ColonyAgentSession(agentClient, _world, () => ToolPermissions.For(ToolCategory.Zone), 8,
            () => AgentMode.Auto, classifierClient: classifierClient, classifierModel: () => "p:judge",
            classifierPrompt: () => "prompt", routing: new ModelRouting { ClassifierReasoning = () => ReasoningLevel.Off });

        await session.SendAsync("delete zone 1");

        ChatOptions options = classifierClient.ReceivedOptions.Single();
        Assert.That(options.ModelId, Is.EqualTo("p:judge"));
        Assert.That(new RimLLMChatOptions { AdditionalProperties = options.AdditionalProperties }.DisableReasoning, Is.True);
    }

    [Test]
    public async Task CompactUsesItsModelSlot()
    {
        var client = new ScriptedChatClient();
        for (int i = 0; i < 6; i++) client.Reply("ok " + i.ToString(CultureInfo.InvariantCulture));
        client.Reply("Summary of the colony so far.");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe), AgentMode.Confirm,
            [], new ModelRouting { CompactModel = () => "p:summary", CompactReasoning = () => ReasoningLevel.Low });
        session.PreferredModel = "p:main";
        for (int i = 0; i < 6; i++) await session.SendAsync("instruction " + i.ToString(CultureInfo.InvariantCulture));

        string result = await session.CompactAsync();

        Assert.That(result, Does.Contain("Context compacted"));
        ChatOptions summary = client.ReceivedOptions[^1];
        Assert.That(summary.ModelId, Is.EqualTo("p:summary"));
        Assert.That(summary.Reasoning?.Effort, Is.EqualTo(ReasoningEffort.Low));
    }

    [Test]
    public void SubagentModelResolvesSlotAndFollow()
    {
        var settings = new RimAgentSettings { agentModel = "openai:gpt-5" };

        Assert.That(settings.subagentModel, Is.EqualTo(RimAgentSettings.FollowAgentModel), "預設跟隨 Agent");
        Assert.That(settings.classifierModel, Is.EqualTo(RimAgentSettings.FollowAgentModel));
        Assert.That(settings.compactModel, Is.EqualTo(RimAgentSettings.FollowAgentModel));
        Assert.That(settings.ResolveSubagentModel(), Is.EqualTo("openai:gpt-5"));

        settings.subagentModel = "google:flash";
        Assert.That(settings.ResolveSubagentModel(), Is.EqualTo("google:flash"));

        settings.subagentModel = string.Empty;
        Assert.That(settings.ResolveSubagentModel(), Is.EqualTo(string.Empty), "設成 Fallback");
    }

    [TestCase("yes", true)]
    [TestCase("On", true)]
    [TestCase("1", true)]
    [TestCase("true", true)]
    [TestCase("no", false)]
    [TestCase("maybe", false)]
    public void ReadOnlyAcceptsYamlTruthyValues(string value, bool expected)
    {
        AgentSubagent parsed = AgentPackLoader.ParseSubagent("x", "---\nread_only: " + value + "\n---\nBody.");

        Assert.That(parsed.ReadOnly, Is.EqualTo(expected));
    }

    [Test]
    public void SubagentWithoutAllowedToolsIsNotOffered()
    {
        var builder = new AgentSubagent { Name = "builder", Categories = [ToolCategory.Build], Body = "B" };
        ColonyAgentSession session = NewSession(new ScriptedChatClient().Reply("ok"),
            ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents), AgentMode.Confirm, [builder, DelegatedScout]);

        RimLLMChatOptions options = session.CreateRunOptions();

        Assert.That(options.Instructions, Does.Contain("- scout"));
        Assert.That(options.Instructions, Does.Not.Contain("- builder"), "拿不到任何工具的子代理不列給模型");
    }

    [Test]
    public async Task ExhaustedAutonomousBudgetDoesNotStartSubagents()
    {
        var client = new ScriptedChatClient()
            .CallTool(SubagentTools.ToolName, new { agent = "scout", tasks = new[] { "a", "b" } })
            .Reply("done");
        ColonyAgentSession session = NewSession(client, ToolPermissions.For(ToolCategory.Observe, ToolCategory.Agents),
            AgentMode.Autonomous, [DelegatedScout]);

        await session.SendAsync("patrol", autonomous: true, maxToolSteps: 0);

        TranscriptEntry delegated = session.Transcript.Snapshot().Single(e => e.ToolName == SubagentTools.ToolName);
        Assert.That(delegated.Result, Does.Contain("budget exhausted"));
        Assert.That(client.ReceivedMessages.Exists(m => m.Count > 0 && m[0].Role == ChatRole.System
            && m[0].Text.StartsWith("You are \"scout\"", StringComparison.Ordinal)), Is.False, "額度用完不起子代理的模型呼叫");
    }

    [Test]
    public void ExplicitReasoningRaisesTinyOutputCaps()
    {
        var high = new ChatOptions { MaxOutputTokens = 150 };
        var auto = new ChatOptions { MaxOutputTokens = 150 };
        var large = new ChatOptions { MaxOutputTokens = 4000 };

        ModelSlots.ApplyReasoning(high, ReasoningLevel.High);
        ModelSlots.ApplyReasoning(auto, ReasoningLevel.Auto);
        ModelSlots.ApplyReasoning(large, ReasoningLevel.Low);

        Assert.That(high.MaxOutputTokens, Is.EqualTo(ModelSlots.ReasoningOutputFloor), "分類器開思考時不能只剩 150 token");
        Assert.That(auto.MaxOutputTokens, Is.EqualTo(150), "沒開思考就維持原上限");
        Assert.That(large.MaxOutputTokens, Is.EqualTo(4000));
    }

    [Test]
    public void TranscriptSaveKeepsSubagentLabel()
    {
        var transcript = new AgentTranscript();
        transcript.Add(new TranscriptEntry { Kind = TranscriptKind.Tool, ToolName = "list_colonists", Agent = "scout" });

        TranscriptEntry restored = TranscriptEntryData.FromTranscript(transcript).Single().ToEntry();

        Assert.That(restored.Agent, Is.EqualTo("scout"));
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "About", "About.xml"))
                && Directory.Exists(Path.Combine(dir.FullName, "AgentPack")))
            {
                return dir.FullName;
            }
        }
        Assert.Ignore("找不到 mod 根目錄（測試輸出不在 mod 資料夾內）");
        return null;
    }

    /// <summary>
    /// 主 Agent 第一次呼叫就委派兩個任務，第二次回文字；子代理的呼叫會等到另一個子代理也在飛（最多一秒），
    /// 回報 peers-seen 或 alone，用來分辨並行與依序。
    /// </summary>
    /// <summary>
    /// 主 Agent：第 1 次呼叫開背景任務，之後回覆收尾；子代理卡到主 Agent 第 <c>finishChildOnMainCall</c> 次呼叫才完成。
    /// 第 3 次就放行時，主 Agent 第 3、4 次去等任務與取結果，第 5 次作答。
    /// </summary>
    private sealed class BackgroundProbeClient(int finishChildOnMainCall, string firstReply = "ok") : IChatClient
    {
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _mainCalls;

        public int MainCalls => Volatile.Read(ref _mainCalls);
        public List<string> MainInputs { get; } = [];
        public string ChildPrompt { get; private set; }
        public string ChildInput { get; private set; }
        public TaskCompletionSource<bool> ChildCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            List<ChatMessage> list = [.. messages];
            if (options?.Instructions?.StartsWith("You are \"scout\"", StringComparison.Ordinal) == true)
            {
                ChildPrompt = options.Instructions;
                ChildInput = list.Last(m => m.Role == ChatRole.User).Text;
                try
                {
                    await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    ChildCancelled.TrySetResult(true);
                    throw;
                }
                return Reply("Only Alice.");
            }
            int call = Interlocked.Increment(ref _mainCalls);
            lock (MainInputs) MainInputs.Add(list.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty);
            if (call == finishChildOnMainCall) _release.TrySetResult(true);
            bool waits = finishChildOnMainCall == 3;
            return call switch
            {
                1 => Call("background_agents_start_task", new() { ["agentName"] = "scout", ["input"] = "Who lives here?", ["description"] = "census" }),
                3 when waits => Call("background_agents_wait_for_first_completion", new() { ["taskIds"] = new[] { TaskId(list) } }),
                4 when waits => Call("background_agents_get_task_results", new() { ["taskId"] = TaskId(list) }),
                5 when waits => Reply("Alice is alone."),
                2 => Reply(firstReply),
                _ => Reply("ok")
            };
        }

        private static int TaskId(List<ChatMessage> messages)
        {
            string started = messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().First().Result?.ToString() ?? string.Empty;
            return int.Parse(DigitsRegex.Match(started).Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static ChatResponse Call(string name, Dictionary<string, object> args) =>
            new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call_" + name, name, args)])) { FinishReason = ChatFinishReason.ToolCalls };

        private static ChatResponse Reply(string text) => new(new ChatMessage(ChatRole.Assistant, text));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object GetService(Type serviceType, object serviceKey = null) => null;

        public void Dispose() { }
    }

    /// <summary>第一句只回話；第二句開一個背景任務，並等它跑完才收尾。</summary>
    private sealed class SecondInstructionBackgroundClient : IChatClient
    {
        private int _mainCalls;

        public TaskCompletionSource<bool> ChildFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            if (options?.Instructions?.StartsWith("You are \"scout\"", StringComparison.Ordinal) == true)
            {
                ChildFinished.TrySetResult(!cancellationToken.IsCancellationRequested);
                cancellationToken.ThrowIfCancellationRequested();
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Only Alice."));
            }
            int call = Interlocked.Increment(ref _mainCalls);
            if (call == 2)
            {
                var start = new FunctionCallContent("call_start", "background_agents_start_task",
                    new Dictionary<string, object> { ["agentName"] = "scout", ["input"] = "Who lives here?", ["description"] = "census" });
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, [start])) { FinishReason = ChatFinishReason.ToolCalls };
            }
            if (call > 2) await Task.WhenAny(ChildFinished.Task, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object GetService(Type serviceType, object serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class ParallelProbeClient : IChatClient
    {
        private readonly int _expectedChildren;
        private readonly string _agent;
        private readonly TaskCompletionSource<bool> _allStarted = new();
        private int _mainCalls;
        private int _children;

        public ParallelProbeClient(int expectedChildren, string agent = "scout")
        {
            _expectedChildren = expectedChildren;
            _agent = agent;
        }

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            List<ChatMessage> list = [.. messages];
            bool child = list.Count > 0 && list[0].Role == ChatRole.System && list[0].Text.StartsWith("You are \"" + _agent + "\"", StringComparison.Ordinal);
            if (!child)
            {
                if (Interlocked.Increment(ref _mainCalls) == 1)
                {
                    var args = new Dictionary<string, object> { ["agent"] = _agent, ["tasks"] = new[] { "a", "b" } };
                    return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                        [new FunctionCallContent("call_1", SubagentTools.ToolName, args)]))
                    { FinishReason = ChatFinishReason.ToolCalls };
                }
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, "done"));
            }
            if (Interlocked.Increment(ref _children) >= _expectedChildren) _allStarted.TrySetResult(true);
            Task finished = await Task.WhenAny(_allStarted.Task, Task.Delay(1000, cancellationToken)).ConfigureAwait(false);
            string report = finished == _allStarted.Task ? "peers-seen" : "alone";
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, report));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public object GetService(Type serviceType, object serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}
