using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using RimAgent.Agent;
using RimAgent.Tools;
using RimAgent.UI;
using RimLLM_Framework;
using RimLLM_Framework.Manager.Services;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent;

public partial class RimAgentMod
{
    private static void DrawSectionHeader(Listing_Standard listing, string title, string hint)
    {
        listing.Gap(18f);
        Rect row = listing.GetRect(30f);
        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = Gold;
        Widgets.Label(row, title);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        DrawHint(listing, hint, 0f, Dim);
        listing.Gap(4f);
    }

    private static void DrawHint(Listing_Standard listing, string text, float indent, Color color)
    {
        Text.Font = GameFont.Tiny;
        float width = listing.ColumnWidth - indent;
        Rect rect = listing.GetRect(Text.CalcHeight(text, width));
        GUI.color = color;
        Widgets.Label(new Rect(rect.x + indent, rect.y, width, rect.height), text);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
    }

    private static void DrawToggleRow(Listing_Standard listing, ref bool value, string label, string desc, string tip, float indent, bool disabled = false)
    {
        float textX = indent + 34f;
        float textWidth = listing.ColumnWidth - textX;
        Text.Font = GameFont.Tiny;
        float descHeight = Text.CalcHeight(desc, textWidth);
        Text.Font = GameFont.Small;
        Rect row = listing.GetRect(24f + descHeight + 6f);
        var hit = new Rect(row.x + indent, row.y, row.width - indent, row.height);
        Widgets.CheckboxDraw(hit.x + 4f, row.y + 2f, value, disabled);
        GUI.color = disabled ? Dim : Color.white;
        Widgets.Label(new Rect(row.x + textX, row.y + 1f, textWidth, 24f), label);
        Text.Font = GameFont.Tiny;
        GUI.color = disabled ? new Color(Dim.r, Dim.g, Dim.b, 0.6f) : Dim;
        Widgets.Label(new Rect(row.x + textX, row.y + 24f, textWidth, descHeight), desc);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        if (Mouse.IsOver(hit))
        {
            if (!disabled) Widgets.DrawHighlight(hit);
            if (!string.IsNullOrEmpty(tip)) TooltipHandler.TipRegion(hit, tip);
        }
        if (!disabled && Widgets.ButtonInvisible(hit)) value = !value;
        listing.Gap(4f);
    }
}
