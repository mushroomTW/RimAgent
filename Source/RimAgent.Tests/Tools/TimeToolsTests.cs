using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

/// <summary>時間類別（time issue 01）：查詢流速、切換暫停與加速。</summary>
[TestFixture]
public class TimeToolsTests
{
    private FakeGameWorld _world;
    private TimeTools _tools;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _tools = new TimeTools(_world);
    }

    [Test]
    public async Task WaitLetsTimePassAndReturnsTheOverview()
    {
        string text = await _tools.WaitForTime(6, CancellationToken.None);

        Assert.That(text, Does.StartWith("Waited 6 in-game hour(s).").And.Contain("Colony: New Arrivals"));
        Assert.That(_world.TicksGame, Is.EqualTo(6 * 2500));
    }

    /// <summary>回歸：發電機與冷氣被砸毀，遊戲沒有信件或警示，將近六天才發現。</summary>
    [Test]
    public async Task WaitListsBuildingsLostMeanwhile()
    {
        _world.LostBuildings.Add(new PlacedBuilding("old door", 1, 1));
        _world.EventAtTick = 3000;
        _world.OnEvent = () =>
        {
            _world.LostBuildings.Add(new PlacedBuilding("cooler", 7, 8));
            for (int x = 0; x < 9; x++) _world.LostBuildings.Add(new PlacedBuilding("wall", x, 5));
        };

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.Contain("Buildings destroyed while waiting: cooler (7,8); wall x9 (0,5) (1,5) (2,5) (3,5) (4,5) +4 more\n"));
        Assert.That(text, Does.Not.Contain("old door"));
    }

    /// <summary>襲擊信件常讓遊戲在第一段等待裡就自動暫停，這段期間的損失也要說。</summary>
    [Test]
    public async Task WaitInterruptedInTheFirstChunkStillListsLosses()
    {
        _world.EventAtTick = 100;
        _world.OnEvent = () =>
        {
            _world.LostBuildings.Add(new PlacedBuilding("cooler", 7, 8));
            _world.Paused = true;
        };

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("Error:").And.Contain("Buildings destroyed while waiting: cooler (7,8)"));
    }

    [Test]
    public async Task WaitWithoutLossesDoesNotMentionBuildings()
    {
        Assert.That(await _tools.WaitForTime(1, CancellationToken.None), Does.Not.Contain("destroyed"));
    }

    [TestCase(0)]
    [TestCase(25)]
    public async Task WaitRejectsHoursOutOfRange(int hours)
    {
        Assert.That(await _tools.WaitForTime(hours, CancellationToken.None), Does.StartWith("Error:").And.Contain("1-24"));
        Assert.That(_world.TicksGame, Is.Zero);
    }

    [Test]
    public async Task WaitWhilePausedIsAnError()
    {
        _world.Paused = true;

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("Error:").And.Contain("paused").And.Contain("set_time_speed"));
    }

    [Test]
    public async Task WaitStopsEarlyWhenHostilesAppear()
    {
        _world.EventAtTick = 3000;
        _world.OnEvent = () => _world.Overview.HostileCount = 5;

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("new hostiles appeared"));
        Assert.That(_world.TicksGame, Is.LessThan(12 * 2500));
    }

    /// <summary>回歸：玩家在長等待中插話，模型要等到整段等完才看得到，看起來像 agent 沒反應。</summary>
    [Test]
    public async Task WaitStopsEarlyWhenThePlayerInterjects()
    {
        var interjections = new PlayerInterjections();
        interjections.Open();
        var tools = new TimeTools(_world, interjections: interjections);
        _world.EventAtTick = 3000;
        _world.OnEvent = () => interjections.TryAdd("請使用模塊化房間");

        string text = await tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("the player sent a message"));
        Assert.That(_world.TicksGame, Is.LessThan(12 * 2500));
        // 等待只負責提早回來；話本身留給工具包裝層附在結果後面送出。
        Assert.That(interjections.HasPending, Is.True);
    }

    /// <summary>回歸：子代理拿不到插話，它的等待不能因此提早結束，否則每次只等 0.1 小時就被打斷。</summary>
    [Test]
    public async Task SubagentWaitIgnoresThePlayersMessage()
    {
        var interjections = new PlayerInterjections();
        interjections.Open();
        interjections.TryAdd("請使用模塊化房間");
        var transcript = new AgentTranscript();
        var tools = new TimeTools(_world, interjections: interjections, transcript: transcript);
        transcript.SwapCurrentAgent("scout");

        string text = await tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("Waited 2 in-game hour(s)."));
    }

    [Test]
    public async Task WaitStopsEarlyWhenAColonistGoesDown()
    {
        _world.EventAtTick = 3000;
        _world.OnEvent = () => _world.MedicalEmergencies.Add(101);

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("colonist went down or started bleeding"));
        Assert.That(_world.TicksGame, Is.LessThan(12 * 2500));
    }

    [Test]
    public async Task WaitStopsWhenANewColonistGoesDownEvenIfAnotherRecovered()
    {
        // 開始時 101、102 倒地；102 恢復的同時 103 倒下，人數仍是 2，但 103 是新的急診。
        _world.MedicalEmergencies = [101, 102];
        _world.EventAtTick = 3000;
        _world.OnEvent = () => _world.MedicalEmergencies = [101, 103];

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("colonist went down"));
        Assert.That(_world.TicksGame, Is.LessThan(12 * 2500));
    }

    [Test]
    public async Task WaitStopsWhenARecoveredColonistGoesDownAgain()
    {
        _world.MedicalEmergencies = [101];
        _world.EventAtTick = 1000;
        _world.OnEvent = () =>
        {
            _world.MedicalEmergencies = [];
            _world.EventAtTick = 3000;
            _world.OnEvent = () => _world.MedicalEmergencies = [101];
        };

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("colonist went down"));
    }

    [Test]
    public async Task WaitStopsEarlyWhenAFireStarts()
    {
        _world.EventAtTick = 3000;
        _world.OnEvent = () => _world.FireCount = 2;

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("fire started"));
        Assert.That(_world.TicksGame, Is.LessThan(12 * 2500));
    }

    [Test]
    public async Task WaitKeepsGoingForEmergenciesThatWereAlreadyThere()
    {
        // 和敵人同一規則：只看「變多」。模型開始等的時候就知道的狀況不該讓它一直提早回來。
        _world.MedicalEmergencies = [101];
        _world.FireCount = 1;

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("Waited 2 in-game hour(s)."));
        Assert.That(_world.TicksGame, Is.EqualTo(2 * 2500));
    }

    [Test]
    public async Task WaitReturnsImmediatelyWhenTrackedOrdersAlreadyFinished()
    {
        _world.OrderedJobStatus = new OrderedJobWaitStatus
        {
            HasTracked = true,
            ActiveCount = 0,
            FinishedSummary = ["Toe: standing"]
        };

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("No need to wait (0 of 2 in-game hour(s)): all ordered jobs finished (Toe: standing)."));
        Assert.That(_world.TicksGame, Is.Zero);
        Assert.That(_world.TrackedOrderedJobsCleared, Is.EqualTo(1));
    }

    [Test]
    public async Task WaitStopsEarlyWhenTrackedOrdersFinishMidWait()
    {
        _world.OrderedJobStatus = new OrderedJobWaitStatus { HasTracked = true, ActiveCount = 2 };
        _world.EventAtTick = 1000;
        _world.OnEvent = () => _world.OrderedJobStatus = new OrderedJobWaitStatus
        {
            HasTracked = true,
            ActiveCount = 0,
            FinishedSummary = ["Toe: idle", "Fiona: idle"]
        };

        string text = await _tools.WaitForTime(4, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("all ordered jobs finished (Toe: idle; Fiona: idle)"));
        Assert.That(_world.TicksGame, Is.EqualTo(1000));
        Assert.That(_world.TrackedOrderedJobsCleared, Is.EqualTo(1));
    }

    [Test]
    public async Task WaitKeepsGoingWhileAnyQueuedOrderIsStillActive()
    {
        _world.OrderedJobStatus = new OrderedJobWaitStatus { HasTracked = true, ActiveCount = 2 };
        _world.EventAtTick = 1000;
        _world.OnEvent = () => _world.OrderedJobStatus = new OrderedJobWaitStatus { HasTracked = true, ActiveCount = 1 };

        string text = await _tools.WaitForTime(2, CancellationToken.None);

        Assert.That(text, Does.StartWith("Waited 2 in-game hour(s)."));
        Assert.That(_world.TicksGame, Is.EqualTo(2 * 2500));
    }

    [Test]
    public async Task WaitStopsEarlyForNewImportantLetterAndIgnoresExistingOnes()
    {
        _world.ImportantLetters.Add(new ImportantLetterInfo { Id = 1, Label = "Old letter" });
        _world.EventAtTick = 1500;
        _world.OnEvent = () => _world.ImportantLetters.Add(new ImportantLetterInfo { Id = 2, Label = "Blight" });

        string text = await _tools.WaitForTime(6, CancellationToken.None);

        Assert.That(text, Does.StartWith("Stopped waiting after about").And.Contain("new letter: Blight"));
        Assert.That(text, Does.Not.Contain("Old letter"));
        Assert.That(_world.TicksGame, Is.EqualTo(1500));
    }

    [Test]
    public async Task SubagentWaitDoesNotClearMainAgentTrackedOrders()
    {
        var transcript = new AgentTranscript();
        var tools = new TimeTools(_world, transcript: transcript);
        transcript.SwapCurrentAgent("scout");
        _world.OrderedJobStatus = new OrderedJobWaitStatus { HasTracked = true, ActiveCount = 1 };

        string text = await tools.WaitForTime(1, CancellationToken.None);

        Assert.That(text, Does.StartWith("Waited 1 in-game hour(s)."));
        Assert.That(_world.TrackedOrderedJobsCleared, Is.Zero);
    }

    [Test]
    public async Task WaitStopsEarlyWhenTheGameGetsPaused()
    {
        _world.EventAtTick = 5000;
        _world.OnEvent = () => _world.Paused = true;

        string text = await _tools.WaitForTime(12, CancellationToken.None);

        // 暫停發生在第 20 段途中：只算完整跑完的 19 段（4750 tick）。
        Assert.That(text, Does.StartWith("Stopped waiting after about 1.9 of 12").And.Contain("paused"));
    }

    [Test]
    public async Task GameErrorsLoggedWhileWaitingAreNotBlamedOnTheWait()
    {
        var client = new ScriptedChatClient();
        client.CallTool("wait_for_time", new { hours = 2 }).Reply("done.");
        _world.EventAtTick = 1000;
        _world.OnEvent = () => _world.PendingGameErrors.Add("SomeOtherMod exploded");
        var session = new ColonyAgentSession(client, _world, () => ToolPermissions.For(ToolCategory.Time), 8);

        await session.SendAsync("wait two hours");

        TranscriptEntry tool = session.Transcript.Snapshot().Single(e => e.Kind == TranscriptKind.Tool);
        Assert.That(tool.Result, Does.Not.Contain("Game errors").And.Not.Contain("exploded"));
    }

    [Test]
    public async Task WaitInvalidatesTheQueryCacheSoLaterQueriesSeeNewState()
    {
        var client = new ScriptedChatClient();
        client.CallTool("get_colony_overview", new { })
              .CallTool("wait_for_time", new { hours = 1 })
              .CallTool("get_colony_overview", new { })
              .Reply("done.");
        _world.EventAtTick = 2500;
        _world.OnEvent = () => _world.Overview.Hour = 15;
        var session = new ColonyAgentSession(client, _world, () => ToolPermissions.For(ToolCategory.Observe, ToolCategory.Time), 8, () => AgentMode.Autonomous);

        await session.SendAsync("wait an hour");

        System.Collections.Generic.List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
        Assert.That(tools.Select(t => t.ToolName), Is.EqualTo(["get_colony_overview", "wait_for_time", "get_colony_overview"]));
        Assert.That(tools.TrueForAll(t => !t.Failed), Is.True);
        Assert.That(tools[0].Result, Does.Contain("14:00"));
        Assert.That(tools[2].Result, Does.Contain("15:00"), "等待後的查詢不吃等待前的快取");
    }

    [Test]
    public void TimePermissionOffUntilGrantedButSettingsDefaultOn()
    {
        Assert.That(new ToolPermissions().Allows(ToolCategory.Time), Is.False);
        Assert.That(new RimAgentSettings().ToPermissions().Allows(ToolCategory.Time), Is.True, "設定頁預設全開");
    }

    [Test]
    public void RegistryGatesTheTimeToolsByPermission()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());

        Assert.That(registry.Select(ToolPermissions.For(ToolCategory.Time)).OfType<AIFunction>().Count(t => t.Name == "set_time_speed"), Is.EqualTo(1));
        Assert.That(registry.Select(new ToolPermissions()).OfType<AIFunction>().Any(t => t.Name == "set_time_speed"), Is.False);
    }

    [Test]
    public void OverviewReportsCurrentTimeSpeed()
    {
        string text = new ObserveTools(_world).GetColonyOverview();

        Assert.That(text, Does.Contain("Time speed: ").And.Contain("(Normal)"));
    }

    [TestCase("Paused", "Paused")]
    [TestCase("暫停", "Paused")]
    [TestCase("fast", "Fast")]
    [TestCase("超快", "Superfast")]
    public void SetTimeSpeedSwitchesSpeed(string input, string expected)
    {
        string text = _tools.SetTimeSpeed(input);

        Assert.That(text, Does.StartWith("Time speed").And.Contain(expected));
        Assert.That(_world.CurrentTimeSpeed, Is.EqualTo(expected));
    }

    [Test]
    public void UnknownSpeedReportsError()
    {
        string text = _tools.SetTimeSpeed("lightspeed");

        Assert.That(text, Does.StartWith("Error:"));
        Assert.That(_world.CurrentTimeSpeed, Is.EqualTo("Normal"));
    }

    [Test]
    public void UltrafastIsRejectedUnlessAvailableInWorld()
    {
        string rejected = _tools.SetTimeSpeed("Ultrafast");

        Assert.That(rejected, Does.StartWith("Error:"));
        Assert.That(_world.CurrentTimeSpeed, Is.EqualTo("Normal"));
    }

    [TestCase("Ultrafast")]
    [TestCase("4x")]
    [TestCase("極速")]
    public void UltrafastSucceedsWhenAvailableInWorld(string input)
    {
        _world.TimeSpeeds = TimeSpeedDirectory.WithUltrafast;

        string text = _tools.SetTimeSpeed(input);

        Assert.That(text, Does.StartWith("Time speed").And.Contain("Ultrafast"));
        Assert.That(_world.CurrentTimeSpeed, Is.EqualTo("Ultrafast"));
    }

    [Test]
    public async Task SetTimeSpeedIsLoggedAsAToolCall()
    {
        var client = new ScriptedChatClient();
        client.CallTool("set_time_speed", new { speed = "Paused" }).Reply("Done.");
        var session = new ColonyAgentSession(client, _world, () => ToolPermissions.For(ToolCategory.Observe, ToolCategory.Time), 8);

        await session.SendAsync("先暫停遊戲");

        TranscriptEntry tool = session.Transcript.Snapshot().Single(e => e.Kind == TranscriptKind.Tool);
        Assert.That(tool.ToolName, Is.EqualTo("set_time_speed"));
        Assert.That(tool.ToolCategory, Is.EqualTo(ToolCategory.Time));
        Assert.That(tool.Result, Does.Contain("Paused"));
    }
}
