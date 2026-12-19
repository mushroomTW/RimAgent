using System.Diagnostics.CodeAnalysis;
using RimAgent.Tools;
using RimAgent.UI;
using UnityEngine;
using Verse;

namespace RimAgent;

public partial class RimAgentMod
{
    private static void DrawPresetCards(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        RimAgentSettings.PermissionPreset? current = settings.MatchPreset();
        Rect row = listing.GetRect(PresetCardHeight);
        float width = (row.width - PresetCardGap * (Presets.Length - 1)) / Presets.Length;
        for (int i = 0; i < Presets.Length; i++)
        {
            RimAgentSettings.PermissionPreset preset = Presets[i];
            var card = new Rect(row.x + i * (width + PresetCardGap), row.y, width, row.height);
            DrawPresetCard(settings, card, preset, current == preset);
        }
        if (current == null)
        {
            listing.Gap(6f);
            DrawHint(listing, "RimAgent.Settings.PresetCustomNote".Translate(), 0f, Window_Agent.NoticeColor);
        }
    }

    private static void DrawPresetCard(RimAgentSettings settings, Rect card, RimAgentSettings.PermissionPreset preset, bool on)
    {
        bool hover = Mouse.IsOver(card);
        Color fill = Dialog_AgentSettings.PickCardFill(on, Dialog_AgentSettings.ActiveAccentFill, hover);
        Color border = on ? Window_Agent.ToolActionColor : Window_Agent.ControlBorderColor;
        Window_Agent.DrawRoundedBox(card, fill, border, 12f);

        Rect inner = card.ContractedBy(14f, 12f);
        string key = PresetKey(preset);
        if (preset == RimAgentSettings.PermissionPreset.All) DrawPresetDefaultTag(card, on);
        GUI.color = on ? Window_Agent.ToolActionColor : Window_Agent.TitleColor;
        Widgets.Label(new Rect(inner.x, inner.y, inner.width, 24f), key.Translate());
        GUI.color = Window_Agent.MutedTextColor;
        Text.Font = GameFont.Tiny;
        Widgets.Label(new Rect(inner.x, inner.y + 26f, inner.width, inner.height - 26f), (key + "Desc").Translate());
        Text.Font = GameFont.Small;
        GUI.color = Color.white;

        if (Widgets.ButtonInvisible(card)) settings.ApplyPreset(preset);
    }

    private static void DrawPresetDefaultTag(Rect card, bool on)
    {
        string tag = "RimAgent.Settings.PresetTagDefault".Translate();
        Text.Font = GameFont.Tiny;
        float tagWidth = Text.CalcSize(tag).x + 14f;
        var tagRect = new Rect(card.xMax - tagWidth - 12f, card.y + 11f, tagWidth, 18f);
        Window_Agent.DrawRoundedBox(tagRect, on ? Window_Agent.ToolActionColor : Window_Agent.ControlBgColor, Color.clear, 9f);
        Text.Anchor = TextAnchor.MiddleCenter;
        GUI.color = on ? Window_Agent.AccentTextColor : Window_Agent.ToolTextColor;
        Widgets.Label(new Rect(tagRect.x, tagRect.y + 1f, tagRect.width, tagRect.height), tag);
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
    }

    private static void DrawPermissionList(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        listing.Gap(10f);
        EnsurePermissionLabels();
        foreach ((string key, Color color, ToolCategory[] members) in PermissionGroups)
        {
            listing.Gap(10f);
            Rect header = listing.GetRect(22f);
            Window_Agent.DrawRoundedBox(new Rect(header.x + 2f, header.y + 7f, 8f, 8f), color, Color.clear, 4f);
            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = Window_Agent.ToolTextColor;
            Widgets.Label(new Rect(header.x + 18f, header.y, header.width - 18f, header.height), key.Translate());
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;
            listing.Gap(4f);

            int rows = (members.Length + 1) / 2;
            Rect grid = listing.GetRect(rows * PermissionRowHeight);
            float columnWidth = (grid.width - PermissionColumnGap) / 2f;
            for (int i = 0; i < members.Length; i++)
            {
                int index = (int)members[i];
                var cell = new Rect(
                    grid.x + (i % 2) * (columnWidth + PermissionColumnGap),
                    grid.y + (i / 2) * PermissionRowHeight,
                    columnWidth,
                    PermissionRowHeight - 8f);
                bool allowed = settings.GetAllow(members[i]);
                bool hover = Mouse.IsOver(cell);
                Window_Agent.DrawRoundedBox(
                    cell,
                    hover ? Dialog_AgentSettings.CardHoverColor : Window_Agent.PillColor,
                    Window_Agent.ControlBorderColor,
                    10f);

                Color barColor = new(color.r, color.g, color.b, allowed ? 0.9f : 0.3f);
                Window_Agent.DrawRoundedBox(new Rect(cell.x + 1f, cell.y + 8f, 3f, cell.height - 16f), barColor, Color.clear, 1.5f);

                float textX = cell.x + 14f;
                float textWidth = cell.xMax - textX - SwitchWidth - 22f;
                Text.WordWrap = false;
                GUI.color = allowed ? Window_Agent.TitleColor : Window_Agent.MutedTextColor;
                Widgets.Label(new Rect(textX, cell.y + 7f, textWidth, 20f), _permissionLabels[index].Truncate(textWidth));
                Text.Font = GameFont.Tiny;
                GUI.color = Window_Agent.MutedTextColor;
                Widgets.Label(new Rect(textX, cell.y + 27f, textWidth, 16f), _permissionDescs[index].Truncate(textWidth));
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                Text.WordWrap = true;

                var toggleRect = new Rect(cell.xMax - 12f - SwitchWidth, cell.center.y - SwitchHeight / 2f, SwitchWidth, SwitchHeight);
                DrawToggleSwitch(toggleRect, allowed, Window_Agent.ToolActionColor);

                if (hover) TooltipHandler.TipRegion(cell, _permissionTips[index]);
                if (Widgets.ButtonInvisible(cell)) settings.SetAllow(members[i], !allowed);
            }
        }
    }

    /// <summary>名稱、一行說明與完整提示只在語言變了才重組；提示最前面放名稱與說明，截斷時仍看得到全文。</summary>
    [MemberNotNull(nameof(_permissionLabels), nameof(_permissionDescs), nameof(_permissionTips))]
    private static void EnsurePermissionLabels()
    {
        LoadedLanguage language = LanguageDatabase.activeLanguage;
        if (_permissionLabels != null && _permissionDescs != null && _permissionTips != null && language == _permissionLanguage) return;
        _permissionLanguage = language;
        _permissionLabels = new string[Categories.Length];
        _permissionDescs = new string[Categories.Length];
        _permissionTips = new string[Categories.Length];
        for (int i = 0; i < Categories.Length; i++)
        {
            string key = PermissionKey(Categories[i]);
            _permissionLabels[i] = key.Translate();
            _permissionDescs[i] = (key + "Desc").Translate();
            _permissionTips[i] = _permissionLabels[i] + "\n" + _permissionDescs[i] + "\n\n" + (key + "Tip").Translate();
        }
    }

    /// <summary>工具類別權限的翻譯鍵（提示另加 "Tip" 後綴）。設定鍵以類別英文命名，只有 MCP 全大寫。</summary>
    internal static string PermissionKey(ToolCategory category)
    {
        return "RimAgent.Settings." + (category == ToolCategory.Mcp ? "MCP" : category.ToString());
    }

    internal static string PresetKey(RimAgentSettings.PermissionPreset preset)
    {
        return "RimAgent.Settings.Preset." + preset;
    }
}
