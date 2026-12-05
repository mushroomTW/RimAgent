using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class TodoTests
{
    private static ColonyAgentSession NewSession(ScriptedChatClient client)
    {
        return new ColonyAgentSession(client, new FakeGameWorld(), () => ToolPermissions.For(ToolCategory.Observe), 8, () => AgentMode.Auto);
    }

    [Test]
    public async Task TodoToolsUpdateTheSnapshotShownBySidebar()
    {
        var client = new ScriptedChatClient()
            .CallTool("todos_add", new { todos = new[] { new { title = "研究反應爐" }, new { title = "建造船體" } } })
            .CallTool("todos_complete", new { items = new[] { new { id = 1, reason = "done" } } })
            .Reply("ok");
        ColonyAgentSession session = NewSession(client);

        await session.SendAsync("plan the ship");

        Assert.That(session.Todos, Is.EqualTo((TodoSnapshot[])[new TodoSnapshot("研究反應爐", IsComplete: true), new TodoSnapshot("建造船體", IsComplete: false)]));
    }

    [Test]
    public async Task ClearDropsTodos()
    {
        var client = new ScriptedChatClient()
            .CallTool("todos_add", new { todos = new[] { new { title = "研究反應爐" } } })
            .Reply("ok");
        ColonyAgentSession session = NewSession(client);
        await session.SendAsync("plan");

        session.Clear();

        Assert.That(session.Todos, Is.Empty);
    }

    [Test]
    public async Task LoadedSaveShowsTodosBeforeFirstInstruction()
    {
        var client = new ScriptedChatClient()
            .CallTool("todos_add", new { todos = new[] { new { title = "研究反應爐" } } })
            .Reply("ok");
        ColonyAgentSession original = NewSession(client);
        await original.SendAsync("plan");
        string saved = original.SerializeForSave();

        ColonyAgentSession loaded = NewSession(new ScriptedChatClient());
        loaded.RestoreSerializedSession(saved);

        Assert.That(loaded.Todos, Is.EqualTo((TodoSnapshot[])[new TodoSnapshot("研究反應爐", IsComplete: false)]));
    }

    [Test]
    public async Task StopAfterTodoToolKeepsItsResult()
    {
        using var cts = new CancellationTokenSource();
        AIFunction tool = AIFunctionFactory.Create(() =>
        {
            cts.Cancel();
            return "added";
        }, "todos_add");
        var wrapped = new ColonyAgentSession.TodoRefreshingFunction(tool, ct =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        object result = await wrapped.InvokeAsync(new AIFunctionArguments(), cts.Token);

        Assert.That(result?.ToString(), Does.Contain("added"));
    }
}
