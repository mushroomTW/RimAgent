using System;
using System.Collections.Generic;
using System.Text;
using RimAgent.UI;

namespace RimAgent.Agent;

/// <summary>目標佇列存取契約，供 <see cref="GoalCommandHandler"/> 與單元測試脫離 RimWorld GameComponent 運作。</summary>
public interface IGoalStore
{
    IReadOnlyList<string> Goals { get; }
    bool GoalPaused { get; }
    GoalPauseReason CurrentGoalPauseReason { get; }
    int GoalTurns { get; }
    int GoalBlockedTurns { get; }
    int GoalIdleTurns { get; }
    string? GoalLastProgress { get; }
    string? LastCompletedGoal { get; }
    int MaxGoalChars { get; }
    bool AddGoal(string goal);
    void RemoveGoalAt(int index);
    bool EditGoalAt(int index, string objective);
    void ClearGoals();
    void PauseGoal();
    void ResumeGoal();
}

/// <summary>處理 `/goal` 斜線指令的增刪改查、暫停與繼續邏輯並產生回覆文字；透過注入的翻譯函式與 <see cref="IGoalStore"/> 完全脫離 RimWorld UI，方便單元測試與 A2A/其他介面共用。</summary>
internal static class GoalCommandHandler
{
    private const string GoalEmptyKey = "RimAgent.Goal.Empty";

    private readonly record struct GoalContext(
        IGoalStore Store,
        IReadOnlyList<string> Goals,
        Func<bool> HasPendingGoalConfirmation,
        Action DiscardPendingConfirmation,
        Func<string, object[], string> Translate)
    {
        public string T(string key, params object[] args) => Translate(key, args);

        public void DiscardPendingIfAny()
        {
            if (HasPendingGoalConfirmation()) DiscardPendingConfirmation();
        }
    }

    public static string Execute(
        IGoalStore store,
        string args,
        Func<bool> hasPendingGoalConfirmation,
        Action discardPendingConfirmation,
        Func<string, object[], string> translate)
    {
        GoalContext ctx = CreateContext(store, hasPendingGoalConfirmation, discardPendingConfirmation, translate);
        return SlashCommands.ParseGoal(args, out string text) switch
        {
            GoalAction.Add => HandleAdd(ctx, text),
            GoalAction.Pause => HandlePause(ctx),
            GoalAction.Resume => HandleResume(ctx),
            GoalAction.Clear => HandleClear(ctx),
            GoalAction.Draft => ctx.T("RimAgent.Goal.DraftUsage"),
            GoalAction.Manage => ctx.T("RimAgent.Goal.UseWindow"),
            _ => FormatGoalList(store, translate)
        };
    }

    /// <summary>目標視窗的編輯；index 從 1 起算，與清單編號一致。</summary>
    public static string Edit(
        IGoalStore store,
        int index,
        string text,
        Func<bool> hasPendingGoalConfirmation,
        Action discardPendingConfirmation,
        Func<string, object[], string> translate)
    {
        return HandleEdit(CreateContext(store, hasPendingGoalConfirmation, discardPendingConfirmation, translate), index, (text ?? string.Empty).Trim());
    }

    /// <summary>目標視窗的移除；index 從 1 起算，與清單編號一致。</summary>
    public static string Remove(
        IGoalStore store,
        int index,
        Func<bool> hasPendingGoalConfirmation,
        Action discardPendingConfirmation,
        Func<string, object[], string> translate)
    {
        return HandleRemove(CreateContext(store, hasPendingGoalConfirmation, discardPendingConfirmation, translate), index);
    }

