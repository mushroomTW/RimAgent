using System.Linq;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class WorkToolsTests
{
    private FakeGameWorld _world;
    private WorkTools _tools;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
        _world.Colonists.Add(FakeGameWorld.MakeColonist(102, "Bob", "", "Jones"));
        _tools = new WorkTools(_world);
    }

    [Test]
    public void SetPriorityChangesWorldAndReportsOldAndNew()
    {
        string text = _tools.SetWorkPriorities("Ali:doctor=1");
        Assert.That(text, Is.EqualTo("Set Ali's doctor priority 3 -> 1."));
        Assert.That(_world.Colonists[0].WorkPriorities.First(w => w.WorkTypeDefName == "Doctor").Priority, Is.EqualTo(1));
        Assert.That(_world.Calls, Does.Contain("SetWorkPriority(101,Doctor,1)"));
    }

    [Test]
    public void SkillNamesFallBackToMatchingWorkTypes()
    {
        // 運行紀錄中模型寫過 Tony:Intellectual=1; Tony:Medicine=2，技能名不是工作類型。
        string text = _tools.SetWorkPriorities("Ali:Medicine=1; Bob:Intellectual=2");

        Assert.That(text, Does.StartWith("Set "));
        Assert.That(_world.Calls, Does.Contain("SetWorkPriority(101,Doctor,1)"));
        Assert.That(_world.Calls, Does.Contain("SetWorkPriority(102,Research,2)"));
    }

    [Test]
    public void SocialSkillNameFallsBackToWardenWorkType()
    {
        _world.WorkTypes = [.. _world.WorkTypes, new Game.DefInfo("Warden", "warden")];
        _world.Colonists[0].WorkPriorities = [.. _world.Colonists[0].WorkPriorities, new Game.WorkPriorityInfo { WorkTypeDefName = "Warden", Label = "warden", Priority = 3 }];
        string text = _tools.SetWorkPriorities("Ali:Social=2");

        Assert.That(text, Does.StartWith("Set "));
        Assert.That(_world.Calls, Does.Contain("SetWorkPriority(101,Warden,2)"));
    }

    [Test]
    public void ZeroingOutCoreWorkTypeForEveryoneAppendsWarning()
    {
        string text = _tools.SetWorkPriorities("Ali:construct=0; Bob:construct=0");

        Assert.That(text, Does.StartWith("Set ").And.Contain("Warning: no colonist is now assigned to construct."));
    }

    [Test]
    public void ZeroingOutCoreWorkTypeForOneColonistDoesNotWarnWhenAnotherCoversIt()
    {
        string text = _tools.SetWorkPriorities("Ali:construct=0");

        Assert.That(text, Is.EqualTo("Set Ali's construct priority 3 -> 0."));
    }

    [Test]
    public void UnknownWorkTypeWithoutSkillAliasStillFails()
    {
        Assert.That(_tools.SetWorkPriorities("Ali:Shooting=1"), Does.StartWith("Error:").And.Contain("work type"));
    }

    [Test]
    public void UnreadablePrioritiesAreNotChangedSoUndoStaysCorrect()
    {
        // 其他模組讓優先級讀不到時記不了原值；照改的話 /undo 會寫回預設的 3。
        _world.Colonists[0].UnreadableParts = [Game.ColonistInfo.WorkPrioritiesPart];

        Assert.That(_tools.SetWorkPriorities("Ali:doctor=1"), Does.StartWith("Error:").And.Contain("could not be read"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void PriorityOutOfRangeIsRejectedWithoutTouchingWorld()
    {
        Assert.That(_tools.SetWorkPriorities("Ali:doctor=5"), Does.StartWith("Error:").And.Contain("0"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void IncapableWorkIsRefused()
    {
        _world.Colonists[1].WorkPriorities.First(w => w.WorkTypeDefName == "Growing").Disabled = true;
        string text = _tools.SetWorkPriorities("Bob:grow=2");
        Assert.That(text, Does.StartWith("Error:").And.Contain("incapable"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void EveryInvalidAssignmentIsReportedInOneError()
    {
        // 運行紀錄 2026-12-19 131410723：一次只回報一項，模型刪一項重送了 7 次。
        _world.Colonists[1].WorkPriorities.First(w => w.WorkTypeDefName == "Growing").Disabled = true;
        _world.Colonists[1].WorkPriorities.First(w => w.WorkTypeDefName == "Cooking").Disabled = true;

        string text = _tools.SetWorkPriorities("Ali:doctor=1; Ali:Juggling=2; Bob:grow=0; Bob:cook=1");

        Assert.That(text, Does.StartWith("Error:").And.Contain("Juggling").And.Contain("grow").And.Contain("cook"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void RepeatedErrorsAreListedOnce()
    {
        string text = _tools.SetWorkPriorities("Zed:doctor=1; Zed:cook=2");

        Assert.That(text.Split("[101]").Length - 1, Is.EqualTo(1));
    }

    [Test]
    public void UnknownColonistListsCandidates()
    {
        Assert.That(_tools.SetWorkPriorities("Zed:doctor=1"), Does.StartWith("Error:").And.Contain("[101]").And.Contain("[102]"));
    }

    [Test]
    public void UnknownWorkTypeIsAnError()
    {
        Assert.That(_tools.SetWorkPriorities("Ali:piloting=1"), Does.StartWith("Error:").And.Contain("work type"));
    }

    [Test]
    public void ListAllShowsEveryColonist()
    {
        string text = _tools.ListWorkPriorities("all");
        Assert.That(text, Does.Contain("[101] Ali: ").And.Contain("[102] Bob: ").And.Contain("doctor=3"));
    }

    [Test]
    public void ScheduleWrapsAroundMidnight()
    {
        string text = _tools.SetSchedule("all", 22, 6, "sleep");
        Assert.That(text, Does.Contain("8 hours").And.Contain("sleep").And.Contain("Ali").And.Contain("Bob"));
        var table = _world.Colonists[0].Timetable;
        Assert.That(table[22], Is.EqualTo("Sleep"));
        Assert.That(table[5], Is.EqualTo("Sleep"));
        Assert.That(table[6], Is.EqualTo("Anything"));
        Assert.That(table[21], Is.EqualTo("Anything"));
        Assert.That(_world.Calls.Count(c => c.StartsWith("SetTimeAssignment(")), Is.EqualTo(16));
    }

    [Test]
    public void ScheduleSameHourIsAnError()
    {
        Assert.That(_tools.SetSchedule("all", 8, 8, "work"), Does.StartWith("Error:"));
        Assert.That(_tools.SetSchedule("all", 8, 25, "work"), Does.StartWith("Error:"));
    }

    [Test]
    public void ScheduleEndingAt24RunsToMidnight()
    {
        string text = _tools.SetSchedule("all", 22, 24, "joy");

        Assert.That(text, Does.Contain("22-23 (2 hours)"));
        Assert.That(_world.Colonists[0].Timetable[23], Is.EqualTo("Joy"));
        Assert.That(_world.Colonists[0].Timetable[0], Is.EqualTo("Anything"));
    }

    [Test]
    public void ScheduleFrom0To24CoversTheWholeDay()
    {
        Assert.That(_tools.SetSchedule("all", 0, 24, "work"), Does.Contain("0-23 (24 hours)"));
        Assert.That(_world.Colonists[0].Timetable, Has.All.EqualTo("Work"));
    }

    [Test]
    public void ScheduleUnknownAssignmentIsAnError()
    {
        Assert.That(_tools.SetSchedule("Ali", 8, 12, "party"), Does.StartWith("Error:").And.Contain("time assignment"));
    }

    [Test]
    public void BlockedPriorityReturnsPreviewWithoutTouchingWorld()
    {
        var gated = new WorkTools(_world, undo: null, new ConfirmationGate(() => AgentMode.Confirm));

        string text = gated.SetWorkPriorities("Ali:doctor=1");

        Assert.That(text, Does.StartWith("Needs confirmation:").And.Contain("Ali's doctor priority 3 -> 1"));
        Assert.That(_world.Calls, Is.Empty);
        Assert.That(_world.Colonists[0].WorkPriorities.First(w => w.WorkTypeDefName == "Doctor").Priority, Is.EqualTo(3));
    }

    [Test]
    public void BlockedScheduleReturnsPreviewWithoutTouchingWorld()
    {
        var gated = new WorkTools(_world, undo: null, new ConfirmationGate(() => AgentMode.Confirm));

        string text = gated.SetSchedule("Ali", 22, 23, "sleep");

        Assert.That(text, Does.StartWith("Needs confirmation:").And.Contain("sleep"));
        Assert.That(_world.Calls, Is.Empty);
    }
}
