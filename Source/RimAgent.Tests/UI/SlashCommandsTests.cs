using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.UI;

namespace RimAgent.Tests;

internal sealed class FakeGoalStore : IGoalStore
{
    private readonly List<string> _goals = [];
    public IReadOnlyList<string> Goals => _goals;
    public bool GoalPaused { get; private set; }
    public GoalPauseReason CurrentGoalPauseReason { get; private set; }
    public int GoalTurns { get; set; }
    public int GoalBlockedTurns { get; set; }
    public int GoalIdleTurns { get; set; }
    public string GoalLastProgress { get; set; }
    public string LastCompletedGoal { get; set; }
    public int MaxGoalChars => 50;

    public bool AddGoal(string goal)
    {
        if (string.IsNullOrWhiteSpace(goal) || goal.Length > MaxGoalChars || _goals.Count >= 2) return false;
        _goals.Add(goal.Trim());
        return true;
    }

    public void RemoveGoalAt(int index) => _goals.RemoveAt(index);

    public bool EditGoalAt(int index, string objective)
    {
        if (index < 0 || index >= _goals.Count || string.IsNullOrWhiteSpace(objective) || objective.Length > MaxGoalChars) return false;
        _goals[index] = objective.Trim();
        return true;
    }

    public void ClearGoals() => _goals.Clear();
    public void PauseGoal() { GoalPaused = true; CurrentGoalPauseReason = GoalPauseReason.User; }
    public void ResumeGoal() { GoalPaused = false; CurrentGoalPauseReason = GoalPauseReason.None; }
}

[TestFixture]
public class SlashCommandsTests
{
    [Test]
    public void MatchFiltersByPrefixWhileTypingName()
    {
        // 復原改成狀態列按鈕，不在斜線選單裡。
        Assert.That(SlashCommands.Match("/").Select(c => c.Name), Is.EqualTo(["goal", "clear", "compact", "stop"]));
        Assert.That(SlashCommands.Match("/G").Select(c => c.Name), Is.EqualTo(["goal"]));
        Assert.That(SlashCommands.Match("/xyz"), Is.Empty);
        Assert.That(SlashCommands.Match("/goal "), Is.Empty, "打了空白代表名稱已定，不再彈選單");
        Assert.That(SlashCommands.Match("hello"), Is.Empty);
        Assert.That(SlashCommands.Match(string.Empty), Is.Empty);
    }

    [Test]
    public void TryParseSeparatesNameAndArgs()
    {
        Assert.That(SlashCommands.TryParse("  /goal   research electricity ", out SlashCommand command, out string args), Is.True);
        Assert.That(command, Is.SameAs(SlashCommands.Goal));
        Assert.That(args, Is.EqualTo("research electricity"));

        Assert.That(SlashCommands.TryParse("/STOP", out command, out _), Is.True);
        Assert.That(command, Is.SameAs(SlashCommands.Stop));

        Assert.That(SlashCommands.TryParse("/compact", out command, out _), Is.True);
        Assert.That(command, Is.SameAs(SlashCommands.Compact));

        Assert.That(SlashCommands.TryParse("/nope 1", out command, out _), Is.True, "未知名稱仍算斜線指令，由 UI 提示");
        Assert.That(command, Is.Null);

        Assert.That(SlashCommands.TryParse("/", out command, out _), Is.True);
        Assert.That(command, Is.Null);

        Assert.That(SlashCommands.TryParse("set Alice doctor 1", out _, out _), Is.False);
    }

