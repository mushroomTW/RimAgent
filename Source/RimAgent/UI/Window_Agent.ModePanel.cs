using System;
using System.Collections.Generic;
using System.Linq;
using RimAgent.Agent;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    internal abstract class ComposerPopupPanel : Window
    {
        private static readonly Dictionary<Type, int> ClosedFrames = [];
        protected float AnchorBottom { get; }
        protected override float Margin => 0f;

        protected ComposerPopupPanel(Rect rect, float anchorBottom = 0f)
        {
            AnchorBottom = anchorBottom;
            layer = WindowLayer.GameUI;
            doWindowBackground = false;
            drawShadow = false;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = false;
            preventCameraMotion = false;
            closeOnAccept = false;
            soundAppear = null;
            windowRect = rect;
        }

        public static bool ClosedThisFrame<T>() where T : ComposerPopupPanel =>
            ClosedFrames.TryGetValue(typeof(T), out int frame) && frame == Time.frameCount;

        public static void CloseAll()
        {
            foreach (ComposerPopupPanel panel in Find.WindowStack.Windows.OfType<ComposerPopupPanel>().ToArray())
            {
                panel.Close(doCloseSound: false);
            }
        }

        protected override void SetInitialSizeAndPosition()
        {
            // 位置在建構時依錨點算好；基底版本會把視窗置中。
        }

        public override void PostClose()
        {
            base.PostClose();
            ClosedFrames[GetType()] = Time.frameCount;
        }

        protected void SyncAnchoredHeight(float totalHeight)
        {
            if (Mathf.Abs(windowRect.height - totalHeight) <= 0.5f) return;
            windowRect.height = totalHeight;
            windowRect.y = Mathf.Clamp(AnchorBottom - totalHeight, 0f, Mathf.Max(0f, Verse.UI.screenHeight - totalHeight));
        }
    }

    internal sealed class ModePanel : ComposerPopupPanel
    {
        private const float PanelWidth = 280f;
        private const float Pad = 6f;
        private const float RowGap = 2f;
        private const float RowPadX = 10f;
        private const float RowPadY = 6f;

        private static readonly AgentMode[] Modes = [AgentMode.Confirm, AgentMode.Execute, AgentMode.Auto, AgentMode.Autonomous];
        private static readonly Color ActiveRowFill = new(0.62f, 0.70f, 1f, 0.14f);

        private readonly RimAgentSettings _settings;

        public override Vector2 InitialSize => new(PanelWidth, 220f);

        private ModePanel(RimAgentSettings settings, Vector2 position, float anchorBottom)
            : base(new Rect(position.x, position.y, PanelWidth, 220f), anchorBottom)
        {
            _settings = settings;
        }

        public static void TogglePanel(RimAgentSettings settings, Vector2 anchorBottomLeft)
        {
            ModePanel existing = Find.WindowStack.WindowOfType<ModePanel>();
            if (existing != null)
            {
                existing.Close(doCloseSound: false);
                return;
            }
            float x = Mathf.Clamp(anchorBottomLeft.x, 0f, Mathf.Max(0f, Verse.UI.screenWidth - PanelWidth));
            float y = Mathf.Clamp(anchorBottomLeft.y - 220f, 0f, Mathf.Max(0f, Verse.UI.screenHeight - 220f));
            Find.WindowStack.Add(new ModePanel(settings, new Vector2(x, y), anchorBottomLeft.y));
        }

        public override void DoWindowContents(Rect inRect)
        {
            DrawRoundedBox(inRect, new Color(0.15f, 0.15f, 0.15f, 0.98f), ControlBorderColor, 14f);
            float y = Pad;
            float rowWidth = inRect.width - Pad * 2f;
            float textWidth = rowWidth - RowPadX * 2f - 14f;

            foreach (AgentMode mode in Modes)
            {
                string title = ModeLabel(mode);
                string desc = ModeDescription(mode);
                Text.Font = GameFont.Tiny;
                float titleH = Mathf.Max(16f, Text.CalcHeight(title, textWidth));
                float descH = Text.CalcHeight(desc, textWidth);
                float rowHeight = RowPadY * 2f + titleH + 2f + descH;

                var row = new Rect(Pad, y, rowWidth, rowHeight);
                bool active = _settings.mode == mode;
                bool hover = Mouse.IsOver(row);
                if (active) DrawRoundedBox(row, ActiveRowFill, Color.clear, 10f);
                else if (hover) DrawRoundedBox(row, DropdownHoverColor, Color.clear, 10f);

                if (active)
                {
                    DrawRoundedBox(new Rect(row.x + RowPadX, row.y + RowPadY + 5f, 6f, 6f), ToolActionColor, Color.clear, 3f);
                }

                float textX = row.x + RowPadX + 14f;
                GUI.color = active || hover ? TitleColor : ToolTextColor;
                Widgets.Label(new Rect(textX, row.y + RowPadY, textWidth, titleH), title);
                GUI.color = MutedTextColor;
                Widgets.Label(new Rect(textX, row.y + RowPadY + titleH + 2f, textWidth, descH), desc);
                GUI.color = Color.white;

                if (Widgets.ButtonInvisible(row))
                {
                    SetMode(_settings, mode);
                    Close(doCloseSound: false);
                    Text.Font = GameFont.Small;
                    return;
                }
                y += rowHeight + RowGap;
            }
            Text.Font = GameFont.Small;

            SyncAnchoredHeight(y - RowGap + Pad);
        }
    }
}
