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
        GUI.color = new Color(0.32f, 0.32f, 0.32f);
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

    private float DrawWindowControls(float right, float y, ColonyAgentSession session, bool sidebarShown, bool allowClose)
    {
        float nextRight = right;
        if (allowClose)
        {
            var close = new Rect(nextRight - WindowControlSize, y, WindowControlSize, WindowControlSize);
            if (IconButton(close, CloseTex, 16f, tip: null, active: false, new IconButtonStyle(CloseButHoverColor, HoverIcon: EmergencyColor)))
            {
                Close();
                return close.x;
            }
            nextRight = close.x - 2f;
        }

        var collapse = new Rect(nextRight - WindowControlSize, y, WindowControlSize, WindowControlSize);
        if (IconButton(collapse, MinusTex, 16f, "RimAgent.Window.CollapseTip".Translate(), active: false, new IconButtonStyle(DropdownHoverColor)))
        {
            Collapse(session);
            return collapse.x;
        }

        var sidebar = new Rect(collapse.x - WindowControlSize - 2f, y, WindowControlSize, WindowControlSize);
        string tip = (sidebarShown ? "RimAgent.Plan.CloseTip" : "RimAgent.Plan.OpenTip").Translate();
        if (IconButton(sidebar, SidebarToggleTex, 18f, tip, active: false, new IconButtonStyle(DropdownHoverColor))) ToggleSidebar();
        return sidebar.x;
    }
}
