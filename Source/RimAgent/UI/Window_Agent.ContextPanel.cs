using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RimAgent.Agent;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    /// <summary>各類別是字元估算；供應商有回報總量時按比例縮放，只看分布不看絕對精準度。</summary>
    internal sealed class ContextPanel : ComposerPopupPanel
    {
        private const float PanelWidth = 340f;
        private const float RowHeight = 22f;
        private const float Pad = 12f;
        private const float BarHeight = 8f;
        /// <summary>估算每隔多久重算一次（組系統提示不便宜，不每幀做）。</summary>
        private const float RefreshSeconds = 1f;

        private static readonly Dictionary<string, Color> PartColors = new(StringComparer.Ordinal)
        {
            ["SystemPrompt"] = new Color(0.90f, 0.55f, 0.20f),
            ["Tools"] = new Color(0.15f, 0.70f, 0.55f),
            ["ToolPacks"] = new Color(0.55f, 0.80f, 0.35f),
            ["Subagents"] = new Color(0.75f, 0.50f, 0.90f),
            ["Memory"] = new Color(0.85f, 0.75f, 0.30f),
            ["UserMessages"] = new Color(0.35f, 0.60f, 0.95f),
            ["AssistantMessages"] = new Color(0.55f, 0.78f, 1f),
            ["ToolCalls"] = new Color(0.65f, 0.68f, 0.72f),
            ["ToolResults"] = new Color(0.45f, 0.48f, 0.52f),
            ["Messages"] = new Color(0.35f, 0.60f, 0.95f),
            ["DeferredPacks"] = new Color(0.32f, 0.34f, 0.38f)
        };
        private static readonly Color FreeColor = new(0.20f, 0.23f, 0.27f);
        internal static IEnumerable<string> PartKeys => PartColors.Keys;
        private static readonly string[] MessageKeys = ["UserMessages", "AssistantMessages", "ToolCalls", "ToolResults"];
        private bool _messagesExpanded;

        private readonly ColonyAgentSession _session;
        private IReadOnlyList<ColonyAgentSession.ContextPart> _parts = [];
        private float _nextRefresh;

        private IReadOnlyList<ColonyAgentSession.ContextPart>? _viewSource;
        private long? _viewTotal;
        private long _viewUsed;
        private List<ColonyAgentSession.ContextPart> _viewGrouped = [];
        private List<ColonyAgentSession.ContextPart> _viewMessages = [];
        private List<ColonyAgentSession.ContextPart> _viewDeferred = [];

        // IMGUI 每幀會呼叫好幾次；只在明細或真實總數變了才重算。
        private void RefreshView(long? total)
        {
            if (ReferenceEquals(_viewSource, _parts) && _viewTotal == total) return;
            _viewSource = _parts;
            _viewTotal = total;
            IReadOnlyList<ColonyAgentSession.ContextPart> all = ColonyAgentSession.ReconcileParts(_parts, total);
            List<ColonyAgentSession.ContextPart> parts = [.. all.Where(p => !p.Deferred)];
            _viewUsed = parts.Sum(p => p.Tokens);
            _viewMessages = [.. parts.Where(p => MessageKeys.Contains(p.Key))];
            _viewGrouped = GroupMessages(parts, _viewMessages);
            _viewDeferred = [.. all.Where(p => p.Deferred && p.Count > 0)];
        }

        public override Vector2 InitialSize => new(PanelWidth, 420f);

        private ContextPanel(ColonyAgentSession session, Vector2 position, float anchorBottom)
            : base(new Rect(position.x, position.y, PanelWidth, 420f), anchorBottom)
        {
            _session = session;
        }

        public static void ToggleContextPanel(ColonyAgentSession session, Vector2 anchorBottomRight)
        {
            ContextPanel existing = Find.WindowStack.WindowOfType<ContextPanel>();
            if (existing != null)
            {
                existing.Close(doCloseSound: false);
                return;
            }
            float x = Mathf.Clamp(anchorBottomRight.x - PanelWidth, 0f, Mathf.Max(0f, Verse.UI.screenWidth - PanelWidth));
            float y = Mathf.Clamp(anchorBottomRight.y - 420f, 0f, Mathf.Max(0f, Verse.UI.screenHeight - 420f));
            Find.WindowStack.Add(new ContextPanel(session, new Vector2(x, y), anchorBottomRight.y));
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (!EnsureSessionAndRefresh()) return;

            ColonyAgentSession.ContextStatus status = _session.GetContextStatus();
            RefreshView(status.ProjectedInputTokens);
            long used = status.ProjectedInputTokens ?? _viewUsed;
            long? window = status.ContextWindow;

            DrawRoundedBox(inRect, BgColor, BorderColor, WindowRadius);
            float y = Pad;
            float width = inRect.width - Pad * 2f;

            y = DrawUsageOverview(y, width, used, window);

            y = DrawUsageBar(y, width, _viewGrouped, used, window, status);

            y = DrawPartsDetail(y, width, _viewGrouped, _viewMessages, used, window);
            foreach (ColonyAgentSession.ContextPart deferred in _viewDeferred)
            {
                y = DrawRow(RowRect(y, width), PartColors[deferred.Key], PartLabel(deferred), deferred.Tokens, window: null, exact: false);
            }

            y = DrawTelemetrySection(y, width, status.Telemetry);

            y += 6f;
            Widgets.DrawBoxSolid(new Rect(Pad, y, width, 1f), DividerColor);
            y += 8f;

            GUI.color = ToolTextColor;
            Text.Font = GameFont.Tiny;
            string compact;
            if (!status.AutoCompactEnabled)
            {
                compact = "RimAgent.ContextPanel.CompactOff".Translate();
            }
            else if (status.CompactBudget is { } budget)
            {
                compact = "RimAgent.ContextPanel.CompactAt".Translate(status.Threshold, FormatTokens(budget), FormatTokens(Math.Max(0, budget - used)));
            }
            else
            {
                compact = "RimAgent.ContextPanel.CompactUnknown".Translate(status.Threshold);
            }
            float compactHeight = Text.CalcHeight(compact, width);
            Widgets.Label(new Rect(Pad, y, width, compactHeight), compact);
            y += compactHeight + 4f;

            string note = status.LastInputTokens.HasValue
                ? "RimAgent.ContextPanel.NoteScaled".Translate()
                : "RimAgent.ContextPanel.NoteEstimated".Translate();
            GUI.color = ControlBorderColor;
            float noteHeight = Text.CalcHeight(note, width);
            Widgets.Label(new Rect(Pad, y, width, noteHeight), note);
            y += noteHeight + Pad;
            GUI.color = Color.white;
            Text.Font = GameFont.Small;

            SyncAnchoredHeight(y);
        }

        private static float DrawTelemetrySection(float y, float width, ColonyAgentSession.PerformanceTelemetry telemetry)
        {
            y += 6f;
            Widgets.DrawBoxSolid(new Rect(Pad, y, width, 1f), DividerColor);
            y += 6f;

            string cacheValue;
            Color cacheColor;
            if (telemetry.LastCacheHitRate is { } cacheRate)
            {
                int pct = Mathf.RoundToInt((float)(cacheRate * 100.0));
                cacheValue = pct.ToString(CultureInfo.InvariantCulture) + "%";
                if (telemetry.SessionCacheHitRate is { } sessionRate)
                {
                    int sessionPct = Mathf.RoundToInt((float)(sessionRate * 100.0));
                    cacheValue += " (" + "RimAgent.ContextPanel.SessionRate".Translate(sessionPct) + ")";
                }
                cacheColor = CacheHitColor(cacheRate);
            }
            else
            {
                cacheValue = "RimAgent.ContextPanel.NotReported".Translate();
                cacheColor = MutedTextColor;
            }
            y = DrawTelemetryRow(y, width, "RimAgent.ContextPanel.CacheHit".Translate(), cacheValue, cacheColor);

            string speedValue;
            Color speedColor;
            if (telemetry.LastTokensPerSecond is { } speed)
            {
                speedValue = FormatTokPerSec(speed);
                if (telemetry.SessionTokensPerSecond is { } avg)
                {
                    speedValue += " (" + "RimAgent.ContextPanel.SessionAvg".Translate(avg.ToString("0.0", CultureInfo.InvariantCulture)) + ")";
                }
                speedColor = ToolActionColor;
            }
            else
            {
                speedValue = "—";
                speedColor = MutedTextColor;
            }
            y = DrawTelemetryRow(y, width, "RimAgent.ContextPanel.TokenSpeed".Translate(), speedValue, speedColor);
            return y;
        }

        private static float DrawTelemetryRow(float y, float width, string label, string value, Color valueColor)
        {
            var row = new Rect(Pad, y, width, RowHeight);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = ToolTextColor;
            Widgets.Label(row, label);
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = valueColor;
            Widgets.Label(row, value);
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
            return row.yMax;
        }

        private bool EnsureSessionAndRefresh()
        {
            if (RimAgentGameComponent.Active?.Session != _session)
            {
                Close(doCloseSound: false);
                return false;
            }
            if (Time.realtimeSinceStartup >= _nextRefresh)
            {
                _nextRefresh = Time.realtimeSinceStartup + RefreshSeconds;
                _parts = _session.GetContextBreakdown();
            }
            return true;
        }

        private static float DrawUsageOverview(float y, float width, long used, long? window)
        {
            Text.Font = GameFont.Small;
            GUI.color = TitleColor;
            Widgets.Label(new Rect(Pad, y, width, 24f), "RimAgent.ContextPanel.Title".Translate());
            y += 26f;

            string usedLabel = window is > 0
                ? "RimAgent.ContextPanel.Used".Translate(Mathf.RoundToInt(100f * used / window.Value)).ToString()
                : "RimAgent.ContextPanel.WindowUnknown".Translate().ToString();
            GUI.color = Color.white;
            Widgets.Label(new Rect(Pad, y, width, 24f), usedLabel);
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = ToolTextColor;
            Widgets.Label(new Rect(Pad, y, width, 24f), window is > 0 ? FormatTokens(used) + " / " + FormatTokens(window.Value) : FormatTokens(used));
            Text.Anchor = TextAnchor.UpperLeft;
            y += 26f;
            return y;
        }

        private static float DrawUsageBar(float y, float width, IReadOnlyList<ColonyAgentSession.ContextPart> parts, long used, long? window, ColonyAgentSession.ContextStatus status)
        {
            var bar = new Rect(Pad, y, width, BarHeight);
            DrawRoundedBox(bar, FreeColor, Color.clear, BarHeight / 2f);
            double total = window is > 0 ? window.Value : Math.Max(1, used);
            float x = bar.x;
            foreach (ColonyAgentSession.ContextPart part in parts)
            {
                float w = (float)(bar.width * Math.Min(1d, part.Tokens / total));
                if (w < 0.5f) continue;
                w = Mathf.Min(w, bar.xMax - x);
                Widgets.DrawBoxSolid(new Rect(x, bar.y, w, bar.height), PartColors[part.Key]);
                x += w + 1f;
                if (x >= bar.xMax) break;
            }
            if (window is > 0 && status.AutoCompactEnabled && status.CompactBudget is { } budget)
            {
                float mark = bar.x + bar.width * (float)budget / window.Value;
                Widgets.DrawBoxSolid(new Rect(mark - 1f, bar.y - 3f, 2f, bar.height + 6f), PauseColor);
            }
            return y + BarHeight + 12f;
        }

        /// <summary>玩家訊息、Agent 回覆、工具呼叫與結果合成一列「訊息」，排在最前；其餘照原順序。</summary>
        private static List<ColonyAgentSession.ContextPart> GroupMessages(IReadOnlyList<ColonyAgentSession.ContextPart> parts, List<ColonyAgentSession.ContextPart> messages)
        {
            List<ColonyAgentSession.ContextPart> grouped = [.. parts.Where(p => !MessageKeys.Contains(p.Key))];
            grouped.Insert(0, new ColonyAgentSession.ContextPart("Messages", messages.Sum(p => p.Tokens), exact: messages.TrueForAll(p => p.Exact)));
            return grouped;
        }

        private float DrawPartsDetail(float y, float width, IReadOnlyList<ColonyAgentSession.ContextPart> grouped, IReadOnlyList<ColonyAgentSession.ContextPart> messages, long used, long? window)
        {
            Text.Font = GameFont.Small;
            foreach (ColonyAgentSession.ContextPart part in grouped)
            {
                if (part.Key != "Messages")
                {
                    y = DrawRow(RowRect(y, width), PartColors[part.Key], PartLabel(part), part.Tokens, window, part.Exact);
                    continue;
                }
                var header = new Rect(Pad, y, width, RowHeight);
                y = DrawRow(RowRect(y, width), PartColors[part.Key], (_messagesExpanded ? "▾ " : "▸ ") + PartLabel(part), part.Tokens, window, part.Exact);
                if (Widgets.ButtonInvisible(header)) _messagesExpanded = !_messagesExpanded;
                if (!_messagesExpanded) continue;
                foreach (ColonyAgentSession.ContextPart sub in messages)
                {
                    y = DrawRow(RowRect(y, width, indent: 16f), PartColors[sub.Key], PartLabel(sub), sub.Tokens, window, sub.Exact);
                }
            }
            if (window is > 0)
            {
                y = DrawRow(RowRect(y, width), FreeColor, "RimAgent.ContextPanel.Free".Translate(), Math.Max(0, window.Value - used), window, exact: true);
            }
            return y;
        }

        private static Rect RowRect(float y, float width, float indent = 0f) => new(Pad + indent, y, width - indent, RowHeight);

        private static float DrawRow(Rect row, Color color, string label, long tokens, long? window, bool exact)
        {
            var swatch = new Rect(row.x, row.y + 6f, 10f, 10f);
            DrawRoundedBox(swatch, color, Color.clear, 2f);
            GUI.color = new Color(0.90f, 0.93f, 0.96f);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(row.x + 18f, row.y, row.width - 140f, row.height), label);
            Text.Anchor = TextAnchor.MiddleRight;
            GUI.color = ToolTextColor;
            Widgets.Label(new Rect(row.xMax - 122f, row.y, 66f, row.height), (exact ? string.Empty : "~") + FormatTokens(tokens));
            string percent = window is > 0 ? (100.0 * tokens / window.Value).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—";
            Widgets.Label(new Rect(row.xMax - 56f, row.y, 56f, row.height), percent);
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
            return row.yMax;
        }

        private static string PartLabel(ColonyAgentSession.ContextPart part)
        {
            string name = ("RimAgent.ContextPanel.Part." + part.Key).Translate();
            return part.Count > 0 ? name + " (" + part.Count.ToString(CultureInfo.CurrentCulture) + ")" : name;
        }

        private static string FormatTokens(long tokens)
        {
            return tokens >= 1000 ? (tokens / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k" : tokens.ToString(CultureInfo.InvariantCulture);
        }
    }
}
