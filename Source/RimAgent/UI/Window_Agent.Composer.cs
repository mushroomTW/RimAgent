using System;
using System.Collections.Generic;
using System.Globalization;
using RimAgent.Agent;
using RimLLM;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    private const float ComposerPad = 10f;
    private const float PastedImageSize = 60f;
    private const float PastedImageRowGap = 8f;
    private const float InputRowMinHeight = 30f;
    private const float InputRowMaxHeight = 140f;
    private const float ControlsRowHeight = 32f;
    private const float GoalBarHeight = 26f;
    private const float GoalIconSize = 16f;
    private const float GoalNumberWidth = 22f;
    private const float GoalRowActionsWidth = 92f;
    private const float GoalEditMinHeight = 72f;
    private const string GoalEditControlName = "RimAgentGoalEdit";
    private const float GoalRowGap = 4f;
    private const float SendButtonWidth = 32f;
    private const float ModelLabelMaxWidth = 180f;

    private static readonly Color GoalBarColor = new(0.149f, 0.149f, 0.149f);
    internal static readonly Color DropdownHoverColor = new(1f, 1f, 1f, 0.08f);

    private bool _goalsExpanded;
    private int _editingGoal = -1;
    private string _goalEditBuffer = string.Empty;
    private Vector2 _goalListScroll;
    private readonly Dictionary<string, float> _tinyWidths = new(StringComparer.Ordinal);
    private int _goalHeightsKey;
    private readonly List<float> _goalHeights = [];
    private float _goalHeightsTotal;

    private float ComposerHeight(float composerWidth) =>
        ComposerPad * 2f + (_pastedImages.Count > 0 ? PastedImageSize + PastedImageRowGap : 0f) + InputRowHeight(composerWidth) + ControlsRowHeight;

    private float InputRowHeight(float composerWidth)
    {
        if (string.IsNullOrEmpty(_input)) return InputRowMinHeight;
        float innerWidth = composerWidth - ComposerPad * 2f - 12f;
        float contentHeight = MeasureInputHeight(_input, innerWidth);
        return Mathf.Clamp(contentHeight + InputVerticalPad, InputRowMinHeight, InputRowMaxHeight);
    }

    private float GoalAreaHeight(IReadOnlyList<string> goals, float width, float maxListHeight)
    {
        if (goals.Count == 0)
        {
            _goalsExpanded = false;
            _editingGoal = -1;
            return 0f;
        }
        return _goalsExpanded ? GoalBarHeight + Mathf.Min(GoalListHeight(goals, width), maxListHeight) : GoalBarHeight;
    }

    /// <summary>IMGUI 每幀呼叫多次；目標、寬度或編輯內容沒變就沿用上次量的列高。</summary>
    private float GoalListHeight(IReadOnlyList<string> goals, float width)
    {
        var hash = new HashCode();
        hash.Add(width);
        hash.Add(_editingGoal);
        if (_editingGoal >= 0) hash.Add(_goalEditBuffer, StringComparer.Ordinal);
        foreach (string goal in goals) hash.Add(goal, StringComparer.Ordinal);
        int key = hash.ToHashCode();
        if (key == _goalHeightsKey && _goalHeights.Count == goals.Count) return _goalHeightsTotal;

        float textWidth = GoalTextWidth(width);
        GameFont old = Text.Font;
        Text.Font = GameFont.Small;
        _goalHeights.Clear();
        float total = GoalRowGap;
        for (int i = 0; i < goals.Count; i++)
        {
            float h = i == _editingGoal
                ? Mathf.Max(GoalEditMinHeight, Text.CalcHeight(_goalEditBuffer, textWidth) + 8f)
                : Mathf.Max(GoalIconSize + 6f, Text.CalcHeight(goals[i], textWidth));
            _goalHeights.Add(h);
            total += h + GoalRowGap;
        }
        Text.Font = old;
        _goalHeightsKey = key;
        _goalHeightsTotal = total;
        return total;
    }

    private static float GoalTextWidth(float width) => width - ComposerPad * 2f - 16f - GoalNumberWidth - GoalRowActionsWidth - GoalRowGap * 2f;

    private void DrawComposer(Rect rect, RimAgentGameComponent component, ColonyAgentSession session)
    {
        DrawRoundedBox(rect, ControlBgColor, ControlBorderColor, 18f);
        float y = rect.y + ComposerPad;
        if (_pastedImages.Count > 0)
        {
            var strip = new Rect(rect.x + ComposerPad + 4f, y, rect.width - ComposerPad * 2f - 4f, PastedImageSize);
            DrawPastedImages(strip, PastedImageSize);
            y += PastedImageSize + PastedImageRowGap;
        }
        var inputRow = new Rect(rect.x + ComposerPad + 4f, y, rect.width - ComposerPad * 2f - 4f, InputRowHeight(rect.width));
        var controls = new Rect(rect.x + ComposerPad, inputRow.yMax, rect.width - ComposerPad * 2f, ControlsRowHeight);
        var sendRect = new Rect(controls.xMax - SendButtonWidth, controls.y, SendButtonWidth, SendButtonWidth);
        DrawBottomBar(inputRow, sendRect, session);
        DrawComposerControls(new Rect(controls.x, controls.y, controls.width - SendButtonWidth - 6f, controls.height), component, session);
    }

    private void DrawComposerControls(Rect rect, RimAgentGameComponent component, ColonyAgentSession session)
    {
        RimAgentSettings? settings = RimAgentMod.Settings;
        // 執行或思考中也能切換：模式、思考強度與模型都是即時同步，下一次呼叫生效。
        bool enabled = settings != null;

        float left = rect.x;
        string modeLabel = _modeLabel.Get(session.Mode, ModeLabel);
        Rect modeRect = TextDropdownRect(left, rect, modeLabel);
        bool modeOpen = Find.WindowStack.IsOpen<ModePanel>();
        if (modeOpen) DrawRoundedBox(modeRect, NavActiveColor, Color.clear);
        if (Event.current.type == EventType.MouseDown && Mouse.IsOver(modeRect)) _modeClosedPanel = ComposerPopupPanel.ClosedThisFrame<ModePanel>();
        if (DrawTextDropdown(modeRect, modeLabel, modeOpen ? null : ModeDescription(session.Mode), enabled) && !_modeClosedPanel && settings != null)
        {
            ModePanel.TogglePanel(settings, new Vector2(windowRect.x + modeRect.x, windowRect.y + modeRect.y - 10f));
        }
        left = modeRect.xMax + 2f;

        // 執行中停用：復原會與進行中的指令搶同一批設定。
        if (session.Undo.CanUndo)
        {
            string undo = "RimAgent.Undo.Button".Translate();
            Rect undoRect = TextDropdownRect(left, rect, undo);
            if (DrawTextDropdown(undoRect, undo, "RimAgent.Undo.Tip".Translate(), !session.IsBusy)) session.UndoLast();
            left = undoRect.xMax + 2f;
        }

        float right = DrawModelPill(rect, left, settings, enabled);
        right = DrawContextTelemetryPill(rect, left, right, session);

        if (RimAgentGameComponent.AutonomousEnabled && !component.IsMainMenu && right - left > 40f)
        {
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = ToolTextColor;
            string usage = _autoUsageLabel.Get(component.AutonomousToolsUsed, used => "RimAgent.Auto.StatusUnlimited".Translate(used).ToString());
            Widgets.Label(new Rect(left + 4f, rect.y + 2f, right - left - 4f, rect.height), usage.Truncate(right - left - 4f));
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
        }
    }

    private float DrawModelPill(Rect row, float left, RimAgentSettings? settings, bool enabled)
    {
        string reasoning = ResolveReasoningLabel(settings);
        string modelLabel = _modelLabel.Get(settings?.agentModel ?? string.Empty, ModelShortName);

        float reasoningWidth = MeasureTiny(reasoning);
        float modelWidth = Mathf.Min(MeasureTiny(modelLabel), ModelLabelMaxWidth, Mathf.Max(0f, row.xMax - left - reasoningWidth - 68f));
        float width = modelWidth + reasoningWidth + 30f;
        var pill = new Rect(row.xMax - width, row.y + 1f, width, row.height - 2f);
        bool hover = enabled && Mouse.IsOver(pill);
        bool open = Find.WindowStack.IsOpen<ReasoningPanel>();
        if (open || hover) DrawRoundedBox(pill, open ? NavActiveColor : DropdownHoverColor, Color.clear, pill.height / 2f);

        DrawModelPillLabels(pill, modelLabel, modelWidth, reasoning, reasoningWidth, enabled, hover || open);

        // 彈窗開著時點膠囊：按下就被「點外面關閉」關掉，放開時按鈕才觸發，不擋會立刻又開回來。
        if (Event.current.type == EventType.MouseDown && Mouse.IsOver(pill)) _pillClosedPanel = ComposerPopupPanel.ClosedThisFrame<ReasoningPanel>();
        if (enabled && Widgets.ButtonInvisible(pill) && !_pillClosedPanel)
        {
            ReasoningPanel.TogglePanel(() => OpenModelMenu(settings), new Vector2(windowRect.x + pill.xMax + 12f, windowRect.y + pill.y - 18f));
        }
        return pill.x - 4f;
    }

    private string ResolveReasoningLabel(RimAgentSettings? settings)
    {
        ReasoningLevel level = settings?.reasoning ?? ReasoningLevel.Auto;
        bool routing = settings?.reasoningRouting ?? false;
        return _reasoningLabel.Get(routing ? -1 : (int)level,
            key => key < 0 ? "RimAgent.Reasoning.Routing".Translate().ToString() : ReasoningLabel((ReasoningLevel)key));
    }

    private static void DrawModelPillLabels(Rect pill, string modelLabel, float modelWidth, string reasoning, float reasoningWidth, bool enabled, bool active)
    {
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleLeft;
        Color labelColor = active ? TitleColor : ToolTextColor;
        GUI.color = enabled ? labelColor : FaintTextColor;
        Widgets.Label(new Rect(pill.x + 12f, pill.y + 1f, modelWidth + 2f, pill.height), modelLabel.Truncate(modelWidth + 2f));
        GUI.color = enabled ? MutedTextColor : FaintTextColor;
        Widgets.Label(new Rect(pill.xMax - 12f - reasoningWidth - 2f, pill.y + 1f, reasoningWidth + 4f, pill.height), reasoning);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private bool _pillClosedPanel;
    private bool _modeClosedPanel;
    private readonly TextCache<int> _cacheLabel = new();
    private readonly TextCache<int> _speedLabel = new();

    private static Color CacheHitColor(double rate) => rate >= 0.5 ? DoneColor : PauseColor;

    private static string FormatTokPerSec(double tokPerSec) => tokPerSec.ToString("0.0", CultureInfo.InvariantCulture) + " tok/s";

    private float DrawContextTelemetryPill(Rect row, float left, float right, ColonyAgentSession session)
    {
        float available = right - left - 2f;
        if (available < WindowControlSize) return right;

        ColonyAgentSession.ContextStatus status = session.GetContextStatus();
        ColonyAgentSession.PerformanceTelemetry telemetry = status.Telemetry;
        double? cacheRate = telemetry.LastCacheHitRate;
        double? tokPerSec = telemetry.LastTokensPerSecond;

        string? cacheText = cacheRate.HasValue
            ? _cacheLabel.Get(Mathf.RoundToInt((float)(cacheRate.Value * 100.0)),
                pct => "RimAgent.Telemetry.CacheShort".Translate(pct).ToString())
            : null;
        string? speedText = tokPerSec.HasValue
            ? _speedLabel.Get(Mathf.RoundToInt((float)(tokPerSec.Value * 10.0)), tenths => FormatTokPerSec(tenths / 10.0))
            : null;

        bool showText = TryMeasureTelemetryPill(available, cacheText, speedText, out TelemetryPillMetrics metrics);

        var pill = new Rect(right - metrics.Width, row.y + 2f, metrics.Width, row.height - 4f);
        bool hover = Mouse.IsOver(pill);
        bool open = Find.WindowStack.IsOpen<ContextPanel>();
        DrawTelemetryPillBackground(pill, open, hover, showText);

        if (!showText)
        {
            DrawContextGauge(new Rect(pill.center.x - 8.5f, pill.center.y - 8.5f, 17f, 17f), status);
        }
        else
        {
            DrawTelemetryPillContent(pill, status, cacheText, cacheRate, speedText, metrics, hover || open);
        }

        // 面板開著時點圓盤：按下就被「點外面關閉」關掉，放開時按鈕才觸發，不擋會立刻又開回來。
        if (Event.current.type == EventType.MouseDown && hover)
            _gaugeClosedPanel = ComposerPopupPanel.ClosedThisFrame<ContextPanel>();
        if (Widgets.ButtonInvisible(pill) && !_gaugeClosedPanel)
        {
            ContextPanel.ToggleContextPanel(session, new Vector2(windowRect.x + pill.xMax, windowRect.y + pill.y - 10f));
        }
        return pill.x - 4f;
    }

    private const float TelemetryPadX = 7f;
    private const float TelemetryGaugeCompact = 15f;
    private const float TelemetryDotSize = 6f;

    private readonly record struct TelemetryPillMetrics(float Width, float CacheWidth, float SepWidth, float SpeedWidth);

    private bool TryMeasureTelemetryPill(float available, string? cacheText, string? speedText, out TelemetryPillMetrics metrics)
    {
        metrics = new TelemetryPillMetrics(WindowControlSize, 0f, 0f, 0f);
        if (cacheText == null && speedText == null) return false;

        float cacheWidth = cacheText != null ? MeasureTiny(cacheText) : 0f;
        float speedWidth = speedText != null ? MeasureTiny(speedText) : 0f;
        float sepWidth = cacheText != null && speedText != null ? MeasureTiny("·") : 0f;
        float content = TelemetryGaugeCompact;
        if (cacheText != null) content += 6f + TelemetryDotSize + 4f + cacheWidth;
        if (speedText != null) content += (cacheText != null ? 5f + sepWidth + 5f : 6f) + speedWidth;
        float fullWidth = TelemetryPadX * 2f + content;
        if (fullWidth > available) return false;
        metrics = new TelemetryPillMetrics(fullWidth, cacheWidth, sepWidth, speedWidth);
        return true;
    }

    private static void DrawTelemetryPillBackground(Rect pill, bool open, bool hover, bool showText)
    {
        if (open) DrawRoundedBox(pill, NavActiveColor, Color.clear, pill.height / 2f);
        else if (hover) DrawRoundedBox(pill, DropdownHoverColor, Color.clear, pill.height / 2f);
        else if (showText) DrawRoundedBox(pill, new Color(1f, 1f, 1f, 0.045f), Color.clear, pill.height / 2f);
    }

    private static void DrawTelemetryPillContent(
        Rect pill, ColonyAgentSession.ContextStatus status,
        string? cacheText, double? cacheRate, string? speedText,
        TelemetryPillMetrics metrics, bool highlight)
    {
        float x = pill.x + TelemetryPadX;
        DrawContextGauge(new Rect(x, pill.center.y - TelemetryGaugeCompact / 2f, TelemetryGaugeCompact, TelemetryGaugeCompact), status);
        x += TelemetryGaugeCompact + 6f;
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleLeft;
        if (cacheText != null && cacheRate.HasValue)
        {
            DrawRoundedBox(new Rect(x, pill.center.y - TelemetryDotSize / 2f, TelemetryDotSize, TelemetryDotSize),
                CacheHitColor(cacheRate.Value), Color.clear, TelemetryDotSize / 2f);
            x += TelemetryDotSize + 4f;
            GUI.color = highlight ? TitleColor : ToolTextColor;
            Widgets.Label(new Rect(x, pill.y + 1f, metrics.CacheWidth + 2f, pill.height), cacheText);
            x += metrics.CacheWidth;
        }
        if (cacheText != null && speedText != null)
        {
            x += 5f;
            GUI.color = FaintTextColor;
            Widgets.Label(new Rect(x, pill.y + 1f, metrics.SepWidth + 2f, pill.height), "·");
            x += metrics.SepWidth + 5f;
        }
        if (speedText != null)
        {
            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(x, pill.y + 1f, metrics.SpeedWidth + 2f, pill.height), speedText);
        }
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private Rect TextDropdownRect(float x, Rect row, string label)
    {
        return new Rect(x, row.y + 2f, MeasureTiny(label) + 12f, row.height - 4f);
    }

    private float MeasureTiny(string label)
    {
        if (_tinyWidths.TryGetValue(label, out float width)) return width;
        GameFont old = Text.Font;
        Text.Font = GameFont.Tiny;
        width = Mathf.Ceil(Text.CalcSize(label).x);
        Text.Font = old;
        if (_tinyWidths.Count > 64) _tinyWidths.Clear();
        _tinyWidths[label] = width;
        return width;
    }

    private static bool DrawTextDropdown(Rect rect, string label, string? tip, bool enabled)
    {
        bool hover = enabled && Mouse.IsOver(rect);
        if (hover) DrawRoundedBox(rect, DropdownHoverColor, Color.clear);
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleCenter;
        Color textColor = hover ? TitleColor : ToolTextColor;
        GUI.color = enabled ? textColor : new Color(0.45f, 0.45f, 0.45f);
        // 遊戲字型的中文字形偏上約 2px（截圖量得），文字框下移補正才會視覺置中。
        Widgets.Label(new Rect(rect.x, rect.y + 2f, rect.width, rect.height), label);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        if (tip != null && Mouse.IsOver(rect)) TooltipHandler.TipRegion(rect, tip);
        return enabled && Widgets.ButtonInvisible(rect);
    }

    private void OpenModelMenu(RimAgentSettings? settings)
    {
        var options = new List<FloatMenuOption>
        {
            new("RimAgent.Model.Default".Translate(), () => SetModel(settings, string.Empty))
        };
        foreach (string entry in ModelSlots.ConfiguredModels())
        {
            options.Add(new FloatMenuOption(entry, () => SetModel(settings, entry)));
        }
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private void DrawGoalBar(Rect rect, RimAgentGameComponent component, ColonyAgentSession session)
    {
        IReadOnlyList<string> goals = component.Goals;
        DrawRoundedBox(rect, GoalBarColor, ControlBorderColor);
        var header = new Rect(rect.x + ComposerPad, rect.y, rect.width - ComposerPad * 2f, GoalBarHeight);

        float iconY = header.y + (GoalBarHeight - GoalIconSize) / 2f;
        var expandRect = new Rect(header.xMax - GoalIconSize, iconY, GoalIconSize, GoalIconSize);
        var removeRect = new Rect(expandRect.x - GoalIconSize - 8f, iconY, GoalIconSize, GoalIconSize);
        var pauseRect = new Rect(removeRect.x - GoalIconSize - 8f, iconY, GoalIconSize, GoalIconSize);

        bool paused = component.GoalPaused;
        if (Widgets.ButtonImage(pauseRect, paused ? TexButton.SpeedButtonTextures[1] : TexButton.SpeedButtonTextures[0]))
        {
            RunGoal(session, paused ? "resume" : "pause");
        }
        TooltipHandler.TipRegion(pauseRect, (paused ? "RimAgent.Goal.ResumeTip" : "RimAgent.Goal.PauseTip").Translate());
        if (Widgets.ButtonImage(removeRect, TexButton.Delete)) ConfirmRemoveGoal(component, session, 0);
        TooltipHandler.TipRegion(removeRect, "RimAgent.Goal.RemoveCurrentTip".Translate());
        if (Widgets.ButtonImage(expandRect, _goalsExpanded ? TexButton.ReorderDown : TexButton.ReorderUp)) ToggleGoalList();
        TooltipHandler.TipRegion(expandRect, (_goalsExpanded ? "RimAgent.Goal.CollapseTip" : "RimAgent.Goal.ExpandTip").Translate());

        var textRect = new Rect(header.x, header.y, pauseRect.x - header.x - 8f, GoalBarHeight);
        DrawGoalSummary(textRect, component, goals);
        if (Widgets.ButtonInvisible(textRect)) ToggleGoalList();

        if (_goalsExpanded)
        {
            var listRect = new Rect(header.x, header.yMax, header.width, rect.yMax - header.yMax);
            DrawGoalList(listRect, component, session, goals);
        }
    }

    internal void ToggleGoalList()
    {
        _goalsExpanded = !_goalsExpanded;
        _editingGoal = -1;
    }

    private readonly TextCache<bool> _goalTitleLabel = new();
    private readonly TextCache<(GoalPauseReason Reason, int Turns, int Count)> _goalStatusLabel = new();
    private readonly TextCache<(string Goal, float Width)> _goalTruncated = new();

    private void DrawGoalSummary(Rect rect, RimAgentGameComponent component, IReadOnlyList<string> goals)
    {
        bool paused = component.GoalPaused;
        string title = _goalTitleLabel.Get(paused, p => (p ? "RimAgent.Goal.BarPaused" : "RimAgent.Goal.BarActive").Translate().ToString());
        string status = _goalStatusLabel.Get((component.CurrentGoalPauseReason, component.GoalTurns, goals.Count), key =>
        {
            // 玩家手動暫停時標題已寫「已暫停」，只有受阻、回合上限等系統原因才另外標示。
            string text = key.Reason is GoalPauseReason.None or GoalPauseReason.User
                ? "RimAgent.Goal.BarTurns".Translate(key.Turns, GoalProgress.MaxTurns).ToString()
                : GoalCommandHandler.GetGoalStateTranslationKey(component).Translate().ToString();
            if (key.Count > 1) text += " • " + "RimAgent.Goal.BarMore".Translate(key.Count - 1);
            return " • " + text;
        });

        float titleWidth = MeasureTiny(title);
        float statusWidth = Mathf.Min(MeasureTiny(status), rect.width * 0.4f);
        float goalWidth = Mathf.Max(0f, rect.width - titleWidth - 6f - statusWidth);
        Text.Font = GameFont.Tiny;
        // 目標最長數千字，逐字截斷很貴，同一個目標與寬度只截一次。
        string shownGoal = _goalTruncated.Get((goals[0], goalWidth), key => key.Goal.Replace('\r', ' ').Replace('\n', ' ').Truncate(key.Width));
        Text.Anchor = TextAnchor.MiddleLeft;
        Text.WordWrap = false;
        var labelRect = new Rect(rect.x, rect.y + 2f, rect.width, rect.height);
        GUI.color = paused ? PauseColor : TitleColor;
        Widgets.Label(labelRect, title);
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(rect.x + titleWidth + 6f, labelRect.y, goalWidth, rect.height), shownGoal);
        float statusX = rect.x + titleWidth + 6f + MeasureTiny(shownGoal);
        GUI.color = new Color(0.55f, 0.6f, 0.66f);
        Widgets.Label(new Rect(statusX, labelRect.y, rect.xMax - statusX, rect.height), status);
        GUI.color = Color.white;
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private void DrawGoalList(Rect rect, RimAgentGameComponent component, ColonyAgentSession session, IReadOnlyList<string> goals)
    {
        if (_editingGoal >= goals.Count) _editingGoal = -1;
        Widgets.DrawLineHorizontal(rect.x, rect.y, rect.width, DividerColor);
        float viewWidth = rect.width - 16f;
        float textWidth = GoalTextWidth(rect.width + ComposerPad * 2f);
        float total = GoalListHeight(goals, rect.width + ComposerPad * 2f);
        Text.Font = GameFont.Small;

        // 先畫完再改佇列：迴圈中刪除會讓後面的列錯位。
        int saveIndex = -1, removeIndex = -1;
        Widgets.BeginScrollView(rect, ref _goalListScroll, new Rect(0f, 0f, viewWidth, total));
        float y = GoalRowGap;
        for (int i = 0; i < goals.Count; i++)
        {
            y += DrawGoalListRow(i, y, textWidth, _goalHeights[i], goals, ref saveIndex, ref removeIndex) + GoalRowGap;
        }
        Widgets.EndScrollView();

        if (saveIndex >= 0) SaveGoalEdit(component, session, saveIndex);
        else if (removeIndex >= 0) ConfirmRemoveGoal(component, session, removeIndex);
    }

    private float DrawGoalListRow(int index, float y, float textWidth, float h, IReadOnlyList<string> goals, ref int saveIndex, ref int removeIndex)
    {
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(0f, y, GoalNumberWidth, h), (index + 1).ToString(CultureInfo.InvariantCulture) + ".");
        GUI.color = Color.white;
        var textRect = new Rect(GoalNumberWidth + GoalRowGap, y, textWidth, h);
        float actionsX = textRect.xMax + GoalRowGap;
        if (index == _editingGoal)
        {
            _goalEditBuffer = DrawGoalEditTextArea(textRect);
            var saveRect = new Rect(actionsX, y, GoalRowActionsWidth / 2f - 2f, ControlsRowHeight - 2f);
            var cancelRect = new Rect(saveRect.xMax + 4f, y, saveRect.width, saveRect.height);
            if (DrawUnifiedButton(saveRect, "RimAgent.Goal.SaveButton".Translate(), ToolActionColor, ToolActionColor, enabled: true, GameFont.Tiny)) saveIndex = index;
            if (DrawUnifiedButton(cancelRect, "RimAgent.Goal.CancelButton".Translate(), ControlBorderColor, TitleColor, enabled: true, GameFont.Tiny)) _editingGoal = -1;
            return h;
        }

        Widgets.Label(textRect, goals[index]);
        var removeRect = new Rect(textRect.xMax + GoalRowActionsWidth - GoalIconSize, y + 3f, GoalIconSize, GoalIconSize);
        var editRect = new Rect(removeRect.x - GoalIconSize - 8f, y + 3f, GoalIconSize, GoalIconSize);
        DrawGoalEditRemoveButtons(editRect, removeRect, index, goals[index], ref removeIndex, tinted: false);
        return h;
    }

    private string DrawGoalEditTextArea(Rect rect)
    {
        GUI.SetNextControlName(GoalEditControlName);
        return Widgets.TextArea(rect, _goalEditBuffer);
    }

    private void DrawGoalEditRemoveButtons(Rect editRect, Rect removeRect, int index, string goal, ref int removeIndex, bool tinted)
    {
        bool editClicked = tinted
            ? Widgets.ButtonImage(editRect, TexButton.Rename, MutedTextColor, TitleColor)
            : Widgets.ButtonImage(editRect, TexButton.Rename);
        if (editClicked)
        {
            _editingGoal = index;
            _goalEditBuffer = goal;
        }
        TooltipHandler.TipRegion(editRect, "RimAgent.Goal.EditTip".Translate());

        bool removeClicked = tinted
            ? Widgets.ButtonImage(removeRect, TexButton.Delete, MutedTextColor, FailColor)
            : Widgets.ButtonImage(removeRect, TexButton.Delete);
        if (removeClicked) removeIndex = index;
        TooltipHandler.TipRegion(removeRect, "RimAgent.Goal.RemoveTip".Translate());
    }

    private void SaveGoalEdit(RimAgentGameComponent component, ColonyAgentSession session, int index)
    {
        string notice = GoalCommandHandler.Edit(component, index + 1, _goalEditBuffer,
            () => session.HasPendingGoalConfirmation, () => session.DiscardPendingConfirmation(), TranslateGoal);
        if (notice.Length > 0) Notice(session, notice);
        if (index < component.Goals.Count && component.Goals[index] == _goalEditBuffer.Trim()) _editingGoal = -1;
    }

    /// <summary>確認視窗開著時佇列可能變動（目標完成、玩家另外刪除），按下確認時以目標文字重新找位置。</summary>
    private void ConfirmRemoveGoal(RimAgentGameComponent component, ColonyAgentSession session, int index)
    {
        string goal = component.Goals[index];
        Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
            "RimAgent.Goal.RemoveConfirm".Translate(index + 1, goal),
            () =>
            {
                int current = IndexOfGoal(component.Goals, goal);
                if (current >= 0) RemoveGoal(component, session, current);
            },
            destructive: true));
    }

    private static int IndexOfGoal(IReadOnlyList<string> goals, string goal)
    {
        for (int i = 0; i < goals.Count; i++)
        {
            if (string.Equals(goals[i], goal, StringComparison.Ordinal)) return i;
        }
        return -1;
    }

    private void RemoveGoal(RimAgentGameComponent component, ColonyAgentSession session, int index)
    {
        string notice = GoalCommandHandler.Remove(component, index + 1,
            () => session.HasPendingGoalConfirmation, () => session.DiscardPendingConfirmation(), TranslateGoal);
        if (notice.Length > 0) Notice(session, notice);
        if (_editingGoal == index) _editingGoal = -1;
        else if (_editingGoal > index) _editingGoal--;
    }

    private static bool DrawUnifiedButton(Rect rect, string label, Color borderColor, Color textColor, bool enabled, GameFont font = GameFont.Small)
    {
        Color bg = enabled ? ControlBgColor : new Color(0.05f, 0.07f, 0.09f, 0.5f);
        bool hover = Mouse.IsOver(rect) && enabled;
        if (hover) bg = Color.Lerp(bg, Color.white, 0.10f);
        DrawRoundedBox(rect, bg, enabled ? borderColor : ControlBorderColor);

        Text.Anchor = TextAnchor.MiddleCenter;
        Text.Font = font;
        GUI.color = enabled ? textColor : new Color(0.45f, 0.45f, 0.45f);
        // 遊戲字型的中文字形偏上約 2px（截圖量得），文字框下移補正才會視覺置中。
        Widgets.Label(new Rect(rect.x, rect.y + 2f, rect.width, rect.height), label);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.UpperLeft;

        return enabled && Widgets.ButtonInvisible(rect);
    }

    private static string ModeLabel(AgentMode mode)
    {
        return mode switch
        {
            AgentMode.Confirm => (string)"RimAgent.Settings.Mode.Confirm".Translate(),
            AgentMode.Execute => (string)"RimAgent.Settings.Mode.Execute".Translate(),
            AgentMode.Auto => (string)"RimAgent.Settings.Mode.Auto".Translate(),
            _ => (string)"RimAgent.Settings.Mode.Autonomous".Translate(),
        };
    }

    private static string ModeDescription(AgentMode mode)
    {
        return mode switch
        {
            AgentMode.Confirm => (string)"RimAgent.Settings.Mode.ConfirmDesc".Translate(),
            AgentMode.Execute => (string)"RimAgent.Settings.Mode.ExecuteDesc".Translate(),
            AgentMode.Auto => (string)"RimAgent.Settings.Mode.AutoDesc".Translate(),
            _ => (string)"RimAgent.Settings.Mode.AutonomousDesc".Translate(),
        };
    }

    private static string ReasoningLabel(ReasoningLevel level)
    {
        return RimAgentMod.ReasoningKey(level).Translate();
    }

    private static void SetMode(RimAgentSettings? settings, AgentMode mode)
    {
        if (settings == null || settings.mode == mode) return;
        settings.mode = mode;
        settings.Write();
    }

    private static void SetReasoning(RimAgentSettings? settings, ReasoningLevel level)
    {
        if (settings == null || (settings.reasoning == level && !settings.reasoningRouting)) return;
        settings.reasoning = level;
        settings.reasoningRouting = false;
        settings.Write();
    }

    private static void SetReasoningRouting(RimAgentSettings? settings)
    {
        if (settings == null || settings.reasoningRouting) return;
        settings.reasoningRouting = true;
        settings.Write();
    }

    private void SetModel(RimAgentSettings? settings, string model)
    {
        if (settings == null || string.Equals(settings.agentModel, model, StringComparison.Ordinal)) return;
        settings.agentModel = model;
        settings.Write();
        ProbeCapabilities();
    }

    private static string ModelShortName(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return "RimAgent.Model.Default".Translate();
        string trimmed = model.Trim();
        int colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && colon < trimmed.Length - 1 ? trimmed.Substring(colon + 1) : trimmed;
    }
}
