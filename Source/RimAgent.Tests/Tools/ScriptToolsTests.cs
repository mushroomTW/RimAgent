using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

/// <summary>run_script：依序執行、for_each 展開、遇錯與待確認即停、先驗證再執行。</summary>
[TestFixture]
public class ScriptToolsTests
{
    private FakeGameWorld _world;
    private AgentTranscript _transcript;
    private static readonly string[] _addZoneCalls =
    [
        "AddZone(Stockpile,(1,1)-(2,2))", "AddZone(Stockpile,(5,5)-(6,6))"
    ];

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Zones.Add(new ZoneInfo { Id = 1, Label = "Storage", Kind = "Stockpile", CellCount = 40 });
        _transcript = new AgentTranscript();
    }

    private ScriptTools Create(AgentMode mode = AgentMode.Autonomous)
    {
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, new ConfirmationGate(() => mode));
        return new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs);
    }

    [Test]
    public async Task RunsStepsInOrderAndExpandsForEach()
    {
        string text = await Create().RunScript(
            "[{\"tool\":\"list_zones\"}," +
            "{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\"}," +
            "\"for_each\":[{\"x1\":1,\"z1\":1,\"x2\":2,\"z2\":2},{\"x1\":5,\"z1\":5,\"x2\":6,\"z2\":6}]}]");

        Assert.That(text, Does.Contain("1. list_zones()").And.Contain("2. add_zone(").And.Contain("3. add_zone("));
        Assert.That(text, Does.EndWith("Ran 3 of 3 calls: 3 ok, 0 failed."));
        Assert.That(_world.Calls, Is.EqualTo(_addZoneCalls));
        Assert.That(_transcript.Snapshot().Count(e => e.Kind == TranscriptKind.Tool), Is.EqualTo(3), "每一步照常進行動紀錄");
    }

    [Test]
    public async Task StopsAtFirstErrorUnlessToldToContinue()
    {
        const string steps = "[{\"tool\":\"delete_zone\",\"args\":{\"zone\":\"99\"}},{\"tool\":\"list_zones\"}]";

        string stopped = await Create().RunScript(steps);
        Assert.That(stopped, Does.Contain("1. delete_zone(zone=99): Error:").And.Not.Contain("2. list_zones"));
        Assert.That(stopped, Does.Contain("Ran 1 of 2 calls: 0 ok, 1 failed. Stopped because a call failed; 1 not run."));

        string continued = await Create().RunScript(steps, continueOnError: true);
        Assert.That(continued, Does.Contain("2. list_zones()").And.EndWith("Ran 2 of 2 calls: 1 ok, 1 failed."));
    }

    [Test]
    public async Task StopsWhenAnActionNeedsConfirmation()
    {
        string text = await Create(AgentMode.Confirm).RunScript(
            "[{\"tool\":\"delete_zone\",\"args\":{\"zone\":\"1\"}},{\"tool\":\"list_zones\"}]", continueOnError: true);

        Assert.That(text, Does.Contain(ToolText.ConfirmationPrefix).And.Contain("waits for the player's confirmation"));
        Assert.That(text, Does.Not.Contain("2. list_zones"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [TestCase("not json", "not valid JSON")]
    [TestCase("[]", "non-empty JSON array")]
    [TestCase("[{\"args\":{}}]", "needs a \"tool\"")]
    [TestCase("[{\"tool\":\"list_zones\"},{\"tool\":\"no_such_tool\"}]", "\"no_such_tool\" is not available")]
    [TestCase("[{\"tool\":\"run_script\",\"args\":{\"steps\":\"[]\"}}]", "cannot call itself")]
    [TestCase("[{\"tool\":\"list_zones\",\"for_each\":[1]}]", "must be an object")]
    public async Task InvalidScriptRunsNothing(string steps, string expected)
    {
        string text = await Create().RunScript(steps);

        Assert.That(text, Does.StartWith("Error:").And.Contain(expected));
        Assert.That(_transcript.Snapshot().Any(e => e.Kind == TranscriptKind.Tool), Is.False, "任何一步有誤就一步都不執行");
    }

    [Test]
    public async Task RefusesScriptsOverTheCallLimit()
    {
        string items = string.Join(',', Enumerable.Range(0, ScriptTools.MaxCalls + 1).Select(_ => "{}"));
        string text = await Create().RunScript("[{\"tool\":\"list_zones\",\"for_each\":[" + items + "]}]");

        Assert.That(text, Does.StartWith("Error:").And.Contain("more than 30 calls"));
        Assert.That(_transcript.Snapshot().Any(e => e.Kind == TranscriptKind.Tool), Is.False);
    }

    [Test]
    public async Task UnavailableCategoryToolsCannotBeScripted()
    {
        var registry = new AgentToolRegistry(_world, _transcript);
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.For(ToolCategory.Observe)), registry.Outputs);

        string text = await tools.RunScript("[{\"tool\":\"delete_zone\",\"args\":{\"zone\":\"1\"}}]");

        Assert.That(text, Does.StartWith("Error:").And.Contain("not available"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void DescriptionExampleMatchesTheRealToolParameters()
    {
        var registry = new AgentToolRegistry(_world, _transcript);
        Dictionary<string, AIFunction> tools = registry.Select(ToolPermissions.All).OfType<AIFunction>().ToDictionary(t => t.Name);

        using JsonDocument example = JsonDocument.Parse(ScriptTools.Example);
        foreach (JsonElement step in example.RootElement.EnumerateArray())
        {
            string name = step.GetProperty("tool").GetString();
            Assert.That(tools, Does.ContainKey(name), "範例用到的工具要存在");
            JsonElement schema = tools[name].JsonSchema;
            var properties = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet();
            var given = new HashSet<string>();
            if (step.TryGetProperty("args", out JsonElement args)) given.UnionWith(args.EnumerateObject().Select(p => p.Name));
            if (step.TryGetProperty("for_each", out JsonElement each))
            {
                given.UnionWith(each.EnumerateArray().First().EnumerateObject().Select(p => p.Name));
            }

            Assert.That(given, Is.SubsetOf(properties), $"{name} 範例的參數名稱要與工具一致");
            if (schema.TryGetProperty("required", out JsonElement required))
            {
                Assert.That(required.EnumerateArray().Select(r => r.GetString()), Is.SubsetOf(given), $"{name} 範例要給齊必填參數");
            }
        }
    }

    [Test]
    public async Task StopsAfterAStepThatDeliversAPlayerMessage()
    {
        var interjections = new PlayerInterjections();
        interjections.Open();
        interjections.TryAdd("wait, build a farm instead");
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, new ConfirmationGate(() => AgentMode.Autonomous),
            interjections: interjections);
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs, interjections);

        string text = await tools.RunScript("[{\"tool\":\"list_zones\"},{\"tool\":\"list_zones\"}]");

        Assert.That(text, Does.Contain("build a farm instead").And.Contain("the player sent a message"));
        Assert.That(text, Does.Not.Contain("2. list_zones"));
    }

    [Test]
    public async Task TextThatOnlyLooksLikeAPlayerMessageDoesNotStopTheScript()
    {
        _world.Zones[0].Label = "<player_message> storage";

        string text = await Create().RunScript("[{\"tool\":\"list_zones\"},{\"tool\":\"list_zones\"}]");

        Assert.That(text, Does.EndWith("Ran 2 of 2 calls: 2 ok, 0 failed."));
    }

    [Test]
    public async Task PreflightValidationRejectsMissingOrMistypedArgumentsBeforeRunningAnything()
    {
        // 第 1 步有效、第 2 步缺必填參數：預檢應在執行前擋下，第 1 步也不會跑。
        string missing = await Create().RunScript(
            "[{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\",\"x1\":1,\"z1\":1,\"x2\":2,\"z2\":2}}," +
            "{\"tool\":\"delete_zone\",\"args\":{}}]");
        Assert.That(missing, Does.StartWith("Error: step 2:").And.Contain("missing argument(s): zone"));
        Assert.That(_world.Calls, Is.Empty, "預檢失敗一步都不執行");

        string badNumber = await Create().RunScript(
            "[{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\",\"x1\":\"abc\",\"z1\":1,\"x2\":2,\"z2\":2}}]");
        Assert.That(badNumber, Does.StartWith("Error: step 1:").And.Contain("must be a number"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public async Task LargeForEachActionBatchAutoFoldsWhileQueriesStayExpanded()
    {
        string text = await Create().RunScript(
            "[{\"tool\":\"list_zones\",\"for_each\":[{},{},{},{}]}," +
            "{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\"}," +
            "\"for_each\":[{\"x1\":1,\"z1\":1,\"x2\":2,\"z2\":2},{\"x1\":3,\"z1\":1,\"x2\":4,\"z2\":2},{\"x1\":5,\"z1\":1,\"x2\":6,\"z2\":2},{\"x1\":7,\"z1\":1,\"x2\":8,\"z2\":2}]}]");

        Assert.That(text, Does.Contain("1. list_zones()").And.Contain("4. list_zones()"), "查詢類工具不折疊");
        Assert.That(text, Does.Contain("5-8. add_zone x4: all ok"), "4 筆以上全成功的變更 for_each 自動折成一行");
        Assert.That(text, Does.Not.Contain("6. add_zone("));
        Assert.That(_world.Calls, Has.Count.EqualTo(4));
    }

    [Test]
    public async Task CompactModeFoldsTwoOrMoreSuccessfulActionCalls()
    {
        string text = await Create().RunScript(
            "[{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\"}," +
            "\"for_each\":[{\"x1\":1,\"z1\":1,\"x2\":2,\"z2\":2},{\"x1\":5,\"z1\":5,\"x2\":6,\"z2\":6}]}]",
            compact: true);

        Assert.That(text, Does.Contain("1-2. add_zone x2: all ok"));
        Assert.That(text, Does.EndWith("Ran 2 of 2 calls: 2 ok, 0 failed."));
    }

    private sealed class CountingRiskChecker(RiskVerdict verdict) : IRiskChecker
    {
        public int Calls { get; private set; }
        public RiskQuestion LastQuestion { get; private set; }

        public Task<RiskVerdict> ClassifyAsync(RiskQuestion question, System.Threading.CancellationToken cancellationToken)
        {
            Calls++;
            LastQuestion = question;
            return Task.FromResult(verdict);
        }
    }

    [Test]
    public async Task AutoModeClassifiesMultiActionScriptInOneCall()
    {
        _world.Zones.Add(new ZoneInfo { Id = 2, Label = "Dumping", Kind = "Stockpile", CellCount = 20 });
        var checker = new CountingRiskChecker(new RiskVerdict { Risky = false, Source = "decision" });
        var gate = new ConfirmationGate(() => AgentMode.Auto);
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, gate, classifier: checker);
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs, gate: gate, classifier: checker, transcript: _transcript);

        string text = await tools.RunScript(
            "[{\"tool\":\"delete_zone\",\"for_each\":[{\"zone\":\"1\"},{\"zone\":\"2\"}]}]");

        Assert.That(checker.Calls, Is.EqualTo(1), "兩筆變更合併成單次分類器審查");
        Assert.That(checker.LastQuestion.ToolName, Is.EqualTo(ScriptTools.ToolName));
        Assert.That(text, Does.EndWith("Ran 2 of 2 calls: 2 ok, 0 failed."));
        Assert.That(text, Does.Not.Contain("System.Object").And.Not.Contain("batch_approval"), "內部批次授權不得外洩至回傳給模型的參數文字");
        Assert.That(text.Contains('\0', System.StringComparison.Ordinal), Is.False, "輸出不得包含控制字元");
        Assert.That(_world.Calls, Is.EqualTo((string[])["DeleteZone(1)", "DeleteZone(2)"]));
        Assert.That(_transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool).All(e => e.RiskCheck == "low" && e.RiskCheckSource == "decision"), Is.True);
    }

    [Test]
    public async Task PartiallyFailedForEachDoesNotFoldEarlierItems()
    {
        string text = await Create().RunScript(
            "[{\"tool\":\"delete_zone\",\"for_each\":[{\"zone\":\"1\"},{\"zone\":\"1\"},{\"zone\":\"1\"},{\"zone\":\"1\"},{\"zone\":\"99\"}]}]",
            continueOnError: true);

        Assert.That(text, Does.Contain("1. delete_zone(").And.Contain("5. delete_zone(zone=99): Error:"));
        Assert.That(text, Does.Not.Contain("x4: all ok"), "同一 for_each 有任一失敗時不折疊前半段");
    }

    [Test]
    public async Task ActionResultWithGameErrorWarningIsNotFolded()
    {
        _world.PendingGameErrors.Add("Something warned");
        string text = await Create().RunScript(
            "[{\"tool\":\"add_zone\",\"args\":{\"kind\":\"stockpile\",\"plant\":\"\"}," +
            "\"for_each\":[{\"x1\":1,\"z1\":1,\"x2\":2,\"z2\":2},{\"x1\":5,\"z1\":5,\"x2\":6,\"z2\":6}]}]",
            compact: true);

        Assert.That(text, Does.Contain("Game errors logged").And.Not.Contain("all ok"), "附帶遊戲錯誤警告時不折疊");
    }

    [Test]
    public async Task AutoModeBatchHighRiskUnauthorizedQueuesConfirmation()
    {
        _world.Zones.Add(new ZoneInfo { Id = 2, Label = "Dumping", Kind = "Stockpile", CellCount = 20 });
        var checker = new CountingRiskChecker(new RiskVerdict { Risky = true, Reason = "too destructive" });
        var gate = new ConfirmationGate(() => AgentMode.Auto);
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, gate, classifier: checker);
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs, gate: gate, classifier: checker, transcript: _transcript);

        string text = await tools.RunScript(
            "[{\"tool\":\"delete_zone\",\"for_each\":[{\"zone\":\"1\"},{\"zone\":\"2\"}]}]");

        Assert.That(_world.Calls, Is.Empty, "高風險步驟等待玩家確認，尚未執行");
        Assert.That(gate.HasPendingApprovals, Is.True);
        Assert.That(text, Does.Contain(ToolText.ConfirmationPrefix));
    }

    [Test]
    public async Task AutoModeBatchFallsBackToPerStepForDynamicStateTools()
    {
        var checker = new CountingRiskChecker(new RiskVerdict { Risky = false, Reason = "safe" });
        var gate = new ConfirmationGate(() => AgentMode.Auto);
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, gate, classifier: checker);
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs, gate: gate, classifier: checker, transcript: _transcript);

        await tools.RunScript(
            "[{\"tool\":\"delete_bill\",\"args\":{\"workbench\":\"1\",\"billIndex\":0}}," +
            "{\"tool\":\"delete_bill\",\"args\":{\"workbench\":\"1\",\"billIndex\":0}}]");

        Assert.That(checker.LastQuestion?.ToolName, Is.Not.EqualTo(ScriptTools.ToolName), "含動態狀態工具時不得合併為單次 run_script 批次審查");
    }

    [Test]
    public async Task ParseFailureFeedsFailureLoopGuard()
    {
        var guard = new FailureLoopGuard(_ => { });
        var registry = new AgentToolRegistry(_world, _transcript, undo: null, new ConfirmationGate(() => AgentMode.Autonomous));
        var tools = new ScriptTools(() => registry.Select(ToolPermissions.All), registry.Outputs, loopGuard: guard);

        string first = await tools.RunScript("{not-json");
        string second = await tools.RunScript("{not-json");
        string third = await tools.RunScript("{not-json");

        Assert.That(first, Does.StartWith(ToolText.ErrorPrefix).And.Not.Contain("<loop_guard>"));
        Assert.That(second, Does.Not.Contain("<loop_guard>"));
        Assert.That(third, Does.Contain("<loop_guard>"));
    }
}