    private static GoalContext CreateContext(
        IGoalStore store,
        Func<bool> hasPendingGoalConfirmation,
        Action discardPendingConfirmation,
        Func<string, object[], string> translate)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(hasPendingGoalConfirmation);
        ArgumentNullException.ThrowIfNull(discardPendingConfirmation);
        ArgumentNullException.ThrowIfNull(translate);
        return new GoalContext(store, store.Goals, hasPendingGoalConfirmation, discardPendingConfirmation, translate);
    }

    private static string HandleAdd(GoalContext ctx, string text)
    {
        int newIndex = ctx.Goals.Count + 1;
        if (text.Length > ctx.Store.MaxGoalChars) return ctx.T("RimAgent.Goal.TooLong", ctx.Store.MaxGoalChars);
        return ctx.Store.AddGoal(text)
            ? ctx.T("RimAgent.Goal.Added", newIndex, text)
            : ctx.T("RimAgent.Goal.Full");
    }

    private static string HandlePause(GoalContext ctx)
    {
        if (ctx.Goals.Count == 0) return ctx.T(GoalEmptyKey);
        ctx.Store.PauseGoal();
        ctx.DiscardPendingIfAny();
        return ctx.T("RimAgent.Goal.Paused");
    }

    private static string HandleResume(GoalContext ctx)
    {
        if (ctx.Goals.Count == 0) return ctx.T(GoalEmptyKey);
        ctx.Store.ResumeGoal();
        return ctx.T("RimAgent.Goal.Resumed");
    }

    private static string HandleEdit(GoalContext ctx, int index, string text)
    {
        if (index < 1 || index > ctx.Goals.Count || text.Length == 0) return ctx.T("RimAgent.Goal.EditInvalid");
        if (text.Length > ctx.Store.MaxGoalChars) return ctx.T("RimAgent.Goal.TooLong", ctx.Store.MaxGoalChars);
        if (ctx.Store.EditGoalAt(index - 1, text))
        {
            if (index == 1) ctx.DiscardPendingIfAny();
            return ctx.T("RimAgent.Goal.Edited", index, text);
        }
        return string.Empty;
    }

    private static string HandleClear(GoalContext ctx)
    {
        if (ctx.Goals.Count == 0 && string.IsNullOrEmpty(ctx.Store.LastCompletedGoal)) return ctx.T(GoalEmptyKey);
        ctx.Store.ClearGoals();
        ctx.DiscardPendingIfAny();
        return ctx.T("RimAgent.Goal.Cleared");
    }

    private static string HandleRemove(GoalContext ctx, int index)
    {
        if (index < 1 || index > ctx.Goals.Count) return ctx.T("RimAgent.Goal.NoSuch", index);
        string removed = ctx.Goals[index - 1];
        ctx.Store.RemoveGoalAt(index - 1);
        if (index == 1) ctx.DiscardPendingIfAny();
        return ctx.T("RimAgent.Goal.Removed", index, removed);
    }

    internal static string GetGoalStateTranslationKey(IGoalStore store)
    {
        return store.CurrentGoalPauseReason switch
        {
            GoalPauseReason.Blocked => "RimAgent.Goal.StateBlocked",
            GoalPauseReason.TurnLimit => "RimAgent.Goal.StateTurnLimit",
            GoalPauseReason.NoProgress => "RimAgent.Goal.StateNoProgress",
            GoalPauseReason.Error => "RimAgent.Goal.StateError",
            _ => store.GoalPaused ? "RimAgent.Goal.StatePaused" : "RimAgent.Goal.StateActive"
        };
    }

    internal static string FormatGoalList(IGoalStore store, Func<string, object[], string> translate)
    {
        IReadOnlyList<string> goals = store.Goals;
        if (goals.Count == 0)
        {
            string empty = translate(GoalEmptyKey, []);
            return string.IsNullOrEmpty(store.LastCompletedGoal)
                ? empty
                : empty + "\n" + translate("RimAgent.Goal.LastCompleted", [store.LastCompletedGoal]);
        }

        var sb = new StringBuilder(translate("RimAgent.Goal.ListHeader", []));
        for (int i = 0; i < goals.Count; i++)
        {
            string title = goals[i].Replace('\r', ' ').Replace('\n', ' ');
            if (title.Length > 180) title = title[..180] + "…";
            sb.Append('\n').Append(i + 1).Append(". ").Append(title);
            if (i == 0)
            {
                string state = GetGoalStateTranslationKey(store);
                sb.Append(" (").Append(translate(state, [])).Append(')');
            }
        }
        sb.Append('\n').Append(translate("RimAgent.Goal.Turns", [store.GoalTurns, GoalProgress.MaxTurns, store.GoalBlockedTurns, store.GoalIdleTurns]));
        if (!string.IsNullOrWhiteSpace(store.GoalLastProgress))
        {
            string progress = store.GoalLastProgress.Replace('\r', ' ').Replace('\n', ' ');
            if (progress.Length > 240) progress = progress[..240] + "…";
            sb.Append('\n').Append(translate("RimAgent.Goal.Progress", [progress]));
        }
        return sb.ToString();
    }
}
