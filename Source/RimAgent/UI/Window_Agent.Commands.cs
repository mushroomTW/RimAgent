using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimLLM;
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

    private static readonly Color ConfirmCardBgColor = new(0.137f, 0.125f, 0.094f);
    private static readonly Color ConfirmCardBorderColor = new(1f, 0.80f, 0.28f, 0.55f);
    private const float ConfirmCardPadX = 12f;
    private const float ConfirmCardPadY = 8f;
    private const float ConfirmHeaderHeight = 20f;
    private const float ConfirmButtonsHeight = 28f;
    private const float ConfirmBodyMaxHeight = 110f;

    private static bool ShouldShowConfirmationCard(ColonyAgentSession session) =>
        session.ActiveConfirmation != null || (session.HasPendingConfirmation && !session.IsBusy);

    private static string ConfirmationBodyText(ColonyAgentSession session)
    {
        InteractiveConfirmationRequest? active = session.ActiveConfirmation;
        if (active != null) return active.Preview;

        IReadOnlyList<string> previews = session.PendingConfirmationPreviews;
        if (previews.Count == 0) return "RimAgent.ConfirmNote".Translate();
        int shown = Math.Min(previews.Count, 3);
        var lines = new List<string>(shown + 1);
        for (int i = 0; i < shown; i++)
        {
            string item = Tools.ToolText.StripConfirmationPrefix(previews[i]);
            if (item.Length > 0) lines.Add("• " + item);
        }
        if (previews.Count > shown) lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"• … (+{previews.Count - shown})"));
        return lines.Count > 0 ? string.Join('\n', lines) : (string)"RimAgent.ConfirmNote".Translate();
    }

    private static float ConfirmationCardHeight(ColonyAgentSession session, float width)
    {
        if (!ShouldShowConfirmationCard(session)) return 0f;
        string body = ConfirmationBodyText(session);
        GameFont old = Text.Font;
        Text.Font = GameFont.Small;
        float bodyHeight = Mathf.Clamp(Text.CalcHeight(body, Mathf.Max(60f, width - ConfirmCardPadX * 2f)), 20f, ConfirmBodyMaxHeight);
        Text.Font = old;
        return ConfirmCardPadY * 2f + ConfirmHeaderHeight + 4f + bodyHeight + 6f + ConfirmButtonsHeight;
    }

    private void DrawConfirmationCard(Rect rect, ColonyAgentSession session)
    {
        DrawRoundedBox(rect, ConfirmCardBgColor, ConfirmCardBorderColor, 12f);
        InteractiveConfirmationRequest? active = session.ActiveConfirmation;
        float innerX = rect.x + ConfirmCardPadX;
        float innerWidth = rect.width - ConfirmCardPadX * 2f;
        float y = rect.y + ConfirmCardPadY;

        var headerRect = new Rect(innerX, y, innerWidth, ConfirmHeaderHeight);
        string title = "RimAgent.Confirm.Title".Translate();
        string headerLeft = ColorTagPrefix + NoticeHex + ">● " + title + ColorTagClose;
        if (active != null)
        {
            headerLeft += "  " + ColorTagPrefix + TextHex + ">" + EscapeRichText(active.ToolName) + ColorTagClose;
            if (active.HighRisk)
            {
                headerLeft += "  " + ColorTagPrefix + PauseHex + ">[" + "RimAgent.Risk.High".Translate() + "]" + ColorTagClose;
            }
        }
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(headerRect, headerLeft);
        GUI.color = ToolTextColor;
        Text.Anchor = TextAnchor.MiddleRight;
        Widgets.Label(headerRect, "RimAgent.Confirm.NotExecuted".Translate());
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
        y += ConfirmHeaderHeight + 4f;

        float bodyHeight = rect.yMax - ConfirmCardPadY - ConfirmButtonsHeight - 6f - y;
        Text.Font = GameFont.Small;
        GUI.color = TitleColor;
        Widgets.Label(new Rect(innerX, y, innerWidth, Mathf.Max(20f, bodyHeight)), ConfirmationBodyText(session));
        GUI.color = Color.white;

        float btnY = rect.yMax - ConfirmCardPadY - ConfirmButtonsHeight;
        DrawConfirmationButtons(innerX, btnY, session, active);
    }

    private void DrawConfirmationButtons(float innerX, float btnY, ColonyAgentSession session, InteractiveConfirmationRequest? active)
    {
        const float WideButtonWidth = 100f;
        bool isInteractive = active != null;
        bool canRemember = isInteractive ? active!.CanRemember : session.ConfirmGate.CanRememberPending;
        string cancelLabel = isInteractive ? "RimAgent.ConfirmReject".Translate() : "RimAgent.ConfirmDiscard".Translate();

        var confirmRect = new Rect(innerX, btnY, WideButtonWidth, ConfirmButtonsHeight);
        var alwaysRect = new Rect(confirmRect.xMax + 6f, btnY, canRemember ? WideButtonWidth : 0f, ConfirmButtonsHeight);
        var rejectRect = new Rect((canRemember ? alwaysRect.xMax : confirmRect.xMax) + 6f, btnY, WideButtonWidth, ConfirmButtonsHeight);

        ConfirmationDecision? clicked = null;
        if (DrawUnifiedButton(confirmRect, "RimAgent.Confirm".Translate(), PauseColor, PauseColor, enabled: true))
            clicked = ConfirmationDecision.Approve;
        else if (canRemember && DrawUnifiedButton(alwaysRect, "RimAgent.ConfirmAlways".Translate(), PauseColor, PauseColor, enabled: true))
            clicked = ConfirmationDecision.ApproveAndRemember;
        else if (DrawUnifiedButton(rejectRect, cancelLabel, EmergencyColor, EmergencyColor, enabled: true))
            clicked = ConfirmationDecision.Reject;

        if (!clicked.HasValue) return;
        if (isInteractive)
        {
            session.RespondToConfirmation(clicked.Value);
            return;
        }
        if (clicked.Value == ConfirmationDecision.Reject) session.DiscardPendingConfirmation();
        else Confirm(session, rememberForSession: clicked.Value == ConfirmationDecision.ApproveAndRemember);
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
