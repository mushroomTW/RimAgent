using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimAgent.Tools;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    private static string ActivityText(AgentActivity? activity)
    {
        if (activity == null) return "RimAgent.Working".Translate().ToString();
        return activity.Kind switch
        {
            AgentActivityKind.Tool => "RimAgent.Activity.Tool".Translate(activity.ToolName).ToString(),
            AgentActivityKind.Checking => "RimAgent.Activity.Checking".Translate(activity.ToolName).ToString(),
            AgentActivityKind.Compacting => "RimAgent.Activity.Compacting".Translate().ToString(),
            _ => "RimAgent.Activity.Thinking".Translate().ToString(),
        };
    }

    private static int WorkingPhase()
    {
        // TickCount 會正負迴繞，先取正數再算格子。
        return ((System.Environment.TickCount & int.MaxValue) / 500) % 3;
    }

    private static string WorkingDots(int phase)
    {
        return phase switch
        {
            1 => "..",
            2 => "...",
            _ => ".",
        };
    }

    private void RebuildLines(IReadOnlyList<TranscriptEntry> entries, float width)
    {
        _lines.Clear();
        _linesTotal = 0f;
        _groupFirst = null;
        _groupHeaderIndex = -1;
        _combatNoted.Clear();
        PruneToolExpanded(entries);
        AppendLines(entries, 0, width);
    }

    private void PruneToolExpanded(IReadOnlyList<TranscriptEntry> entries)
    {
        if (_toolExpanded.Count == 0 && _groupExpanded.Count == 0) return;
        var live = new HashSet<TranscriptEntry>(entries);
        List<TranscriptEntry> stale = [.. _toolExpanded.Keys.Where(entry => !live.Contains(entry))];
        foreach (TranscriptEntry entry in stale) _toolExpanded.Remove(entry);
        foreach (TranscriptEntry entry in _groupExpanded.Keys.Where(entry => !live.Contains(entry)).ToList()) _groupExpanded.Remove(entry);
    }

    private void AppendLines(IReadOnlyList<TranscriptEntry> entries, int from, float width)
    {
        // 收合的群組之後才出現待確認的工具：前面已略過的列要重建才會跟著展開。
        if (from > 0 && PendingRevealsCollapsedGroup(entries, from))
        {
            RebuildLines(entries, width);
            return;
        }
        for (int i = Math.Max(0, from); i < entries.Count; i++)
        {
            AppendEntry(entries, i, width);
        }
        _linesEntryCount = entries.Count;
    }

    private void AppendEntry(IReadOnlyList<TranscriptEntry> entries, int i, float width)
    {
        TranscriptEntry entry = entries[i];
        // 每句 User 紀錄開啟新回合（插話屬於進行中的回合）；第一行上面不畫分隔線。
        bool turnStart = entry.Kind == TranscriptKind.User && !entry.Interjection && _lines.Count > 0;
        bool isProcess = entry.Kind is TranscriptKind.Tool or TranscriptKind.Reasoning;
        bool collapsed = false;
        if (isProcess)
        {
            if (_lines.Count > 0 && _lines[^1].IsGroupFooter && ContinuesProcess(entries, i))
            {
                _linesTotal -= _lines[^1].Height + EntryGap;
                _lines.RemoveAt(_lines.Count - 1);
            }
            collapsed = !TrackToolGroup(entries, i, width);
        }
        else
        {
            _groupFirst = null;
        }
        _linesTotal += BuildEntryLines(entry, width, turnStart, _lines, collapsed);
        bool endsGroup = i == entries.Count - 1 || !ContinuesProcess(entries, i + 1);
        if (isProcess && !collapsed && _groupFirst != null && _groupHeaderIndex >= 0
            && _lines.Count > _groupHeaderIndex + 1 && endsGroup)
        {
            AppendGroupFooter(_groupFirst, width);
        }
    }

    /// <summary>思考與工具呼叫連在一起時收成同一段「過程」，只顯示一行摘要，回覆才是視覺重心。</summary>
    internal static bool ContinuesProcess(IReadOnlyList<TranscriptEntry> entries, int index)
    {
        return index > 0 && entries[index - 1].Kind is TranscriptKind.Tool or TranscriptKind.Reasoning;
    }

    /// <summary>從 start 起連續的思考與工具裡，有沒有等玩家確認的工具。</summary>
    internal static bool ProcessHasPending(IReadOnlyList<TranscriptEntry> entries, int start)
    {
        for (int j = start; j < entries.Count && entries[j].Kind is TranscriptKind.Tool or TranscriptKind.Reasoning; j++)
        {
            if (IsPendingConfirmation(entries[j])) return true;
        }
        return false;
    }

    private static bool IsPendingConfirmation(TranscriptEntry entry)
    {
        return entry.Kind == TranscriptKind.Tool && entry.Result?.StartsWith(ToolText.ConfirmationPrefix, StringComparison.Ordinal) == true;
    }

    private bool PendingRevealsCollapsedGroup(IReadOnlyList<TranscriptEntry> entries, int from)
    {
        return _groupFirst != null && !_groupPending && !_groupExpanded.ContainsKey(_groupFirst)
               && entries[from].Kind is TranscriptKind.Tool or TranscriptKind.Reasoning
               && ContinuesProcess(entries, from) && ProcessHasPending(entries, from);
    }

    private string? _toolGroupToggleTip;

    private bool TrackToolGroup(IReadOnlyList<TranscriptEntry> entries, int index, float width)
    {
        TranscriptEntry entry = entries[index];
        if (!ContinuesProcess(entries, index) || _groupFirst == null)
        {
            _groupFirst = entry;
            _groupCount = 0;
            _groupFailed = 0;
            _groupThoughts = 0;
            _groupReviewed = false;
            _groupToolNames.Clear();
            // 先往後看：待確認的工具若排在後面，前面的思考在建列時就得展開。
            _groupPending = ProcessHasPending(entries, index);
            _groupHeaderIndex = -1;
        }
        if (entry.Kind == TranscriptKind.Reasoning)
        {
            _groupThoughts++;
        }
        else
        {
            _groupCount++;
            if (entry.Failed) _groupFailed++;
            if (IsPendingConfirmation(entry)) _groupPending = true;
            if (!_groupToolNames.Contains(entry.ToolName)) _groupToolNames.Add(entry.ToolName);
            if (ReviewedByDecisionModel(entry)) _groupReviewed = true;
        }

        bool expanded = IsGroupExpanded(_groupFirst);
        string text = GroupHeaderText(_groupThoughts, _groupCount, _groupFailed, _groupToolNames, expanded);
        var header = new TranscriptLine
        {
            Kind = LineKind.ToolGroupHeader,
            Text = text,
            PlainText = text.StripTags(),
            GroupFirst = _groupFirst,
            Reviewed = _groupReviewed,
            Height = MeasureRichHeight(text, _groupReviewed ? width - ShieldReserve : width)
        };
        if (_groupHeaderIndex < 0)
        {
            _groupHeaderIndex = _lines.Count;
            _lines.Add(header);
            _linesTotal += header.Height + EntryGap;
        }
        else
        {
            _linesTotal += header.Height - _lines[_groupHeaderIndex].Height;
            _lines[_groupHeaderIndex] = header;
        }
        return expanded;
    }

    private bool IsGroupExpanded(TranscriptEntry first)
    {
        if (_groupExpanded.TryGetValue(first, out bool expanded)) return expanded;
        return ReferenceEquals(first, _groupFirst) && _groupPending;
    }

    private const int MaxNamedTools = 3;

    private static string GroupHeaderText(int thoughts, int count, int failed, List<string> toolNames, bool expanded)
    {
        string arrow = ColorTagPrefix + SubTextHex + ">" + (expanded ? "▾" : "▸") + ColorTagCloseSpace;
        var parts = new List<string>();
        if (thoughts > 0) parts.Add(ColorTagPrefix + ReasoningHex + ">" + "RimAgent.Tag.Reasoning".Translate() + ColorTagClose);
        if (count > 0)
        {
            string names = string.Join(", ", toolNames.Take(MaxNamedTools)) + (toolNames.Count > MaxNamedTools ? ", …" : string.Empty);
            parts.Add(ColorTagPrefix + TextHex + ">" + "RimAgent.ToolGroup.Summary".Translate(count) + ColorTagClose
                + " " + ColorTagPrefix + SubTextHex + ">" + EscapeRichText(names) + ColorTagClose);
        }
        string summary = string.Join(ColorTagPrefix + SubTextHex + "> · " + ColorTagClose, parts);
        if (failed > 0)
        {
            summary += " " + ColorTagPrefix + EmergencyHex + ">" + "RimAgent.ToolGroup.Failed".Translate(failed) + ColorTagClose;
        }
        return arrow + summary;
    }

    private string? _collapseFooterText;

    private string CollapseFooterText() =>
        _collapseFooterText ??= ColorTagPrefix + SubTextHex + ">▴ " + "RimAgent.ToolGroup.Collapse".Translate() + ColorTagClose;

    private void AppendGroupFooter(TranscriptEntry groupFirst, float width)
    {
        string text = CollapseFooterText();
        var footer = new TranscriptLine
        {
            Kind = LineKind.ToolGroupHeader,
            Text = text,
            PlainText = text.StripTags(),
            GroupFirst = groupFirst,
            IsGroupFooter = true,
            Height = MeasureRichHeight(text, width)
        };
        _lines.Add(footer);
        _linesTotal += footer.Height + EntryGap;
    }

    private static readonly GUIContent MeasureContent = new();

    /// <summary>Text.CalcHeight 會先去掉標籤，量不到放大的標題與變寬的粗體，回覆尾端因此被裁切；這裡連標籤一起量。</summary>
    private static float MeasureRichHeight(string richText, float width)
    {
        MeasureContent.text = richText;
        return Text.CurFontStyle.CalcHeight(MeasureContent, width);
    }

    private static float MeasureRichWidth(string richText)
    {
        MeasureContent.text = richText;
        return Text.CurFontStyle.CalcSize(MeasureContent).x;
    }

    private float BuildEntryLines(TranscriptEntry entry, float width, bool turnStart, List<TranscriptLine> into, bool collapsedGroup = false)
    {
        float total = 0f;
        foreach ((string text, LineKind kind) in Render(entry, IsToolExpanded(entry), _combatNoted))
        {
            // 群組收合時只留戰鬥提醒，其餘工具行藏在摘要列後面。
            if (collapsedGroup && kind != LineKind.CombatNote) continue;
            TranscriptLine line = CreateTranscriptLine(entry, text, kind, width, turnStart);
            into.Add(line);
            total += line.Height + EntryGap + (turnStart ? TurnGap : 0f);
            turnStart = false;
        }
        if (entry.Kind == TranscriptKind.Assistant && entry.Recap != null)
        {
            total += AppendRecapLines(entry, width, into, ref turnStart);
        }
        if (entry.Kind == TranscriptKind.User && entry.Images is { Count: > 0 })
        {
            into.Add(new TranscriptLine { Kind = LineKind.UserImages, Height = UserImagePreviewHeight, Entry = entry, TurnStart = turnStart });
            total += UserImagePreviewHeight + EntryGap + (turnStart ? TurnGap : 0f);
        }
        string? screenshotPath = collapsedGroup ? null : TranscriptScreenshot.TryGetPath(entry, GenFilePaths.ScreenshotFolderPath);
        if (screenshotPath != null)
        {
            float imageHeight = Mathf.Clamp(width * 0.5625f, 120f, 320f);
            into.Add(new TranscriptLine { Kind = LineKind.Screenshot, Height = imageHeight, ImagePath = screenshotPath, Entry = entry });
            total += imageHeight + EntryGap;
        }
        return total;
    }

    private static TranscriptLine CreateTranscriptLine(TranscriptEntry entry, string text, LineKind kind, float width, bool turnStart)
    {
        var line = new TranscriptLine { Kind = kind, Text = text, Entry = entry, TurnStart = turnStart, PlainText = text.StripTags() };
        if (kind == LineKind.Table)
        {
            if (entry.Kind == TranscriptKind.User)
            {
                float maxInner = width * BubbleMaxRatio - BubblePadX * 2f;
                LayoutTable(ref line, maxInner);
                line.BubbleWidth = maxInner + BubblePadX * 2f;
                line.Height += BubblePadY * 2f;
            }
            else
            {
                LayoutTable(ref line, width);
            }
            return line;
        }
        if (kind == LineKind.PlayerBubble)
        {
            // 短句貼齊字寬，長句到上限就換行。CalcSize 不換行，量到的是最長一行的寬度。
            float maxInner = width * BubbleMaxRatio - BubblePadX * 2f;
            float inner = Mathf.Min(Mathf.Ceil(MeasureRichWidth(text)) + 1f, maxInner);
            line.BubbleWidth = inner + BubblePadX * 2f;
            line.Height = MeasureRichHeight(text, inner) + BubblePadY * 2f;
            return line;
        }
        if (kind == LineKind.Reasoning)
        {
            GameFont oldFont = Text.Font;
            Text.Font = GameFont.Tiny;
            line.Height = MeasureRichHeight(text, width - ReasoningIndent);
            Text.Font = oldFont;
            return line;
        }
        line.Reviewed = kind == LineKind.ToolHeader && ReviewedByDecisionModel(entry);
        line.Height = MeasureRichHeight(text, line.Reviewed ? width - ShieldReserve : width);
        return line;
    }

    private void RelayoutEntry(TranscriptEntry entry)
    {
        int start = -1;
        for (int i = 0; i < _lines.Count; i++)
        {
            if (ReferenceEquals(_lines[i].Entry, entry)) { start = i; break; }
        }
        if (start < 0) return;

        int end = start;
        float oldHeight = 0f;
        bool hadCombatNote = false;
        while (end < _lines.Count && ReferenceEquals(_lines[end].Entry, entry))
        {
            TranscriptLine old = _lines[end];
            oldHeight += old.Height + EntryGap + (old.TurnStart ? TurnGap : 0f);
            hadCombatNote |= old.Kind == LineKind.CombatNote;
            end++;
        }
        // 這一筆原本就是該句指令顯示戰鬥提醒的那筆：先讓出去，重排時才會再出現。
        if (hadCombatNote) _combatNoted.Remove(entry.InstructionId);

        var fresh = new List<TranscriptLine>();
        float newHeight = BuildEntryLines(entry, _linesWidth, _lines[start].TurnStart, fresh);
        _lines.RemoveRange(start, end - start);
        _lines.InsertRange(start, fresh);
        _linesTotal += newHeight - oldHeight;
    }

    private bool IsToolExpanded(TranscriptEntry entry)
    {
        if (entry.Kind != TranscriptKind.Tool) return false;
        if (_toolExpanded.TryGetValue(entry, out bool expanded)) return expanded;
        return entry.Result?.StartsWith(ToolText.ConfirmationPrefix, StringComparison.Ordinal) == true;
    }

    private static IEnumerable<(string Text, LineKind Kind)> Render(TranscriptEntry entry, bool toolExpanded, HashSet<int> combatNoted)
    {
        switch (entry.Kind)
        {
            case TranscriptKind.User:
                foreach (var line in RenderUserEntry(entry)) yield return line;
                break;

            case TranscriptKind.Assistant:
                foreach (var line in RenderAssistant(entry)) yield return line;
                break;

            case TranscriptKind.Tool:
                foreach (var line in RenderTool(entry, toolExpanded, combatNoted)) yield return line;
                break;

            case TranscriptKind.Reasoning:
                foreach (var line in RenderReasoning(entry)) yield return line;
                break;

            case TranscriptKind.Error:
                string errTag = ColorTagPrefix + EmergencyHex + ">" + "RimAgent.Tag.EmergencyStop".Translate() + ColorTagCloseSpace;
                string errBody = ColorTagPrefix + EmergencyHex + ">" + EscapeRichText(DescribeError(entry)) + ColorTagClose;
                yield return (errTag + errBody, LineKind.Text);
                break;

            default:
                bool isPauseOrAlert = ContainsAny(entry.Text, "暫停", "暂停", "pause", "告警", "警告", "warn", "alert");
                string noticeTag = isPauseOrAlert
                    ? ColorTagPrefix + PauseHex + ">" + "RimAgent.Tag.AutoPause".Translate().ToString() + ColorTagCloseSpace
                    : ColorTagPrefix + NoticeHex + ">" + "RimAgent.Tag.Notice".Translate().ToString() + ColorTagCloseSpace;
                string noticeBody = ColorTagPrefix + TextHex + ">" + EscapeRichText(entry.Text) + ColorTagClose;
                yield return (noticeTag + noticeBody, LineKind.Text);
                break;
        }
    }

    private static IEnumerable<(string Text, LineKind Kind)> RenderUserEntry(TranscriptEntry entry)
    {
        if (entry.GoalRun)
        {
            string goalTag = ColorTagPrefix + NoticeHex + ">" + "RimAgent.Tag.Goal".Translate() + ColorTagCloseSpace;
            yield return (goalTag + ColorTagPrefix + TextHex + ">" + EscapeRichText(entry.Text) + ColorTagClose, LineKind.Text);
            yield break;
        }
        if (entry.Autonomous)
        {
            string autoTag = ColorTagPrefix + AutoActionHex + ">" + "RimAgent.Tag.AutoAction".Translate() + ColorTagCloseSpace;
            string body = ColorTagPrefix + TextHex + ">" + EscapeRichText(entry.Text) + ColorTagClose;
            yield return (autoTag + body, LineKind.Text);
            yield break;
        }
        if (!string.IsNullOrEmpty(entry.Text))
        {
            foreach (var line in RenderPlayer(entry.Text)) yield return line;
        }
    }

    private static bool ContainsAny(string text, params string[] keywords)
    {
        return !string.IsNullOrEmpty(text) && keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<(string Text, LineKind Kind)> RenderPlayer(string text)
    {
        bool yielded = false;
        foreach ((bool isTable, string content) in ReplyMarkdown.SplitRenderedSegments(text, RenderReply))
        {
            // 靠右的氣泡本身就標明是玩家說的，不再加標籤。
            yield return isTable
                ? (content, LineKind.Table)
                : (ColorTagPrefix + TextHex + ">" + content + ColorTagClose, LineKind.PlayerBubble);
            yielded = true;
        }
        if (!yielded)
        {
            yield return (ColorTagPrefix + TextHex + ">" + EscapeRichText(text) + ColorTagClose, LineKind.PlayerBubble);
        }
    }

    private static IEnumerable<(string Text, LineKind Kind)> RenderAssistant(TranscriptEntry entry)
    {
        string agentTag = ColorTagPrefix + AutoActionHex + ">" + "RimAgent.Tag.Agent".Translate() + ColorTagCloseSpace;
        bool tagged = false;
        foreach ((bool isTable, string content) in ReplyMarkdown.SplitRenderedSegments(entry.Text, RenderReply))
        {
            if (isTable)
            {
                // 表格不能帶前綴標籤；回覆以表格開頭時，標籤自成一行。
                if (!tagged) yield return (agentTag, LineKind.Text);
                tagged = true;
                yield return (content, LineKind.Table);
                continue;
            }
            yield return ((tagged ? string.Empty : agentTag) + ColorTagPrefix + TextHex + ">" + content + ColorTagClose, LineKind.Text);
            tagged = true;
        }
        if (!tagged)
        {
            yield return (agentTag + ColorTagPrefix + TextHex + ">" + "RimAgent.EmptyReply".Translate() + ColorTagClose, LineKind.Text);
        }
        if (entry.ToolsStripped)
        {
            yield return (ColorTagPrefix + NoticeHex + ">" + "RimAgent.ToolsStripped".Translate() + ColorTagClose, LineKind.Text);
        }
    }

    private static float AppendRecapLines(TranscriptEntry entry, float width, List<TranscriptLine> into, ref bool turnStart)
    {
        (string summary, IReadOnlyList<string> steps) = RunRecap.Parse(entry.Recap);
        float added = 0f;
        float textWidth = width - RecapPadX * 2f;
        if (summary.Length > 0)
        {
            string text = "<b>" + ColorTagPrefix + RecapHex + ">" + "RimAgent.Recap.Summary".Translate() + ColorTagClose + "</b>\n"
                + ColorTagPrefix + TextHex + ">" + EscapeRichText(summary) + ColorTagClose;
            added += AddRecapLine(entry, LineKind.Recap, text, MeasureRichHeight(text, textWidth), chips: null, into, ref turnStart);
        }
        if (steps.Count == 0) return added;
        string heading = "<b>" + ColorTagPrefix + RecapHex + ">" + "RimAgent.Recap.NextSteps".Translate() + ColorTagClose + "</b>";
        added += AddRecapLine(entry, LineKind.Recap, heading, MeasureRichHeight(heading, textWidth), chips: null, into, ref turnStart);
        float chipsHeight = LayoutNextStepChips(steps, textWidth, out List<NextStepChip> chips);
        added += AddRecapLine(entry, LineKind.NextSteps, text: null, chipsHeight, chips, into, ref turnStart);
        return added;
    }

    private static float AddRecapLine(
        TranscriptEntry entry,
        LineKind kind,
        string? text,
        float height,
        List<NextStepChip>? chips,
        List<TranscriptLine> into,
        ref bool turnStart)
    {
        into.Add(new TranscriptLine
        {
            Kind = kind,
            Text = text,
            PlainText = text?.StripTags(),
            Height = height,
            Entry = entry,
            TurnStart = turnStart,
            NextStepChips = chips
        });
        float added = height + EntryGap + (turnStart ? TurnGap : 0f);
        turnStart = false;
        return added;
    }

    private static float LayoutNextStepChips(IReadOnlyList<string> steps, float maxWidth, out List<NextStepChip> chips)
    {
        chips = new List<NextStepChip>(steps.Count);
        float availWidth = Mathf.Max(40f, maxWidth);
        float chrome = NextStepPadX * 2f + NextStepArrowWidth;
        float x = 0f;
        float y = 0f;
        float rowHeight = 0f;
        foreach (string step in steps)
        {
            string rich = ColorTagPrefix + TextHex + ">" + EscapeRichText(step) + ColorTagClose;
            float inner = Mathf.Min(Mathf.Ceil(MeasureRichWidth(rich)) + 1f, Mathf.Max(20f, availWidth - chrome));
            float chipWidth = inner + chrome;
            float chipHeight = MeasureRichHeight(rich, inner) + NextStepPadY * 2f;
            if (x > 0f && x + chipWidth > availWidth)
            {
                x = 0f;
                y += rowHeight + NextStepGapY;
                rowHeight = 0f;
            }
            chips.Add(new NextStepChip(rich, step, new Rect(x, y, chipWidth, chipHeight)));
            x += chipWidth + NextStepGapX;
            rowHeight = Mathf.Max(rowHeight, chipHeight);
        }
        return y + rowHeight;
    }

    private static void LayoutTable(ref TranscriptLine line, float width)
    {
        if (string.IsNullOrEmpty(line.Text))
        {
            line.Height = 0f;
            line.PlainText = string.Empty;
            return;
        }
        var segments = RimLLM.Mod.RimLLMMarkdownTable.Split(line.Text);
        IReadOnlyList<string[]>? rows = segments.Count > 0 ? segments[0].Rows : null;
        if (rows == null || rows.Count == 0)
        {
            line.Height = 0f;
            line.PlainText = string.Empty;
            return;
        }
        line.Table = RimLLM.Mod.RimLLMMarkdownTable.Layout(rows, width, RenderCell);
        line.Height = line.Table.Height;
        line.PlainText = line.Table.PlainText;
    }

    private static IEnumerable<(string Text, LineKind Kind)> RenderTool(TranscriptEntry entry, bool expanded, HashSet<int> combatNoted)
    {
        string arrow = ColorTagPrefix + SubTextHex + ">" + (expanded ? "▾" : "▸") + ColorTagCloseSpace;
        string tag = ColorTagPrefix + AutoActionHex + ">" + "RimAgent.Tag.Tool".Translate() + ColorTagCloseSpace;
        // 子代理的工具呼叫標上名稱，玩家才分得出是誰做的。
        if (!string.IsNullOrEmpty(entry.Agent))
        {
            tag += ColorTagPrefix + SubTextHex + ">[" + EscapeRichText(entry.Agent) + "]" + ColorTagCloseSpace;
        }
        string call = arrow + tag + ColorTagPrefix + (entry.Failed ? EmergencyHex : ToolCategoryHex(entry.ToolCategory)) + ">" + EscapeRichText(entry.ToolName) + ColorTagClose;
        if (entry.RiskCheck.Length > 0)
        {
            call += " " + ColorTagPrefix + (entry.Failed ? EmergencyHex : NoticeHex) + ">["
                + RiskLabel(entry.RiskCheck) + "]" + ColorTagClose;
        }
        yield return (call, LineKind.ToolHeader);
        if (expanded)
        {
            if (!string.IsNullOrEmpty(entry.Arguments))
            {
                yield return (ColorTagPrefix + SubTextHex + ">" + "RimAgent.Tool.Arguments".Translate()
                    + " " + EscapeRichText(entry.Arguments) + ColorTagClose, LineKind.Text);
            }

            string rawResult = entry.Result ?? string.Empty;
            string resultStr = rawResult.Length > MaxResultChars ? rawResult[..MaxResultChars] + "…" : rawResult;
            string resColorHex = entry.Failed ? EmergencyHex : SubTextHex;
            yield return (ColorTagPrefix + resColorHex + ">" + "RimAgent.Tool.Result".Translate()
                + " " + EscapeRichText(resultStr) + ColorTagClose, LineKind.Text);
        }

        if (entry.ToolCategory == ToolCategory.Combat && combatNoted.Add(entry.InstructionId))
        {
            string combatNote = ColorTagPrefix + NoticeHex + ">" + "RimAgent.CombatLatencyNote".Translate() + ColorTagClose;
            yield return (combatNote, LineKind.CombatNote);
        }
    }

    private static IEnumerable<(string Text, LineKind Kind)> RenderReasoning(TranscriptEntry entry)
    {
        string agent = string.IsNullOrEmpty(entry.Agent) ? string.Empty : "[" + EscapeRichText(entry.Agent) + "] ";
        yield return (ColorTagPrefix + ReasoningBodyHex + ">" + agent + "<i>" + EscapeRichText(entry.Text) + "</i>" + ColorTagClose, LineKind.Reasoning);
    }

    internal static string ToolCategoryHex(ToolCategory category)
    {
        return category switch
        {
            ToolCategory.Observe or ToolCategory.Memory or ToolCategory.Web or ToolCategory.Mcp => "9CC8EE",
            ToolCategory.Work or ToolCategory.Zone or ToolCategory.Production => "8FD694",
            ToolCategory.Build => "E8C170",
            ToolCategory.Combat => "FF9A6B",
            ToolCategory.Medical => "F29BC0",
            ToolCategory.Animal or ToolCategory.Prisoner => "B5D98A",
            ToolCategory.Trade => "D7B8FF",
            ToolCategory.Time or ToolCategory.Save => "C9CFF5",
            ToolCategory.Agents => "73CCFF",
            _ => TextHex,
        };
    }

    private static string RiskLabel(string risk)
    {
        return risk switch
        {
            "low" => (string)"RimAgent.Risk.Low".Translate(),
            "high" => (string)"RimAgent.Risk.High".Translate(),
            "unavailable" => (string)"RimAgent.Risk.Unavailable".Translate(),
            _ => EscapeRichText(risk),
        };
    }

    private static string EscapeRichText(string? value)
    {
        return (value ?? string.Empty).Replace('<', '＜').Replace('>', '＞');
    }

    private static string DescribeError(TranscriptEntry entry)
    {
        return entry.ErrorKind switch
        {
            AgentErrorKind.Cancelled => (string)"RimAgent.Error.Cancelled".Translate(),
            AgentErrorKind.Configuration => (string)"RimAgent.Error.Configuration".Translate(entry.Text),
            AgentErrorKind.Transient or AgentErrorKind.RateLimited => (string)"RimAgent.Error.Transient".Translate(entry.Text),
            AgentErrorKind.ContextTooLong => (string)"RimAgent.Error.ContextTooLong".Translate(),
            _ => (string)"RimAgent.Error.Unknown".Translate(entry.Text),
        };
    }

    private static bool? _markdownAvailable;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string RenderReply(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        if (_markdownAvailable == false) return text;
        try
        {
            // 先把 $...$／$$...$$ 數學轉成易讀純文字：框架的 Markdig 管線沒有數學擴充。
            string? rich = RimLLM.Mod.RimLLMMarkdown.ToRichText(LatexMath.ConvertMath(text));
            _markdownAvailable = true;
            return rich ?? text;
        }
        catch (Exception ex) when (ex is MissingMethodException || ex is TypeLoadException)
        {
            _markdownAvailable = false;
            return text;
        }
        catch (Exception)
        {
            return text;
        }
    }

    /// <summary>表格格子交給框架的格子轉換（保留「射擊 12**」這類熱情星號），再套上內文顏色。</summary>
    private static string RenderCell(string cell)
    {
        string math;
        try
        {
            math = LatexMath.ConvertMath(cell);
        }
        catch (RegexMatchTimeoutException)
        {
            // 病態輸入讓數學轉換逾時：這格就照原文顯示，不讓例外冒到繪製迴圈。
            math = cell;
        }
        return ColorTagPrefix + TextHex + ">" + RimLLM.Mod.RimLLMMarkdown.CellToRichText(math) + ColorTagClose;
    }

    private sealed class TextCache<TKey>
    {
        private bool _hasValue;
        private TKey? _key;
        private string _text = string.Empty;

        public string Get(TKey key, Func<TKey, string> build)
        {
            if (!_hasValue || !EqualityComparer<TKey?>.Default.Equals(_key, key))
            {
                _key = key;
                _text = build(key);
                _hasValue = true;
            }
            return _text;
        }
    }
}