    [Test]
    public void ParseGoalDistinguishesListAddRemove()
    {
        Assert.That(SlashCommands.ParseGoal(string.Empty, out _, out _), Is.EqualTo(GoalAction.List));
        Assert.That(SlashCommands.ParseGoal("   ", out _, out _), Is.EqualTo(GoalAction.List));

        Assert.That(SlashCommands.ParseGoal("研發電力", out _, out string text), Is.EqualTo(GoalAction.Add));
        Assert.That(text, Is.EqualTo("研發電力"));

        Assert.That(SlashCommands.ParseGoal("remove 2", out int index, out _), Is.EqualTo(GoalAction.Remove));
        Assert.That(index, Is.EqualTo(2));

        Assert.That(SlashCommands.ParseGoal("remove x", out index, out _), Is.EqualTo(GoalAction.Remove));
        Assert.That(index, Is.EqualTo(0), "解析失敗給 0，UI 會回報沒有這個序號");

        Assert.That(SlashCommands.ParseGoal("remove the wall", out _, out _), Is.EqualTo(GoalAction.Remove), "以 remove 開頭一律視為刪除，避免誤加目標");

        Assert.That(SlashCommands.ParseGoal("remove", out index, out _), Is.EqualTo(GoalAction.Remove), "沒帶序號也不能加成叫 remove 的目標");
        Assert.That(index, Is.EqualTo(0));
        Assert.That(SlashCommands.ParseGoal("pause", out _, out _), Is.EqualTo(GoalAction.Pause));
        Assert.That(SlashCommands.ParseGoal("RESUME", out _, out _), Is.EqualTo(GoalAction.Resume));
        Assert.That(SlashCommands.ParseGoal("clear", out _, out _), Is.EqualTo(GoalAction.Clear));
        Assert.That(SlashCommands.ParseGoal("show 2", out index, out _), Is.EqualTo(GoalAction.Show));
        Assert.That(index, Is.EqualTo(2));
        Assert.That(SlashCommands.ParseGoal("edit 2 build a hospital", out index, out text), Is.EqualTo(GoalAction.Edit));
        Assert.That(index, Is.EqualTo(2));
        Assert.That(text, Is.EqualTo("build a hospital"));
        Assert.That(SlashCommands.ParseGoal("edit", out index, out _), Is.EqualTo(GoalAction.Edit));
        Assert.That(index, Is.Zero);
    }

    [Test]
    public void MatchSkillsFiltersByDollarPrefixOnLastWord()
    {
        string[] names = ["raid-defense", "food-security", "Raid-extra", "has space"];
        Assert.That(SlashCommands.MatchSkills("$", names), Is.EqualTo(["raid-defense", "food-security", "Raid-extra"]));
        Assert.That(SlashCommands.MatchSkills("build $ra", names), Is.EqualTo(["raid-defense", "Raid-extra"]));
        Assert.That(SlashCommands.MatchSkills("$raid-defense ", names), Is.Empty, "打了空白代表名稱已定");
        Assert.That(SlashCommands.MatchSkills("hello", names), Is.Empty);
        Assert.That(SlashCommands.TryGetSkillToken("use $foo", out string prefix, out int start), Is.True);
        Assert.That(prefix, Is.EqualTo("foo"));
        Assert.That(start, Is.EqualTo(4));
    }

    [Test]
    public void GoalCommandHandlerManagesQueueWithoutRimWorldUi()
    {
        var store = new FakeGoalStore();
        int discarded = 0;
        static string Tr(string key, object[] args) => args.Length == 0 ? key : key + ":" + string.Join('|', args.Select(a => string.Format(CultureInfo.InvariantCulture, "{0}", a)));

        Assert.That(GoalCommandHandler.Execute(store, "", () => false, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Empty"));
        Assert.That(GoalCommandHandler.Execute(store, "build hospital", () => false, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Added:1|build hospital"));
        Assert.That(GoalCommandHandler.Execute(store, "pause", () => true, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Paused"));
        Assert.That(store.GoalPaused, Is.True);
        Assert.That(discarded, Is.EqualTo(1));
        Assert.That(GoalCommandHandler.Execute(store, "resume", () => false, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Resumed"));
        Assert.That(store.GoalPaused, Is.False);
        Assert.That(GoalCommandHandler.Execute(store, "edit 1 build lab", () => true, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Edited:1|build lab"));
        Assert.That(discarded, Is.EqualTo(2));
        Assert.That(GoalCommandHandler.Execute(store, "show 1", () => false, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Show:1|build lab"));
        Assert.That(GoalCommandHandler.Execute(store, "remove 1", () => true, () => discarded++, Tr), Is.EqualTo("RimAgent.Goal.Removed:1|build lab"));
        Assert.That(store.Goals, Is.Empty);
        Assert.That(discarded, Is.EqualTo(3));
    }
}
