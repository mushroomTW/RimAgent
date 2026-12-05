using System.Collections.Generic;
using System.Globalization;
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
    private const int GaugeTexSize = 34;

    private static readonly Dictionary<int, Texture2D> GaugeArcTex = [];

    private static void DrawContextGauge(Rect rect, ColonyAgentSession.ContextStatus status)
    {
        if (Event.current.type != EventType.Repaint) return;
        Color old = GUI.color;
        GUI.color = ControlBorderColor;
        GUI.DrawTexture(rect, GetGaugeArc(100));
        if (status.LastInputTokens.HasValue && status.ContextWindow is > 0)
        {
            float ratio = Mathf.Clamp01((float)status.LastInputTokens.Value / status.ContextWindow.Value);
            int percent = Mathf.Clamp(Mathf.CeilToInt(ratio * 100f), ratio > 0f ? 1 : 0, 100);
            if (percent >= 90) GUI.color = EmergencyColor;
            else if (status.AutoCompactEnabled && percent >= status.Threshold) GUI.color = PauseColor;
            else GUI.color = ToolActionColor;
            if (percent > 0) GUI.DrawTexture(rect, GetGaugeArc(percent));
        }
        GUI.color = old;
    }

    private static Texture2D GetGaugeArc(int percent)
    {
        if (GaugeArcTex.TryGetValue(percent, out Texture2D? cached)) return cached;
        const int size = GaugeTexSize;
        const float half = size / 2f;
        const float outer = half - 1f;
        const float inner = outer - 5f;
        float limit = percent / 100f;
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
            float dx = x + 0.5f - half;
            float dy = y + 0.5f - half; // 貼圖 y 向上
            float distance = Mathf.Sqrt(dx * dx + dy * dy);
            float alpha = Mathf.Clamp01(outer + 0.5f - distance) * Mathf.Clamp01(distance - inner + 0.5f);
            float angle = Mathf.Atan2(dx, dy);
            if (angle < 0f) angle += Mathf.PI * 2f;
            if (angle / (Mathf.PI * 2f) > limit) alpha = 0f;
            pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
        }
        }
        texture.SetPixels(pixels);
        texture.Apply();
        GaugeArcTex[percent] = texture;
        return texture;
    }

    private static readonly Texture2D CloseTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Close");
    private static readonly Texture2D MinusTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Minus");

    private float DrawWindowControls(float right, float y, ColonyAgentSession session, bool sidebarShown)
    {
        var close = new Rect(right - WindowControlSize, y, WindowControlSize, WindowControlSize);
        if (IconButton(close, CloseTex, 16f, tip: null, active: false, new IconButtonStyle(CloseButHoverColor, HoverIcon: EmergencyColor)))
        {
            Close();
            return close.x;
        }

        var collapse = new Rect(close.x - WindowControlSize - 2f, y, WindowControlSize, WindowControlSize);
        if (IconButton(collapse, MinusTex, 16f, "RimAgent.Window.CollapseTip".Translate(), active: false, new IconButtonStyle(DropdownHoverColor)))
        {
            Collapse(session);
            return collapse.x;
        }

        var sidebar = new Rect(collapse.x - WindowControlSize - 2f, y, WindowControlSize, WindowControlSize);
        string tip = (sidebarShown ? "RimAgent.Plan.CloseTip" : "RimAgent.Plan.OpenTip").Translate();
        if (IconButton(sidebar, SidebarToggleTex, 18f, tip, active: false, new IconButtonStyle(DropdownHoverColor))) ToggleSidebar();

        var gauge = new Rect(sidebar.x - WindowControlSize - 2f, y, WindowControlSize, WindowControlSize);
        DrawContextGaugeButton(gauge, session);
        return gauge.x;
    }

    private void DrawContextGaugeButton(Rect button, ColonyAgentSession session)
    {
        ColonyAgentSession.ContextStatus status = session.GetContextStatus();
        if (Mouse.IsOver(button)) DrawRoundedBox(button, DropdownHoverColor, Color.clear, 8f);
        var gaugeRect = new Rect(button.center.x - 8.5f, button.center.y - 8.5f, 17f, 17f);
        DrawContextGauge(gaugeRect, status);
        // 面板開著時點圓盤：按下就被「點外面關閉」關掉，放開時按鈕才觸發，不擋會立刻又開回來。
        if (Event.current.type == EventType.MouseDown && Mouse.IsOver(button))
            _gaugeClosedPanel = ContextPanel.ClosedThisFrame;
        if (Widgets.ButtonInvisible(button) && !_gaugeClosedPanel)
        {
            ContextPanel.ToggleContextPanel(session, new Vector2(windowRect.x + button.xMax, windowRect.y + button.yMax + 6f));
        }
        if (Mouse.IsOver(button)) DrawContextGaugeTooltip(button, status);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private static void DrawContextGaugeTooltip(Rect gaugeRect, ColonyAgentSession.ContextStatus status)
    {
        string compact = status.AutoCompactEnabled
            ? "RimAgent.Context.CompactOn".Translate(status.Messages, status.Threshold)
            : "RimAgent.Context.CompactOff".Translate(status.Messages);
        string window = status.ContextWindow.HasValue
            ? "RimAgent.Context.WindowKnown".Translate(status.ContextWindow.Value.ToString("N0", CultureInfo.InvariantCulture))
            : "RimAgent.Context.WindowUnknown".Translate();
        TooltipHandler.TipRegion(gaugeRect, "RimAgent.Context.Tooltip".Translate(window, compact));
    }
}
