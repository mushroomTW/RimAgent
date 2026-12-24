using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;
using Verse;

namespace RimAgent.Tests;

[TestFixture]
public class MainMenuSessionTests
{
    private static readonly HashSet<string> MenuTools = new(StringComparer.Ordinal)
    {
        "list_saves", "load_save", "list_pending_choices", "choose_option", "web_search", "web_fetch", "wiki_search", "wiki_read", "read_tool_output", "mcp_list_tools", "mcp_call_tool"
    };

    [Test]
    public async Task MainMenuSessionOffersOnlyToolsThatNeedNoGame()
    {
        var client = new ScriptedChatClient().Reply("ok");
        var session = new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.All,
            new ColonyAgentSessionOptions { MainMenu = true, MaxSteps = 8 });

        await session.SendAsync("hi");

        List<string> names = [.. client.ReceivedOptions[0].Tools.OfType<AIFunction>().Select(t => t.Name)];
        Assert.That(names, Does.Contain("list_saves").And.Contain("load_save").And.Contain("list_pending_choices").And.Contain("choose_option"), "主選單直接給讀檔與畫面選項，不收進工具包");
        Assert.That(names.Where(n => !MenuTools.Contains(n)
            && !n.StartsWith("file_memory_", StringComparison.Ordinal)
            && !n.StartsWith("todos_", StringComparison.Ordinal)), Is.Empty);
        Assert.That(names, Does.Not.Contain(ScriptTools.ToolName));
    }

    [Test]
    public void ListSavesShowsEverySaveNewestFirst()
    {
        var world = new FakeGameWorld();
        world.SaveFiles.Add(new SaveSlotInfo { Name = "Old colony", WrittenUtcTicks = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks });
        world.SaveFiles.Add(new SaveSlotInfo { Name = "Autosave-1", WrittenUtcTicks = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc).Ticks });

        string text = new MainMenuSaveTools(world).ListSaves();

        Assert.That(text.IndexOf("Autosave-1", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Old colony", StringComparison.Ordinal)));
    }

    [Test]
    public void LoadSaveOpensAnySaveByName()
    {
        var world = new FakeGameWorld();
        world.SaveFiles.Add(new SaveSlotInfo { Name = "My colony", WrittenUtcTicks = 1 });
        var tools = new MainMenuSaveTools(world);

        Assert.That(tools.LoadSave("missing"), Does.StartWith(ToolText.ErrorPrefix));
        Assert.That(tools.LoadSave(" my colony "), Does.Contain("Loading My colony"));
        Assert.That(world.LoadedSave, Is.EqualTo("My colony"));
    }

    [Test]
    public async Task MainMenuMemoryWritesOnlyGlobalFiles()
    {
        var memory = new ScopedMemoryStore(new AgentMemoryStore(), new AgentMemoryStore(), saveScopeWritable: false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => memory.WriteAsync("plan.md", "x"));
        await Assert.DoesNotThrowAsync(() => memory.WriteAsync(MemoryScopes.GlobalPrefix + "prefs.md", "x"));
        await Assert.DoesNotThrowAsync(() => memory.WriteAsync(AgentMemoryStore.IndexFileName, "- prefs"), "provider 自己寫的索引要放行");
    }

    [Test]
    public void ListSavesFilterReachesSavesBeyondTheCap()
    {
        var world = new FakeGameWorld();
        world.SaveFiles.Add(new SaveSlotInfo { Name = "Ancient colony", WrittenUtcTicks = 1 });
        for (int i = 0; i < 35; i++) world.SaveFiles.Add(new SaveSlotInfo { Name = "Recent " + i.ToString(CultureInfo.InvariantCulture), WrittenUtcTicks = 1000 + i });
        var tools = new MainMenuSaveTools(world);

        Assert.That(tools.ListSaves(), Does.Not.Contain("Ancient colony").And.Contain("filter"));
        Assert.That(tools.ListSaves("ancient"), Does.Contain("Ancient colony").And.Not.Contain("Recent"));
    }

    [Test]
    public void MainMenuPreambleKeepsTheReviewRule()
    {
        Assert.That(AgentPromptComposer.MainMenuPreamble, Does.Contain("wait for confirmation"));
    }

    [Test]
    public void MainMenuKnowledgePointsButtonsToPendingChoices()
    {
        Assert.That(AgentPromptComposer.MainMenuPreamble, Does.Contain("list_pending_choices"));
        Assert.That(AgentPromptComposer.MainMenuPreamble, Does.Contain("Dev: Quick test"));
        Assert.That(AgentPromptComposer.MainMenuPreamble, Does.Contain("list_saves"));

        var world = new FakeGameWorld();
        var registry = new AgentToolRegistry(world, new AgentTranscript(), undo: null, gate: null, mainMenu: true);
        AIFunction pendingChoices = registry.All.OfType<AIFunction>().Single(t => t.Name == "list_pending_choices");
        Assert.That(pendingChoices.Description, Does.Contain("main-menu").Or.Contain("main menu").IgnoreCase);
        Assert.That(pendingChoices.Description, Does.Contain("Quick test"));
    }

    [Test]
    public void SuspendingTheMainMenuHostResetsMemoryEvenWithoutASession()
    {
        var host = new RimAgentGameComponent(game: null);
        FieldInfo global = typeof(RimAgentGameComponent).GetField("_globalMemory", BindingFlags.Instance | BindingFlags.NonPublic);
        global.SetValue(host, new AgentMemoryStore());

        host.SuspendForGame();

        Assert.That(global.GetValue(host), Is.Null, "記憶頁不經會話就會建快取，進遊戲時一樣要丟掉");
    }

    [Test]
    public async Task NewGameAdoptsMainMenuConversationAndClearsMainMenuHost()
    {
        var client = new ScriptedChatClient().Reply("Opening Dev: Quick test.");
        var mainMenuSession = new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.All,
            new ColonyAgentSessionOptions { MainMenu = true, MaxSteps = 8 });
        await mainMenuSession.SendAsync("打開 Dev:快速測試，進去後幫我安排工作");

        var mainMenuHost = new RimAgentGameComponent(game: null);
        SetPrivateField(mainMenuHost, "_eligibleForHandover", true);
        SetPrivateField(mainMenuHost, "_session", mainMenuSession);
        SetPrivateField(mainMenuHost, "_pendingContinuationInstruction", "打開 Dev:快速測試，進去後幫我安排工作");

        var inGameHost = new RimAgentGameComponent(game: null);
        bool adopted = inGameHost.TryAdoptMainMenuConversation(mainMenuHost, out string continuation);

        Assert.That(adopted, Is.True);
        Assert.That(continuation, Is.EqualTo("打開 Dev:快速測試，進去後幫我安排工作"));
        Assert.That(GetPrivateField<object>(inGameHost, "_loadedTranscript"), Is.Not.Null);
        Assert.That(GetPrivateField<string>(inGameHost, "_loadedAgentSession"), Is.Not.Null.And.Not.Empty);

        Assert.That(GetPrivateField<object>(mainMenuHost, "_session"), Is.Null);
        Assert.That(GetPrivateField<object>(mainMenuHost, "_loadedTranscript"), Is.Null, "已移交給該局遊戲，退回主選單應從空白開始");
        Assert.That(GetPrivateField<string>(mainMenuHost, "_loadedAgentSession"), Is.Null);
    }

    [Test]
    public async Task SaveWithExistingConversationKeepsItsOwnAndInGameReloadDoesNotAdoptStaleMainMenu()
    {
        var client = new ScriptedChatClient().Reply("Loading save.");
        var mainMenuSession = new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.All,
            new ColonyAgentSessionOptions { MainMenu = true, MaxSteps = 8 });
        await mainMenuSession.SendAsync("載入舊存檔");

        var mainMenuHost = new RimAgentGameComponent(game: null);
        SetPrivateField(mainMenuHost, "_eligibleForHandover", true);
        SetPrivateField(mainMenuHost, "_session", mainMenuSession);
        SetPrivateField(mainMenuHost, "_pendingContinuationInstruction", "載入舊存檔");

        var existingSaveHost = new RimAgentGameComponent(game: null);
        SetPrivateField(existingSaveHost, "_loadedAgentSession", "{\"existing\":true}");

        bool adoptedFirst = existingSaveHost.TryAdoptMainMenuConversation(mainMenuHost, out string firstContinuation);

        Assert.That(adoptedFirst, Is.False);
        Assert.That(firstContinuation, Is.Null);
        Assert.That(GetPrivateField<string>(existingSaveHost, "_loadedAgentSession"), Is.EqualTo("{\"existing\":true}"));
        Assert.That(GetPrivateField<string>(mainMenuHost, "_loadedAgentSession"), Is.Not.Null.And.Not.Empty, "未移交時主選單會話收起保留");

        // 在遊戲內直接讀取另一份無對話存檔（未經過主選單），不應誤繼承先前收起的主選單對話。
        var secondSaveHost = new RimAgentGameComponent(game: null);
        bool adoptedSecond = secondSaveHost.TryAdoptMainMenuConversation(mainMenuHost, out string secondContinuation);
        Assert.That(adoptedSecond, Is.False);
        Assert.That(secondContinuation, Is.Null);
        Assert.That(GetPrivateField<string>(secondSaveHost, "_loadedAgentSession"), Is.Null);
    }

    [Test]
    public async Task ManualGameStartDoesNotAutoContinueUnrelatedMainMenuInstruction()
    {
        var client = new ScriptedChatClient().Reply("Answer.");
        var mainMenuSession = new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.All,
            new ColonyAgentSessionOptions { MainMenu = true, MaxSteps = 8 });
        await mainMenuSession.SendAsync("問個問題");
        SetPrivateField(mainMenuSession, "_activeInstruction", "問個問題");

        var mainMenuHost = new RimAgentGameComponent(game: null);
        SetPrivateField(mainMenuHost, "_eligibleForHandover", true);
        SetPrivateField(mainMenuHost, "_session", mainMenuSession);

        var inGameHost = new RimAgentGameComponent(game: null);
        bool adopted = inGameHost.TryAdoptMainMenuConversation(mainMenuHost, out string continuation);

        Assert.That(adopted, Is.True);
        Assert.That(continuation, Is.Null, "非主選單工具觸發進遊戲時，不應誤把一般問答當成跨場景續跑指令");
    }

    [Test]
    public async Task SendAsyncWithEchoFalseContinuesWithoutDuplicateUserEntry()
    {
        var client = new ScriptedChatClient().Reply("Game ready and work assigned.");
        var session = new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.All, 8);
        string prompt = RimAgentGameComponent.BuildMainMenuContinuationPrompt("打開快速測試並安排工作");

        string reply = await session.SendAsync(prompt, displayText: "打開快速測試並安排工作", echo: false);

        Assert.That(reply, Is.EqualTo("Game ready and work assigned."));
        Assert.That(session.Transcript.Snapshot().Any(e => e.Kind == TranscriptKind.User), Is.False, "玩家原句已在移交紀錄中，接續執行不重複顯示使用者氣泡");
        Assert.That(client.ReceivedMessages[0].Last(m => m.Role == ChatRole.User).Text, Does.Contain("打開快速測試並安排工作"));
    }

    [Test]
    public void LoadingGuardBlocksEntryAndMapInitializingWhileLongEventRuns()
    {
        Assert.That(RimWorldGameWorld.IsLoadingMainMenuOrMap(ProgramState.Entry, anyLongEvent: true), Is.True);
        Assert.That(RimWorldGameWorld.IsLoadingMainMenuOrMap(ProgramState.MapInitializing, anyLongEvent: true), Is.True);
        Assert.That(RimWorldGameWorld.IsLoadingMainMenuOrMap(ProgramState.Entry, anyLongEvent: false), Is.False);
        Assert.That(RimWorldGameWorld.IsLoadingMainMenuOrMap(ProgramState.Playing, anyLongEvent: true), Is.False);
    }

    private static void SetPrivateField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "Missing field " + name);
        field.SetValue(target, value);
    }

    private static T GetPrivateField<T>(object target, string name)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "Missing field " + name);
        return (T)field.GetValue(target);
    }
}
