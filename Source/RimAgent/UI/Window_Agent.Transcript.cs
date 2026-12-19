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
    private void DrawTranscript(Rect outRect, ColonyAgentSession session)
    {
        float width = outRect.width - 16f;
        EnsureTranscriptLines(session.Transcript, width, out bool deferReflow);

        float lineWidth = deferReflow ? _linesWidth : width;
        GetWorkingIndicator(session.IsBusy, session.Activity.Current, width, out string? working, out float workingHeight);
        float total = _linesTotal + (working != null ? workingHeight + EntryGap : 0f);

        TranscriptScrollLayout scrollLayout = UpdateScrollPosition(total, width, outRect);
        float visibleTop = Mathf.Clamp(_scroll.y, 0f, scrollLayout.MaxScroll);
        float visibleBottom = visibleTop + outRect.height;

        int stickyIndex = FindStickyGroupHeader(visibleTop);
        Rect stickyRect = stickyIndex >= 0
            ? new Rect(outRect.x, outRect.y, lineWidth, _lines[stickyIndex].Height + 6f)
            : Rect.zero;
        bool mouseOnOverlay = scrollLayout.MouseOnJump || (stickyIndex >= 0 && Mouse.IsOver(stickyRect));
        var clicks = new TranscriptClicks();
        var drawContext = new TranscriptDrawContext(visibleTop, visibleBottom, lineWidth, width, mouseOnOverlay);
        bool stickyClicked = OverlayClickedBeforeContent(stickyRect, stickyIndex >= 0, () =>
        {
            Widgets.BeginScrollView(outRect, ref _scroll, scrollLayout.ViewRect);
            DrawTranscriptLines(_lines, 0f, in drawContext, ref clicks, out float y);
            if (working != null)
            {
                Widgets.Label(new Rect(0f, y, width, workingHeight), working);
            }
            GUI.color = Color.white;
            Widgets.EndScrollView();
        });

        if (stickyIndex >= 0)
        {
            DrawStickyGroupHeader(stickyRect, _lines[stickyIndex]);
            if (stickyClicked) clicks.Group = _lines[stickyIndex].GroupFirst;
        }

        if (clicks.Tool != null)
        {
            _toolExpanded[clicks.Tool] = !IsToolExpanded(clicks.Tool);
            RelayoutEntry(clicks.Tool);
        }
        if (clicks.Group != null)
        {
            _groupExpanded[clicks.Group] = !IsGroupExpanded(clicks.Group);
            // 群組展開會增減整串行：直接下一幀整份重排，比逐筆修補簡單。
            _linesTranscript = null;
        }
        if (clicks.Step != null)
        {
            SendQuickPrompt(session, clicks.Step);
        }

        if (scrollLayout.ShowJump)
        {
            DrawJumpButton(scrollLayout.JumpRect);
        }
    }

    /// <summary>
    /// 蓋在內容上的浮層按鈕要比內容先註冊：底下可框選的 TextArea 收到 mouseDown 會先 Use() 掉，
    /// 之後註冊的按鈕就收不到點擊（UnityStubs GUI.TextArea／GUI.ButtonImpl，RimWorld 1.7）。
    /// </summary>
    internal static bool OverlayClickedBeforeContent(Rect overlay, bool active, Action drawContent)
    {
        bool clicked = active && Widgets.ButtonInvisible(overlay);
        drawContent();
        return clicked;
    }

    private void DrawTranscriptLines(List<TranscriptLine> lines, float y, in TranscriptDrawContext ctx, ref TranscriptClicks clicks, out float outY)
    {
        outY = y;
        foreach (TranscriptLine line in lines)
        {
            if (line.TurnStart)
            {
                if (outY + TurnGap >= ctx.VisibleTop && outY <= ctx.VisibleBottom)
                {
                    Widgets.DrawBoxSolid(new Rect(0f, outY + TurnGap / 2f, ctx.LineWidth, 1f), DividerColor);
                }
                outY += TurnGap;
            }
            if (outY + line.Height >= ctx.VisibleTop && outY <= ctx.VisibleBottom)
            {
                DrawTranscriptLine(line, outY, ctx.LineWidth, ctx.Width, ctx.MouseOnJump, ref clicks);
            }
            outY += line.Height + EntryGap;
        }
    }

    private struct TranscriptClicks
    {
        public TranscriptEntry? Tool;
        public TranscriptEntry? Group;
        public string? Step;
    }

    private readonly struct TranscriptDrawContext
    {
        public readonly float VisibleTop;
        public readonly float VisibleBottom;
        public readonly float LineWidth;
        public readonly float Width;
        public readonly bool MouseOnJump;

        public TranscriptDrawContext(float visibleTop, float visibleBottom, float lineWidth, float width, bool mouseOnJump)
        {
            VisibleTop = visibleTop;
            VisibleBottom = visibleBottom;
            LineWidth = lineWidth;
            Width = width;
            MouseOnJump = mouseOnJump;
        }
    }

    private struct TranscriptScrollLayout
    {
        public Rect ViewRect;
        public float MaxScroll;
        public bool ShowJump;
        public Rect JumpRect;
        public bool MouseOnJump;
    }

    private void EnsureTranscriptLines(AgentTranscript transcript, float width, out bool deferReflow)
    {
        bool sameTranscript = ReferenceEquals(transcript, _linesTranscript);
        bool widthChanged = Mathf.Abs(width - _linesWidth) > 0.001f;
        deferReflow = widthChanged && sameTranscript && transcript.Version == _linesTranscriptVersion
                           && _linesWidth > 0f && !WidthSettled(width);
        if (!deferReflow && (!sameTranscript || transcript.Version != _linesTranscriptVersion || widthChanged))
        {
            IReadOnlyList<TranscriptEntry> entries = transcript.Snapshot(out int version, out int epoch);
            bool appendOnly = sameTranscript
                              && epoch == _linesTranscriptEpoch
                              && Mathf.Abs(width - _linesWidth) <= 0.001f
                              && entries.Count >= _linesEntryCount;
            if (appendOnly) AppendLines(entries, _linesEntryCount, width);
            else RebuildLines(entries, width);
            _linesTranscript = transcript;
            _linesTranscriptVersion = version;
            _linesTranscriptEpoch = epoch;
            _linesWidth = width;
        }
    }

    private void GetWorkingIndicator(bool isBusy, AgentActivity? activity, float width, out string? working, out float workingHeight)
    {
        working = null;
        workingHeight = 0f;
        if (!isBusy) return;

        int phase = WorkingPhase();
        if (_workingText == null || !ReferenceEquals(activity, _workingActivity) || phase != _workingPhase)
        {
            _workingActivity = activity;
            _workingPhase = phase;
            _workingText = ColorTagPrefix + PauseHex + ">"
                + ActivityText(activity).TrimEnd('…', '.', ' ') + WorkingDots(phase) + ColorTagClose;
        }
        working = _workingText;
        if (Mathf.Abs(width - _workingHeightWidth) > 0.001f || !ReferenceEquals(working, _workingHeightText))
        {
            _workingHeight = Text.CalcHeight(working, width);
            _workingHeightWidth = width;
            _workingHeightText = working;
        }
        workingHeight = _workingHeight;
    }

    private TranscriptScrollLayout UpdateScrollPosition(float total, float width, Rect outRect)
    {
        var layout = new TranscriptScrollLayout
        {
            ViewRect = new Rect(0f, 0f, width, Math.Max(total, outRect.height))
        };
        layout.MaxScroll = layout.ViewRect.height - outRect.height;
        if (_scrollToBottom || _scroll.y >= _lastMaxScroll - StickToBottomSlack)
        {
            _scroll.y = layout.MaxScroll;
            _scrollToBottom = false;
            _seenVersion = _linesTranscriptVersion;
        }
        _lastMaxScroll = layout.MaxScroll;
        layout.ShowJump = _scroll.y < layout.MaxScroll - StickToBottomSlack;
        layout.JumpRect = new Rect(outRect.center.x - JumpButtonWidth / 2f, outRect.yMax - JumpButtonHeight - 6f, JumpButtonWidth, JumpButtonHeight);
        layout.MouseOnJump = layout.ShowJump && Mouse.IsOver(layout.JumpRect);
        return layout;
    }

    private void DrawTranscriptLine(
        TranscriptLine line,
        float y,
        float lineWidth,
        float visibleWidth,
        bool mouseOnJump,
        ref TranscriptClicks clicks)
    {
        var lineRect = new Rect(0f, y, lineWidth, line.Height);
        switch (line.Kind)
        {
            case LineKind.Screenshot:
                DrawScreenshotLine(lineRect, line);
                break;
            case LineKind.UserImages:
                DrawUserImagesLine(lineRect, line, visibleWidth);
                break;
            case LineKind.PlayerBubble:
                DrawPlayerBubbleLine(lineRect, line, y, visibleWidth);
                break;
            case LineKind.ToolGroupHeader:
                DrawToolGroupHeaderLine(lineRect, line, mouseOnJump, ref clicks.Group);
                break;
            case LineKind.Table:
                DrawTableLine(lineRect, line, y, visibleWidth, mouseOnJump);
                break;
            case LineKind.ToolHeader:
                DrawToolHeaderLine(lineRect, line, mouseOnJump, ref clicks.Tool);
                break;
            case LineKind.Recap:
                DrawRecapBackground(lineRect);
                DrawSelectableLine(RecapTextRect(lineRect), line.Text ?? string.Empty, line.PlainText);
                break;
            case LineKind.NextSteps:
                DrawNextStepLine(lineRect, line, mouseOnJump, ref clicks.Step);
                break;
            case LineKind.Reasoning:
                DrawReasoningLine(lineRect, line);
                break;
            default:
                DrawDefaultLine(lineRect, line);
                break;
        }
    }

    private void DrawScreenshotLine(Rect lineRect, TranscriptLine line)
    {
        if (line.ImagePath != null) DrawScreenshotPreview(lineRect, line.ImagePath);
    }

    private void DrawUserImagesLine(Rect lineRect, TranscriptLine line, float visibleWidth)
    {
        if (line.Entry?.Images is not { Count: > 0 } images) return;
        DrawUserImagePreviews(lineRect, images, visibleWidth);
    }

    private static void DrawPlayerBubbleLine(Rect lineRect, TranscriptLine line, float y, float visibleWidth)
    {
        float bubbleRight = Mathf.Min(lineRect.xMax, visibleWidth);
        var bubble = new Rect(Mathf.Max(0f, bubbleRight - line.BubbleWidth), y, line.BubbleWidth, line.Height);
        GUI.Box(bubble, GUIContent.none, GetBubbleStyle());
        DrawSelectableLine(bubble.ContractedBy(BubblePadX, BubblePadY), line.Text ?? string.Empty, line.PlainText);
    }

    private void DrawToolGroupHeaderLine(Rect lineRect, TranscriptLine line, bool mouseOnJump, ref TranscriptEntry? clickedGroup)
    {
        if (!mouseOnJump)
        {
            if (Mouse.IsOver(lineRect))
            {
                Widgets.DrawHighlight(lineRect);
                if (_toolGroupToggleTip == null) _toolGroupToggleTip = "RimAgent.ToolGroup.ToggleTip".Translate();
                TooltipHandler.TipRegion(lineRect, _toolGroupToggleTip);
            }
            if (Widgets.ButtonInvisible(lineRect)) clickedGroup = line.GroupFirst;
        }
        DrawLabelWithShield(lineRect, line);
    }

    internal static bool ShouldPinGroupHeader(float headerTop, float headerHeight, float groupBottom, float visibleTop) =>
        headerTop < visibleTop && groupBottom > visibleTop + headerHeight + 4f;

    private struct StickyGroupState
    {
        public int Header;
        public float Top;
        public float Height;
    }

    private int FindStickyGroupHeader(float visibleTop)
    {
        if (visibleTop <= 0f) return -1;
        float y = 0f;
        var state = new StickyGroupState { Header = -1 };
        for (int i = 0; i < _lines.Count; i++)
        {
            TranscriptLine line = _lines[i];
            if (line.TurnStart) y += TurnGap;
            float lineBottom = y + line.Height;

            if (TryPinOnLine(line, i, y, lineBottom, visibleTop, ref state))
                return state.Header;

            y = lineBottom + EntryGap;
        }
        return state.Header >= 0 && ShouldPinGroupHeader(state.Top, state.Height, y, visibleTop) ? state.Header : -1;
    }

    private bool TryPinOnLine(
        TranscriptLine line, int index, float y, float lineBottom, float visibleTop, ref StickyGroupState state)
    {
        if (line.Kind == LineKind.ToolGroupHeader && !line.IsGroupFooter)
        {
            if (state.Header >= 0 && ShouldPinGroupHeader(state.Top, state.Height, y, visibleTop))
                return true;
            UpdateActiveGroupHeader(line, index, y, ref state);
            return false;
        }
        if (state.Header >= 0 && TryFinishActiveGroup(line, y, lineBottom, visibleTop, state, out bool shouldPin))
        {
            if (shouldPin) return true;
            state.Header = -1;
        }
        return false;
    }

    private void UpdateActiveGroupHeader(TranscriptLine line, int index, float y, ref StickyGroupState state)
    {
        if (line.GroupFirst != null && IsGroupExpanded(line.GroupFirst))
        {
            state.Header = index;
            state.Top = y;
            state.Height = line.Height;
            return;
        }
        state.Header = -1;
    }

    private static bool TryFinishActiveGroup(
        TranscriptLine line, float y, float lineBottom, float visibleTop,
        StickyGroupState state, out bool shouldPin)
    {
        shouldPin = false;
        bool belongsToGroup = line.IsGroupFooter
            || (line.Entry != null && line.Entry.Kind is TranscriptKind.Tool or TranscriptKind.Reasoning);
        if (!belongsToGroup)
        {
            shouldPin = ShouldPinGroupHeader(state.Top, state.Height, y, visibleTop);
            return true;
        }
        if (line.IsGroupFooter)
        {
            shouldPin = ShouldPinGroupHeader(state.Top, state.Height, lineBottom, visibleTop);
            return true;
        }
        return false;
    }

    private void DrawStickyGroupHeader(Rect rect, TranscriptLine line)
    {
        Widgets.DrawBoxSolid(rect, BgColor);
        Widgets.DrawBoxSolid(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), DividerColor);
        if (Mouse.IsOver(rect))
        {
            Widgets.DrawHighlight(rect);
            if (_toolGroupToggleTip == null) _toolGroupToggleTip = "RimAgent.ToolGroup.ToggleTip".Translate();
            TooltipHandler.TipRegion(rect, _toolGroupToggleTip);
        }

        const float CollapseWidth = 72f;
        var textRect = new Rect(rect.x, rect.y + 3f, Mathf.Max(0f, rect.width - CollapseWidth - 4f), line.Height);
        Widgets.Label(textRect, line.Text ?? string.Empty);

        var collapseRect = new Rect(rect.xMax - CollapseWidth, rect.y, CollapseWidth, rect.height - 1f);
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleRight;
        Widgets.Label(collapseRect, CollapseFooterText());
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private static void DrawTableLine(Rect lineRect, TranscriptLine line, float y, float visibleWidth, bool mouseOnJump)
    {
        if (line.BubbleWidth > 0f)
        {
            float bubbleRight = Mathf.Min(lineRect.xMax, visibleWidth);
            var bubble = new Rect(Mathf.Max(0f, bubbleRight - line.BubbleWidth), y, line.BubbleWidth, line.Height);
            GUI.Box(bubble, GUIContent.none, GetBubbleStyle());
            if (!mouseOnJump) CopyToolHeaderOnRightClick(bubble, line.PlainText);
            line.Table?.Draw(bubble.ContractedBy(BubblePadX, BubblePadY));
            return;
        }
        if (!mouseOnJump) CopyToolHeaderOnRightClick(lineRect, line.PlainText);
        line.Table?.Draw(lineRect);
    }

    private void DrawToolHeaderLine(Rect lineRect, TranscriptLine line, bool mouseOnJump, ref TranscriptEntry? clickedTool)
    {
        if (!mouseOnJump)
        {
            CopyToolHeaderOnRightClick(lineRect, line.PlainText);
            if (Mouse.IsOver(lineRect))
            {
                Widgets.DrawHighlight(lineRect);
                if (_toolToggleTip == null) _toolToggleTip = "RimAgent.Tool.ToggleTip".Translate();
                TooltipHandler.TipRegion(lineRect, _toolToggleTip);
            }
            if (Widgets.ButtonInvisible(lineRect)) clickedTool = line.Entry;
        }
        DrawLabelWithShield(lineRect, line);
    }

    private const float ShieldSize = 14f;
    /// <summary>有盾牌的列，文字少這麼寬再量高與換行，盾牌才不會壓到字。</summary>
    internal const float ShieldReserve = ShieldSize + 6f;
    private string? _shieldTip;

    /// <summary>自動模式下由決策模型審過風險的工具呼叫；決策模型失敗改用規則分類器時（來源 fallback）不算。</summary>
    internal static bool ReviewedByDecisionModel(TranscriptEntry? entry)
    {
        return entry is { Kind: TranscriptKind.Tool } && entry.RiskCheckSource == "decision";
    }

    private void DrawLabelWithShield(Rect lineRect, TranscriptLine line)
    {
        if (!line.Reviewed)
        {
            Widgets.Label(lineRect, line.Text ?? string.Empty);
            return;
        }
        Widgets.Label(new Rect(lineRect.x, lineRect.y, lineRect.width - ShieldReserve, lineRect.height), line.Text ?? string.Empty);
        Rect icon = ShieldRect(lineRect, Text.CalcSize(line.PlainText ?? string.Empty).x, Text.LineHeight);
        GUI.color = ToolTextColor;
        GUI.DrawTexture(icon, ShieldTex);
        GUI.color = Color.white;
        TooltipHandler.TipRegion(icon, _shieldTip ??= "RimAgent.Tool.ReviewedTip".Translate());
    }

    /// <summary>單行時緊跟在文字後面；換行時放在第一行右側預留的空白裡。</summary>
    internal static Rect ShieldRect(Rect lineRect, float singleLineTextWidth, float lineHeight)
    {
        float textWidth = Mathf.Min(singleLineTextWidth, lineRect.width - ShieldReserve);
        return new Rect(lineRect.x + textWidth + 6f, lineRect.y + (lineHeight - ShieldSize) / 2f, ShieldSize, ShieldSize);
    }

    /// <summary>上下各多畫半個行距，連續幾行的底色才接成一張卡片。</summary>
    private static void DrawRecapBackground(Rect lineRect)
    {
        Widgets.DrawBoxSolid(new Rect(lineRect.x, lineRect.y - EntryGap / 2f, lineRect.width, lineRect.height + EntryGap), RecapBgColor);
    }

    private static Rect RecapTextRect(Rect lineRect) => new(lineRect.x + RecapPadX, lineRect.y, lineRect.width - RecapPadX * 2f, lineRect.height);

    private string? _recapStepTip;

    private void DrawNextStepLine(Rect lineRect, TranscriptLine line, bool mouseOnJump, ref string? clickedStep)
    {
        DrawRecapBackground(lineRect);
        if (line.NextStepChips is not { Count: > 0 } chips) return;
        float originX = lineRect.x + RecapPadX;
        float originY = lineRect.y;
        foreach (NextStepChip chip in chips)
        {
            var buttonRect = new Rect(originX + chip.RelativeRect.x, originY + chip.RelativeRect.y, chip.RelativeRect.width, chip.RelativeRect.height);
            bool hover = !mouseOnJump && Mouse.IsOver(buttonRect);
            float radius = Mathf.Min(buttonRect.height / 2f, 12f);
            DrawRoundedBox(
                buttonRect,
                hover ? ControlBgColor : PillColor,
                hover ? ToolActionColor : ControlBorderColor,
                radius);

            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(buttonRect.x + NextStepPadX, buttonRect.y + NextStepPadY, NextStepArrowWidth, buttonRect.height - NextStepPadY * 2f), "›");
            GUI.color = Color.white;
            var textRect = new Rect(
                buttonRect.x + NextStepPadX + NextStepArrowWidth,
                buttonRect.y + NextStepPadY,
                buttonRect.width - NextStepPadX * 2f - NextStepArrowWidth,
                buttonRect.height - NextStepPadY * 2f);
            Widgets.Label(textRect, chip.RichText);

            if (hover)
            {
                TooltipHandler.TipRegion(buttonRect, _recapStepTip ??= "RimAgent.Recap.StepTip".Translate());
            }
            if (!mouseOnJump && Widgets.ButtonInvisible(buttonRect))
            {
                clickedStep = chip.RawText;
            }
        }
    }

    private static void DrawDefaultLine(Rect lineRect, TranscriptLine line)
    {
        DrawSelectableLine(lineRect, line.Text ?? string.Empty, line.PlainText);
    }

    private static void DrawReasoningLine(Rect lineRect, TranscriptLine line)
    {
        Widgets.DrawBoxSolid(new Rect(lineRect.x, lineRect.y, 2f, lineRect.height), DividerColor);
        GameFont oldFont = Text.Font;
        Text.Font = GameFont.Tiny;
        DrawSelectableLine(new Rect(lineRect.x + ReasoningIndent, lineRect.y, lineRect.width - ReasoningIndent, lineRect.height),
            line.Text ?? string.Empty, line.PlainText);
        Text.Font = oldFont;
    }

    private void DrawJumpButton(Rect jumpRect)
    {
        bool unseen = _linesTranscriptVersion != _seenVersion;
        string jumpLabel = _jumpLabel.Get(unseen, u => (u ? "RimAgent.Scroll.NewMessages" : "RimAgent.Scroll.Latest").Translate().ToString());
        Color jumpColor = unseen ? NoticeColor : TitleColor;
        if (DrawUnifiedButton(jumpRect, jumpLabel, jumpColor, jumpColor, enabled: true, GameFont.Tiny)) _scrollToBottom = true;
    }

    /// <summary>寬度是否已經停在同一個值超過 <see cref="ReflowDelayMs"/>（用 TickCount：BCL 在測試與遊戲內都能 JIT）。</summary>
    private bool WidthSettled(float width)
    {
        int now = Environment.TickCount;
        if (Mathf.Abs(width - _settlingWidth) > 0.001f)
        {
            _settlingWidth = width;
            _settlingSince = now;
            return false;
        }
        return unchecked(now - _settlingSince) >= ReflowDelayMs;
    }

    private static GUIStyle? _bubbleStyle;

    private static GUIStyle GetBubbleStyle()
    {
        if (_bubbleStyle != null) return _bubbleStyle;
        int size = BubbleRadius * 2 + 1;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };
        var pixels = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
            float dx = Mathf.Max(0f, Mathf.Abs(x - BubbleRadius) - 0.5f);
            float dy = Mathf.Max(0f, Mathf.Abs(y - BubbleRadius) - 0.5f);
            float distance = Mathf.Sqrt(dx * dx + dy * dy);
            float coverage = Mathf.Clamp01(BubbleRadius + 0.5f - distance);
            float border = Mathf.Clamp01(distance - BubbleRadius + 1.5f);
            Color color = Color.Lerp(BubbleColor, BubbleBorderColor, border);
            color.a *= coverage;
            pixels[y * size + x] = color;
        }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        _bubbleStyle = new GUIStyle { border = new RectOffset(BubbleRadius, BubbleRadius, BubbleRadius, BubbleRadius) };
        _bubbleStyle.normal.background = texture;
        return _bubbleStyle;
    }

    /// <summary>
    /// 框選層樣式快取（按字體）：所有狀態的文字都透明，只看到底下的彩色 Label 與半透明反白；複製的是純文字，不含顏色標籤。
    /// 取得焦點時不能改顯示純文字：Label 的 markdown 標題放大、粗體變寬，與純文字排版不同，兩層會疊字。
    /// </summary>
    private static readonly Dictionary<GameFont, GUIStyle> SelectableStyles = [];

    /// <summary>
    /// Labels 不能框選、TextArea 會連顏色標籤一起複製：彩色 Label 上疊一層同字體同排版、文字平時透明的 TextArea，專供拖選與 Ctrl+C。
    /// Unity 原生呼叫集中在這一個方法（RuntimeCompatibilityTests 逐一登記這類方法）。
    /// </summary>
    private static void DrawSelectableLine(Rect rect, string richText, string? plainText)
    {
        Widgets.Label(rect, richText);
        // 唯讀框選層不需要文字游標：焦點在它身上時 Unity 會畫一條閃爍豎線（如氣泡尾端的游標），
        // 把全域游標色暫時設透明即可隱藏；選取反白不受影響，畫完立刻還原，後面畫的輸入框游標正常。
        Color oldCursor = GUI.skin.settings.cursorColor;
        Color oldSelection = GUI.skin.settings.selectionColor;
        GUI.skin.settings.cursorColor = Color.clear;
        // 框選層的字永遠透明，反白要半透明才看得到底下 Label 的字。
        GUI.skin.settings.selectionColor = SelectionColor;
        GUI.TextArea(rect, plainText ?? string.Empty, GetSelectableStyle());
        GUI.skin.settings.cursorColor = oldCursor;
        GUI.skin.settings.selectionColor = oldSelection;
    }

    private static readonly Color SelectionColor = new(0.35f, 0.60f, 0.95f, 0.40f);

    internal static GUIStyle GetSelectableStyle()
    {
        GameFont font = Text.Font;
        if (!SelectableStyles.TryGetValue(font, out GUIStyle? style) || style == null)
        {
            style = new GUIStyle(Text.CurFontStyle)
            {
                richText = false,
                wordWrap = true
            };
            // GUIStyleState 是參考型別，收進陣列迴圈賦值仍會寫回樣式本體。
            foreach (GUIStyleState state in SelectableStates(style))
            {
                state.background = null;
                state.textColor = Color.clear;
            }
            SelectableStyles[font] = style;
        }
        return style;
    }

    internal static GUIStyleState[] SelectableStates(GUIStyle style)
    {
        return [style.normal, style.hover, style.active, style.focused, style.onNormal, style.onHover, style.onActive, style.onFocused];
    }

    /// <summary>
    /// Unity 原生呼叫集中在這一個方法（RuntimeCompatibilityTests 逐一登記這類方法）。
    /// </summary>
    private static void CopyToolHeaderOnRightClick(Rect rect, string? plainText)
    {
        if (Event.current.type != EventType.MouseDown || Event.current.button != 1) return;
        if (!Mouse.IsOver(rect)) return;
        GUIUtility.systemCopyBuffer = plainText ?? string.Empty;
        Event.current.Use();
    }
}
