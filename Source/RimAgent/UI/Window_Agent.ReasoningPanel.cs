using System;
using RimAgent.Agent;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    private static readonly Texture2D AutoReasoningTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Sparkles");
    private static readonly Texture2D ResetTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Reset");

    internal sealed class ReasoningPanel : Window
    {
        private const float PanelWidth = 300f;
        private const float PanelHeight = 118f;
        private const float Pad = 14f;
        private const float TrackHeight = 30f;
        private const float KnobSize = 34f;

        /// <summary>滑軌只放明確的強度；「預設」由右上的重設鈕切回，「自動」由左上的星芒切換。</summary>
        internal static readonly ReasoningLevel[] Stops = [ReasoningLevel.Off, ReasoningLevel.Low, ReasoningLevel.Medium, ReasoningLevel.High];

        private static int _closedFrame = -1;
        private readonly Action _openModelMenu;
        private bool _dragging;

        public static bool ClosedThisFrame => _closedFrame == Time.frameCount;

        public override Vector2 InitialSize => new(PanelWidth, PanelHeight);
        protected override float Margin => 0f;

        private ReasoningPanel(Action openModelMenu, Vector2 position)
        {
            _openModelMenu = openModelMenu;
            layer = WindowLayer.GameUI;
            doWindowBackground = false;
            drawShadow = false;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = false;
            preventCameraMotion = false;
            closeOnAccept = false;
            soundAppear = null;
            windowRect = new Rect(position.x, position.y, PanelWidth, PanelHeight);
        }

        /// <param name="anchorBottomRight">彈窗右下角要對齊的螢幕座標（膠囊的右上方）。</param>
        public static void TogglePanel(Action openModelMenu, Vector2 anchorBottomRight)
        {
            ReasoningPanel existing = Find.WindowStack.WindowOfType<ReasoningPanel>();
            if (existing != null)
            {
                existing.Close(doCloseSound: false);
                return;
            }
            float x = Mathf.Clamp(anchorBottomRight.x - PanelWidth, 0f, Mathf.Max(0f, Verse.UI.screenWidth - PanelWidth));
            float y = Mathf.Clamp(anchorBottomRight.y - PanelHeight, 0f, Mathf.Max(0f, Verse.UI.screenHeight - PanelHeight));
            Find.WindowStack.Add(new ReasoningPanel(openModelMenu, new Vector2(x, y)));
        }

        protected override void SetInitialSizeAndPosition()
        {
            // 位置在建構時依膠囊算好；基底版本會把視窗置中。
        }

        public override void PostClose()
        {
            base.PostClose();
            MarkClosed();
        }

        private static void MarkClosed()
        {
            _closedFrame = Time.frameCount;
        }

        public override void DoWindowContents(Rect inRect)
        {
            RimAgentSettings? settings = RimAgentMod.Settings;
            if (settings == null)
            {
                Close(doCloseSound: false);
                return;
            }
            DrawRoundedBox(inRect, new Color(0.15f, 0.15f, 0.15f, 0.98f), ControlBorderColor, 16f);
            bool routing = settings.reasoningRouting;

            float iconRow = Pad - 2f;
            var auto = new Rect(Pad - 4f, iconRow, WindowControlSize, WindowControlSize);
            if (DecisionServiceFactory.CanUseDecisionModel()
                && IconButton(auto, AutoReasoningTex, 18f, "RimAgent.Reasoning.RoutingTip".Translate(), routing, new IconButtonStyle(DropdownHoverColor, ActiveIcon: ToolActionColor)))
            {
                if (routing) SetReasoning(settings, settings.reasoning);
                else SetReasoningRouting(settings);
            }
            var reset = new Rect(inRect.width - Pad + 4f - WindowControlSize, iconRow, WindowControlSize, WindowControlSize);
            if (IconButton(reset, ResetTex, 18f, "RimAgent.Reasoning.ResetTip".Translate(), active: false, new IconButtonStyle(DropdownHoverColor)))
            {
                SetReasoning(settings, ReasoningLevel.Auto);
            }

            string level = routing ? "RimAgent.Reasoning.Routing".Translate().ToString() : ReasoningLabel(settings.reasoning);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(auto.xMax, iconRow, reset.x - auto.xMax, 24f), level);

            string model = ModelShortName(settings.agentModel) + "  ›";
            Text.Font = GameFont.Tiny;
            float modelWidth = Mathf.Min(Text.CalcSize(model).x + 16f, inRect.width - Pad * 2f);
            var modelRect = new Rect(inRect.center.x - modelWidth / 2f, iconRow + 24f, modelWidth, 20f);
            bool modelHover = Mouse.IsOver(modelRect);
            if (modelHover) DrawRoundedBox(modelRect, DropdownHoverColor, Color.clear, 6f);
            GUI.color = modelHover ? TitleColor : ToolTextColor;
            Widgets.Label(modelRect, model.Truncate(modelWidth));
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(modelRect, string.IsNullOrEmpty(settings.agentModel) ? "RimAgent.Model.DefaultTip".Translate().ToString() : settings.agentModel);
            if (Widgets.ButtonInvisible(modelRect)) _openModelMenu();

            var track = new Rect(Pad, inRect.height - Pad - TrackHeight, inRect.width - Pad * 2f, TrackHeight);
            DrawSlider(track, settings, routing);
        }

        private void DrawSlider(Rect track, RimAgentSettings settings, bool routing)
        {
            int index = routing ? -1 : Array.IndexOf(Stops, settings.reasoning);
            float stopSpacing = (track.width - TrackHeight) / (Stops.Length - 1);
            float StopX(int i) => track.x + TrackHeight / 2f + stopSpacing * i;

            DrawRoundedBox(track, new Color(0.24f, 0.24f, 0.24f), Color.clear, TrackHeight / 2f);
            if (index >= 0) DrawRoundedBox(new Rect(track.x, track.y, StopX(index) - track.x + TrackHeight / 2f, track.height), ToolActionColor, Color.clear, TrackHeight / 2f);
            for (int i = 0; i < Stops.Length; i++)
            {
                if (i == index) continue;
                Color dot = i < index ? new Color(1f, 1f, 1f, 0.55f) : new Color(1f, 1f, 1f, 0.30f);
                DrawRoundedBox(new Rect(StopX(i) - 2.5f, track.center.y - 2.5f, 5f, 5f), dot, Color.clear, 2.5f);
                TooltipHandler.TipRegion(new Rect(StopX(i) - stopSpacing / 2f, track.y, stopSpacing, track.height), ReasoningLabel(Stops[i]));
            }
            if (index >= 0)
            {
                var knob = new Rect(StopX(index) - KnobSize / 2f, track.center.y - KnobSize / 2f, KnobSize, KnobSize);
                DrawRoundedBox(knob, Color.white, Color.clear, KnobSize / 2f);
            }

            HandleSliderDrag(track, settings, index, stopSpacing, StopX(0));
        }

        private void HandleSliderDrag(Rect track, RimAgentSettings settings, int index, float stopSpacing, float firstStopX)
        {
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && Mouse.IsOver(track.ExpandedBy(0f, 6f))) _dragging = true;
            if (_dragging && (e.type == EventType.MouseDown || e.type == EventType.MouseDrag))
            {
                int nearest = Mathf.Clamp(Mathf.RoundToInt((e.mousePosition.x - firstStopX) / stopSpacing), 0, Stops.Length - 1);
                if (nearest != index) SetReasoning(settings, Stops[nearest]);
                e.Use();
            }
            if (e.rawType == EventType.MouseUp) _dragging = false;
        }
    }
}
