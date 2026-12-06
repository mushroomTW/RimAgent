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

namespace RimAgent.Tests;

[TestFixture]
public class MainMenuSessionTests
{
    private static readonly HashSet<string> MenuTools = new(StringComparer.Ordinal)
    {
        "list_saves", "load_save", "list_pending_choices", "choose_option", "web_search", "read_tool_output", ToolPackTools.ToolName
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
    public void SuspendingTheMainMenuHostResetsMemoryEvenWithoutASession()
    {
        var host = new RimAgentGameComponent(game: null);
        FieldInfo global = typeof(RimAgentGameComponent).GetField("_globalMemory", BindingFlags.Instance | BindingFlags.NonPublic);
        global.SetValue(host, new AgentMemoryStore());

        host.SuspendForGame();

        Assert.That(global.GetValue(host), Is.Null, "記憶頁不經會話就會建快取，進遊戲時一樣要丟掉");
    }
}
