using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimLLM_Framework;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    private void RunSlash(ColonyAgentSession session, SlashCommand command, string args)
    {
        if (command == SlashCommands.Stop)
        {
            StopRun();
            return;
        }
        if (command == SlashCommands.Goal)
        {
            RunGoal(session, args);
            return;
        }
        if (session.IsBusy)
        {
            Notice(session, "RimAgent.Slash.Busy".Translate());
            return;
        }
        if (command == SlashCommands.Clear)
        {
            session.Clear();
            _scrollToBottom = true;
        }
        else if (command == SlashCommands.Compact)
        {
            Compact(session);
        }
    }

    private void RunGoal(ColonyAgentSession session, string args)
    {
        RimAgentGameComponent? component = RimAgentGameComponent.Active;
        if (component == null) return;
        if (component.IsMainMenu)
        {
            Notice(session, "RimAgent.NoGame".Translate());
            return;
        }
        if (SlashCommands.ParseGoal(args, out string description) == GoalAction.Draft && description.Length > 0)
        {
            if (session.IsBusy)
            {
                Notice(session, "RimAgent.Slash.Busy".Translate());
                return;
            }
            Observe(session, DraftGoalAsync(session, description, BeginRunCts().Token));
            return;
        }
        string notice = GoalCommandHandler.Execute(
            component,
            args,
            () => session.HasPendingGoalConfirmation,
            () => session.DiscardPendingConfirmation(),
            TranslateGoal);
        if (notice.Length > 0) Notice(session, notice);
    }

    internal static string TranslateGoal(string key, object[] fmtArgs)
    {
        return fmtArgs.Length == 0
            ? key.Translate().ToString()
            : key.Translate([.. fmtArgs.Select(static a => new NamedArgument(a, label: null))]).ToString();
    }

    /// <summary>草稿只放進輸入框，不直接加入：Codex 的流程是起草後由玩家收緊條件再啟用。</summary>
    private async Task<string?> DraftGoalAsync(ColonyAgentSession session, string description, CancellationToken cancellationToken)
    {
        string? reply = await session.SendAsync(GoalProgress.BuildDraftPrompt(description),
            displayText: "/goal draft " + description, cancellationToken: cancellationToken);
        if (reply == null) return null;
        // 沒有草稿多半是模型先反問細節，回覆本身已在對話裡，不另外提示失敗。
        string? draft = GoalProgress.ParseDraft(reply);
        if (draft != null && _input.Trim().Length == 0)
        {
            _input = "/goal " + draft;
            Notice(session, "RimAgent.Goal.DraftReady".Translate());
        }
        return reply;
    }

    private static void Notice(ColonyAgentSession session, string text)
    {
        session.Transcript.Add(new TranscriptEntry
        {
            Kind = TranscriptKind.Notice,
            Text = text,
            InstructionId = session.Transcript.CurrentInstructionId
        });
    }

    private void DrawConfirmBar(Rect rect, ColonyAgentSession session)
    {
        const float WideButtonWidth = 100f;
        // 「不再問」只在這批確實記得住時出現（通用按鈕永遠要問；MCP 只記完全相同的呼叫），免得按了沒作用。
        bool canRemember = session.ConfirmGate.CanRememberPending;
        var confirmRect = new Rect(rect.x, rect.y, WideButtonWidth, rect.height);
        var alwaysRect = new Rect(confirmRect.xMax + 6f, rect.y, canRemember ? WideButtonWidth : 0f, rect.height);
        var discardRect = new Rect((canRemember ? alwaysRect.xMax : confirmRect.xMax) + 6f, rect.y, WideButtonWidth, rect.height);
        var noteRect = new Rect(discardRect.xMax + 8f, rect.y, Mathf.Max(0f, rect.xMax - discardRect.xMax - 8f), rect.height);

        if (DrawUnifiedButton(confirmRect, "RimAgent.Confirm".Translate(), PauseColor, PauseColor, enabled: true))
        {
            Confirm(session, rememberForSession: false);
        }
        if (canRemember && DrawUnifiedButton(alwaysRect, "RimAgent.ConfirmAlways".Translate(), PauseColor, PauseColor, enabled: true))
        {
            Confirm(session, rememberForSession: true);
        }
        if (DrawUnifiedButton(discardRect, "RimAgent.ConfirmDiscard".Translate(), EmergencyColor, EmergencyColor, enabled: true))
        {
            session.DiscardPendingConfirmation();
        }

        Text.Font = GameFont.Tiny;
        GUI.color = NoticeColor;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(noteRect, "RimAgent.ConfirmNote".Translate());
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
    }

    private void Confirm(ColonyAgentSession session, bool rememberForSession)
    {
        Observe(session, session.ConfirmAsync(rememberForSession, BeginRunCts().Token));
    }

    private void Compact(ColonyAgentSession session)
    {
        Observe(session, session.CompactAsync(BeginRunCts().Token));
    }
}
