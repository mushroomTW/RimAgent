using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

/// <summary>全部允許的工具直接放進工具清單；run_script 只負責批次與參數檢查。</summary>
[TestFixture]
public class ToolLoadingTests
{
    private FakeGameWorld _world;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
    }

    private static List<string> ToolNames(ChatOptions options)
    {
        return [.. options.Tools.OfType<AIFunction>().Select(t => t.Name)];
    }

    private ColonyAgentSession NewSession(ScriptedChatClient client, ToolPermissions permissions, AgentMode mode = AgentMode.Autonomous)
    {
        return new ColonyAgentSession(client, _world, () => permissions, 8, () => mode, instructions: () => "Base instructions");
    }

    [Test]
    public async Task EveryPermittedToolIsInTheToolList()
    {
        var client = new ScriptedChatClient().Reply("ok");
        await NewSession(client, ToolPermissions.All).SendAsync("hi");

        List<string> names = ToolNames(client.ReceivedOptions[0]);
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        Assert.That(names, Is.SupersetOf(registry.Descriptors.Select(d => d.Name)).And.Contain(ScriptTools.ToolName));
        Assert.That(names, Is.Unique);
    }

    [Test]
    public async Task FormerPackToolIsCalledDirectly()
    {
        var client = new ScriptedChatClient().CallTool("draft", new { colonists = "Ali", drafted = true }).Reply("Drafted.");

        await NewSession(client, ToolPermissions.All).SendAsync("draft Ali");

        Assert.That(_world.Colonists[0].Drafted, Is.True);
    }

    [Test]
    public async Task ToolListFollowsPermissions()
    {
        var client = new ScriptedChatClient().Reply("ok");
        await NewSession(client, ToolPermissions.For(ToolCategory.Medical), AgentMode.Confirm).SendAsync("how is Ali's health?");

        Assert.That(ToolNames(client.ReceivedOptions[0]), Does.Contain("get_health").And.Not.Contain("order_attack"));
    }

    [TestCase("{\"colonists\":\"Ali\"}", "missing argument(s): drafted")]
    [TestCase("{\"colonists\":\"Ali\",\"drafted\":true,\"queued\":true}", "unknown argument(s): queued. draft accepts: colonists, drafted.")]
    public async Task WrongArgumentsRunNothingAndNameTheProblem(string args, string expected)
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        var script = new ScriptTools(() => registry.Select(ToolPermissions.All));

        string result = await script.RunScript("[{\"tool\":\"draft\",\"args\":" + args + "}]");

        Assert.That(result, Does.StartWith("Error:").And.Contain(expected));
        Assert.That(_world.Colonists[0].Drafted, Is.False);
    }

    [Test]
    public void SubagentsStillGetTheirWholeCategories()
    {
        var registry = new AgentToolRegistry(new FakeGameWorld(), new AgentTranscript());

        IEnumerable<string> names = registry.SelectForSubagent(ToolPermissions.All,
            [ToolCategory.Combat], readOnly: false).Select(t => t.Name);

        Assert.That(names, Does.Contain("draft"));
    }

    [Test]
    public async Task NumbersAndListsForTextArgumentsAreAccepted()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        var script = new ScriptTools(() => registry.Select(ToolPermissions.All));

        string result = await script.RunScript("[{\"tool\":\"draft\",\"args\":{\"colonists\":[101],\"drafted\":true}}]");

        Assert.That(result, Does.Contain("1 ok, 0 failed"));
        Assert.That(_world.Colonists[0].Drafted, Is.True);
    }

    private ScriptTools NewScript(ToolOutputStore outputs = null)
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());
        return new ScriptTools(() => registry.Select(ToolPermissions.All), outputs);
    }

    [Test]
    public async Task RunScriptAcceptsStepsAsAJsonArray()
    {
        var steps = System.Text.Json.JsonDocument.Parse("[{\"tool\":\"draft\",\"args\":{\"colonists\":\"Ali\",\"drafted\":true}}]").RootElement;
        var client = new ScriptedChatClient().CallTool(ScriptTools.ToolName, new { steps }).Reply("Drafted.");
        ColonyAgentSession session = NewSession(client, ToolPermissions.All);

        await session.SendAsync("draft Ali");

        Assert.That(_world.Colonists[0].Drafted, Is.True);
    }

    [TestCase("set_work_priorities", "assignments", "[\"Ali:Doctor=1\",\"Bob:Hauling=2\"]", "Ali:Doctor=1; Bob:Hauling=2")]
    [TestCase("draft", "colonists", "[101,\"Bob\"]", "101, Bob")]
    [TestCase("mcp_call_tool", "args", "{\"url\":\"https://example.com\"}", "{\"url\":\"https://example.com\"}")]
    public void StructuredValuesBecomeTheTextFormatTheArgumentExpects(string tool, string name, string json, string expected)
    {
        Assert.That(Normalized(tool, name, json, out string error), Is.EqualTo(expected));
        Assert.That(error, Is.Null);
    }

    [Test]
    public void ListForFreeTextIsRejectedInsteadOfJoinedWithCommas()
    {
        Normalized("file_memory_write", "content", "[\"a\",\"b\"]", out string error);
        Assert.That(error, Does.Contain("content must be plain text"));
    }

    private object Normalized(string tool, string name, string json, out string error)
    {
        var function = (AIFunction)new AgentToolRegistry(_world, new AgentTranscript()).Select(ToolPermissions.All).Single(t => t.Name == tool);
        var arguments = new Dictionary<string, object>(System.StringComparer.Ordinal);
        foreach (System.Text.Json.JsonProperty property in function.JsonSchema.GetProperty("properties").EnumerateObject())
            arguments[property.Name] = System.Text.Json.JsonDocument.Parse(property.Value.GetRawText().Contains("integer", System.StringComparison.Ordinal) ? "1" : "\"x\"").RootElement;
        arguments[name] = System.Text.Json.JsonDocument.Parse(json).RootElement;
        error = LoggingAIFunction.ValidateArguments(function, arguments);
        return arguments[name];
    }

    [Test]
    public async Task LongOutputOfASingleStepIsTruncatedOnlyOnce()
    {
        var outputs = new ToolOutputStore();
        var inner = AIFunctionFactory.Create(() => new string('a', 50000), "long_query");
        var logged = new LoggingAIFunction(inner, new AgentTranscript(), _world, ToolCategory.Observe, ToolRisk.Query, null, null, outputs);
        var script = new ScriptTools(() => [logged], outputs);

        string result = await script.RunScript("[{\"tool\":\"long_query\"}]");

        Assert.That(System.Text.RegularExpressions.Regex.Count(result, "characters omitted"), Is.EqualTo(1));
        Assert.That(result, Does.Contain("42000 characters omitted"), "指向的完整輸出必須是原文，不是已截斷的版本");
    }
}
