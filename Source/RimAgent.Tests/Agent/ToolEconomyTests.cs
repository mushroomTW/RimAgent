using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class ToolUsageStatsTests
{
    private static TranscriptEntry Tool(string name, bool failed = false, string result = "ok", string args = "{}", bool cancelled = false,
        ToolCategory category = ToolCategory.Observe, string agent = "") => new()
    {
        Kind = TranscriptKind.Tool,
        ToolName = name,
        Failed = failed,
        Cancelled = cancelled,
        Result = failed ? ToolText.Error(result) : result,
        Arguments = args,
        ToolCategory = category,
        Agent = agent,
    };

    [Test]
    public void CountsCallsFailuresAndCancellationsPerTool()
    {
        var stats = new ToolUsageStats(path: null);

        stats.Record([Tool("lookup_def"), Tool("lookup_def", failed: true), Tool("build", cancelled: true)]);

        Assert.That(stats.Instructions, Is.EqualTo(1));
        Assert.That(stats.Counter("lookup_def").Calls, Is.EqualTo(2));
        Assert.That(stats.Counter("lookup_def").Failures, Is.EqualTo(1));
        Assert.That(stats.Counter("build").Cancellations, Is.EqualTo(1));
    }

    [Test]
    public void SavedFileKeepsChineseAndSymbolsReadable()
    {
        string path = Path.Combine(Path.GetTempPath(), "rimagent-usage-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new ToolUsageStats(path).Record([Tool("build", failed: true, result: "木牆+門放不下"), Tool("build", args: "{\"x\":1}")]);
            string json = File.ReadAllText(path);
            Assert.That(json, Does.Contain("木牆+門放不下").And.Not.Contain("\\u"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void PersistsAcrossInstances()
    {
        string path = Path.Combine(Path.GetTempPath(), "rimagent-usage-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new ToolUsageStats(path).Record([Tool("get_colonists")]);
            Assert.That(new ToolUsageStats(path).Counter("get_colonists").Calls, Is.EqualTo(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void FailureFixedLaterBecomesALessonAfterThreeInstructions()
    {
        var stats = new ToolUsageStats(path: null);
        TranscriptEntry[] instruction =
        [
            Tool("lookup_def", failed: true, result: "no def named 'Wall 3'", args: "{\"name\":\"Wall\"}"),
            Tool("lookup_def", args: "{\"name\":\"Wall\",\"type\":\"ThingDef\"}"),
        ];
        for (int i = 0; i < ToolUsageStats.LessonConfirmations - 1; i++) stats.Record(instruction);
        Assert.That(stats.LessonsPrompt(), Is.Null);

        stats.Record(instruction);

        string prompt = stats.LessonsPrompt();
        Assert.That(prompt, Does.Contain("lookup_def"));
        Assert.That(prompt, Does.Contain("no def named 'Wall #'"));
        Assert.That(prompt, Does.Contain("\"type\":\"ThingDef\""));
    }

    [Test]
    public void FailureWithoutLaterSuccessIsNotALesson()
    {
        var stats = new ToolUsageStats(path: null);
        for (int i = 0; i < 5; i++) stats.Record([Tool("build", failed: true, result: "blocked")]);
        Assert.That(stats.LessonsPrompt(), Is.Null);
    }

    [Test]
    public void LessonIsRetiredWhenTheFailureKeepsHappening()
    {
        var stats = new ToolUsageStats(path: null);
        TranscriptEntry[] learned = [Tool("lookup_def", failed: true, result: "bad"), Tool("lookup_def")];
        for (int i = 0; i < ToolUsageStats.LessonConfirmations; i++) stats.Record(learned);
        Assert.That(stats.LessonsPrompt(), Is.Not.Null);

        for (int i = 0; i < ToolUsageStats.LessonRetireRecurrences; i++) stats.Record([Tool("lookup_def", failed: true, result: "bad")]);

        Assert.That(stats.LessonsPrompt(), Is.Null);
    }

    [Test]
    public void LessonsAboutTheRemovedPackLoaderAreDroppedOnLoad()
    {
        string path = Path.Combine(Path.GetTempPath(), "rimagent-usage-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var old = new ToolUsageStats(path);
            TranscriptEntry[] loader = [Tool("load_toolpack", failed: true, result: "unknown pack"), Tool("load_toolpack")];
            TranscriptEntry[] lookup = [Tool("lookup_def", failed: true, result: "bad"), Tool("lookup_def")];
            for (int i = 0; i < ToolUsageStats.LessonConfirmations; i++) old.Record([.. loader, .. lookup]);

            Assert.That(new ToolUsageStats(path).LessonsPrompt(), Does.Contain("lookup_def").And.Not.Contain("load_toolpack"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void SubagentFailuresAreNotLessons()
    {
        var stats = new ToolUsageStats(path: null);
        TranscriptEntry[] sub = [Tool("lookup_def", failed: true, result: "bad", agent: "scout"), Tool("lookup_def", agent: "scout")];
        for (int i = 0; i < 4; i++) stats.Record(sub);
        Assert.That(stats.LessonsPrompt(), Is.Null);
    }
}

[TestFixture]
public class FailureLoopGuardTests
{
    private readonly List<string> _notices = [];

    private FailureLoopGuard Guard() => new(_notices.Add);

    [SetUp]
    public void Clear() => _notices.Clear();

    [Test]
    public void RedirectsOnceAtTheThreshold()
    {
        FailureLoopGuard guard = Guard();
        guard.Reset();

        string[] notes = new string[FailureLoopGuard.Threshold * 2];
        for (int i = 0; i < notes.Length; i++) notes[i] = guard.Observe("build", ToolText.Error("cell (" + i.ToString(CultureInfo.InvariantCulture) + ", 4) is blocked"));

        Assert.That(notes.Take(FailureLoopGuard.Threshold - 1), Is.All.Null);
        Assert.That(notes[FailureLoopGuard.Threshold - 1], Does.Contain("<loop_guard>"));
        Assert.That(notes.Skip(FailureLoopGuard.Threshold), Is.All.Null, "at most one redirect per instruction");
        Assert.That(_notices, Has.Count.EqualTo(1), "still stuck after the redirect: tell the player");
    }

    [Test]
    public void RedirectsWithoutAskingTheDecisionModel()
    {
        var guard = Guard();
        guard.Reset();
        string note = null;
        for (int i = 0; i < FailureLoopGuard.Threshold; i++) note = guard.Observe("build", ToolText.Error("blocked"));
        Assert.That(note, Does.Contain("<loop_guard>"));
    }

    [Test]
    public void DifferentErrorsAndSuccessesDoNotCount()
    {
        FailureLoopGuard guard = Guard();
        guard.Reset();
        string[] results = [ToolText.Error("blocked"), "ok", ToolText.Error("no material"), ToolText.Error("blocked"), "ok"];
        foreach (string r in results) Assert.That(guard.Observe("build", r), Is.Null);
    }

    [Test]
    public void ResetStartsANewInstruction()
    {
        FailureLoopGuard guard = Guard();
        guard.Reset();
        for (int i = 0; i < FailureLoopGuard.Threshold - 1; i++) guard.Observe("build", ToolText.Error("blocked"));
        guard.Reset();
        Assert.That(guard.Observe("build", ToolText.Error("blocked")), Is.Null);
    }

    [Test]
    public async Task LoggingFunctionAppendsTheRedirectToTheMainAgentsToolResult()
    {
        var guard = Guard();
        guard.Reset();
        AIFunction inner = AIFunctionFactory.Create(() => ToolText.Error("blocked"), "build");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null, loopGuard: guard);

        object last = null;
        for (int i = 0; i < FailureLoopGuard.Threshold; i++) last = await tool.InvokeAsync([]);

        Assert.That(last?.ToString(), Does.StartWith(ToolText.ErrorPrefix + "blocked"));
        Assert.That(last?.ToString(), Does.Contain("<loop_guard>"));
    }

    [Test]
    public async Task RectangleStartAcceptsNumberedNames()
    {
        AIFunction inner = AIFunctionFactory.Create((int x, int z, int x2 = -1) => string.Create(CultureInfo.InvariantCulture, $"{x},{z},{x2}"), "place_blueprint");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);
        object result = await tool.InvokeAsync(new AIFunctionArguments { ["x1"] = 110, ["z1"] = 111, ["x2"] = 119 });
        Assert.That(result.ToString(), Is.EqualTo("110,111,119"));

        inner = AIFunctionFactory.Create((int x1, int z1) => string.Create(CultureInfo.InvariantCulture, $"{x1},{z1}"), "inspect_area");
        tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);
        Assert.That((await tool.InvokeAsync(new AIFunctionArguments { ["x"] = 1, ["z"] = 2 })).ToString(), Is.EqualTo("1,2"));
    }

    [Test]
    public async Task MissingArgumentsAreAllNamedInsteadOfThrowing()
    {
        AIFunction inner = AIFunctionFactory.Create((string caravan, string option, string note = "") => caravan + option + note, "send_caravan");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);
        object result = await tool.InvokeAsync(new AIFunctionArguments());
        Assert.That(result.ToString(), Does.StartWith("Error: missing argument(s): caravan, option."));
    }
    [Test]
    public async Task StructureForPlainTextIsNamedBeforeAskingForConfirmation()
    {
        bool ran = false;
        AIFunction inner = AIFunctionFactory.Create((string content) => { ran = true; return content; }, "write_note");
        var gate = new ConfirmationGate(() => AgentMode.Confirm);
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Confirm, gate);
        System.Text.Json.JsonElement list = System.Text.Json.JsonDocument.Parse("[\"a\",\"b\"]").RootElement;

        object result = await tool.InvokeAsync(new AIFunctionArguments { ["content"] = list });

        Assert.That(result.ToString(), Does.StartWith("Error: content must be plain text"));
        Assert.That(ran, Is.False);
    }

    [Test]
    public async Task IdArgumentWrittenAsListedTextIsReadAsANumber()
    {
        AIFunction inner = AIFunctionFactory.Create((int table, int bill) => string.Create(CultureInfo.InvariantCulture, $"{table},{bill}"), "delete_bill");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);

        object result = await tool.InvokeAsync(new AIFunctionArguments { ["table"] = JsonSerializer.SerializeToElement("[17587]"), ["bill"] = "#2" });

        Assert.That(result.ToString(), Is.EqualTo("17587,2"));
    }

    [Test]
    public async Task TextForANumberArgumentNamesTheArgument()
    {
        AIFunction inner = AIFunctionFactory.Create((int table, int bill) => string.Create(CultureInfo.InvariantCulture, $"{table},{bill}"), "delete_bill");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);

        object result = await tool.InvokeAsync(new AIFunctionArguments { ["table"] = 1, ["bill"] = JsonSerializer.SerializeToElement("烹饪简单食物") });

        Assert.That(result.ToString(), Does.StartWith("Error: bill must be a number").And.Contain("烹饪简单食物"));
    }

    [Test]
    public async Task DecimalAndNullableNumberArgumentsWrittenAsTextAreConverted()
    {
        AIFunction inner = AIFunctionFactory.Create((double rate, int? limit) => string.Create(CultureInfo.InvariantCulture, $"{rate},{limit}"), "set_rate");
        var tool = new LoggingAIFunction(inner, new AgentTranscript(), new FakeGameWorld(), ToolCategory.Observe, ToolRisk.Query, gate: null);

        object result = await tool.InvokeAsync(new AIFunctionArguments { ["rate"] = JsonSerializer.SerializeToElement("0.5"), ["limit"] = "[3]" });

        Assert.That(result.ToString(), Is.EqualTo("0.5,3"));
    }
}
