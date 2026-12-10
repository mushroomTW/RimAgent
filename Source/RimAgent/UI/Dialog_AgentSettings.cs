using System;
using System.Collections.Generic;
using RimAgent.Agent;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

/// <summary>Agent 怎麼做事、怎麼說話；所有存檔共用。模型與連線留在模組設定。</summary>
public sealed class Dialog_AgentSettings : Window
{
    private const float SidebarWidth = 196f;
    private const float SidebarPad = 12f;
    private const float NavRowHeight = 34f;
    private const float NavRowGap = 4f;
    private const float BottomButtonHeight = 28f;
    private const float BodyPadX = 28f;
    private const float BodyPadTop = 42f;
    private const float BodyPadBottom = 20f;
    private const float CloseButtonSize = 28f;

    internal static readonly Color ActiveAccentFill = new(0.62f, 0.70f, 1f, 0.14f);
    internal static readonly Color ActiveAccentBorder = new(0.62f, 0.70f, 1f, 0.55f);
    internal static readonly Color ActiveGreenFill = new(0.50f, 0.82f, 0.61f, 0.12f);
    internal static readonly Color CardHoverColor = new(0.165f, 0.165f, 0.165f);

    private RimAgentMod.AgentSettingsTab _tab;
    private Vector2 _scroll;
    private float _contentHeight = 600f;

    protected override float Margin => 0f;

    private Dialog_AgentSettings()
    {
        doCloseX = false;
        doWindowBackground = false;
        drawShadow = false;
        forcePause = false;
        absorbInputAroundWindow = false;
        closeOnClickedOutside = false;
        closeOnCancel = true;
        preventCameraMotion = false;
        draggable = true;
        onlyOneOfTypeAllowed = true;
    }

    public override Vector2 InitialSize => new(900f, 700f);

    internal RimAgentMod.AgentSettingsTab Tab
    {
        get => _tab;
        set
        {
            _tab = value;
            _scroll = Vector2.zero;
        }
    }

    public static Dialog_AgentSettings Open()
    {
        Dialog_AgentSettings? window = Find.WindowStack.WindowOfType<Dialog_AgentSettings>();
        if (window == null)
        {
            window = new Dialog_AgentSettings();
            Find.WindowStack.Add(window);
        }
        return window;
    }

    public override void PreOpen()
    {
        base.PreOpen();
        RimAgentMod.LoadNotesBuffer();
    }

    public override void PostClose()
    {
        base.PostClose();
        Window_Agent.ComposerPopupPanel.CloseAll();
        if (RimAgentMod.NotesDirty) RimAgentMod.SaveNotesBuffer();
        LoadedModManager.GetMod<RimAgentMod>()?.WriteSettings();
    }

    public override void DoWindowContents(Rect inRect)
    {
        Window_Agent.DrawRoundedBox(inRect, Window_Agent.BgColor, Window_Agent.BorderColor, Window_Agent.WindowRadius);

        var nav = new Rect(inRect.x + 1f, inRect.y + 1f, SidebarWidth, inRect.height - 2f);
        DrawNav(nav);

        var closeRect = new Rect(inRect.xMax - CloseButtonSize - 10f, inRect.y + 10f, CloseButtonSize, CloseButtonSize);
        if (Window_Agent.IconButton(closeRect, Window_Agent.CloseTex, 16f, tip: null, active: false, new Window_Agent.IconButtonStyle(Window_Agent.DropdownHoverColor)))
        {
            Close();
            return;
        }

        var body = new Rect(nav.xMax + BodyPadX, inRect.y + BodyPadTop, inRect.width - SidebarWidth - BodyPadX - 16f, inRect.height - BodyPadTop - BodyPadBottom);
        DrawBody(body);
    }

    private void DrawNav(Rect nav)
    {
        Window_Agent.DrawRoundedBox(nav, Window_Agent.SidebarColor, Color.clear, Window_Agent.WindowRadius - 1f);
        DrawDivider(new Rect(nav.xMax - 1f, nav.y, 1f, nav.height));

        float x = nav.x + SidebarPad;
        float width = nav.width - SidebarPad * 2f;
        float y = nav.y + 16f;

        GUI.color = Window_Agent.ToolActionColor;
        GUI.DrawTexture(new Rect(x + 8f, y + 6f, 16f, 16f), Window_Agent.NavSettingsTex);
        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = Window_Agent.TitleColor;
        Widgets.Label(new Rect(x + 30f, y, width - 30f, 28f), "RimAgent.Nav.Settings".Translate());
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;

        y += 44f;
        foreach (RimAgentMod.AgentSettingsTab tab in Enum.GetValues<RimAgentMod.AgentSettingsTab>())
        {
            var row = new Rect(x, y, width, NavRowHeight);
            bool selected = tab == _tab;
            bool hover = Mouse.IsOver(row);
            DrawHighlightRow(row, selected, hover, radius: 8f);

            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = PickTextColor(selected, hover, Window_Agent.MutedTextColor);
            Widgets.Label(new Rect(row.x + 12f, row.y, row.width - 16f, row.height), ("RimAgent.AgentSettings.Tab." + tab).Translate());
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonInvisible(row) && !selected)
            {
                Window_Agent.ComposerPopupPanel.CloseAll();
                Tab = tab;
            }
            y += NavRowHeight + NavRowGap;
        }

        var reset = new Rect(x, nav.yMax - SidebarPad - BottomButtonHeight, width, BottomButtonHeight);
        var modSettings = new Rect(x, reset.y - BottomButtonHeight - 8f, width, BottomButtonHeight);
        DrawDivider(new Rect(x, modSettings.y - 12f, width, 1f));

        if (Window_Agent.DrawPillButton(modSettings, "RimAgent.AgentSettings.OpenModSettings".Translate(), primary: false))
        {
            Close(doCloseSound: false);
            Find.WindowStack.Add(new Dialog_ModSettings(LoadedModManager.GetMod<RimAgentMod>()));
        }
        if (Window_Agent.DrawPillButton(reset, "RimAgent.Settings.ResetDefaults".Translate(), primary: false))
        {
            RimAgentMod.ConfirmResetAgentSettings();
        }
    }

    private void DrawBody(Rect body)
    {
        var view = new Rect(0f, 0f, body.width - 26f, Mathf.Max(_contentHeight, body.height));
        Widgets.BeginScrollView(body, ref _scroll, view);
        var listing = new Listing_Standard { maxOneColumn = true };
        listing.Begin(view);
        RimAgentMod.DrawAgentSettingsTab(listing, _tab);
        listing.End();
        _contentHeight = listing.CurHeight + 24f;
        Widgets.EndScrollView();
    }

    internal sealed class ReplyStylePopup : Window_Agent.ComposerPopupPanel
    {
        private const int Columns = 3;
        private const float Pad = 12f;
        private const float GroupHeaderHeight = 20f;
        private const float GroupGap = 10f;
        private const float CellHeight = 28f;
        private const float CellGap = 4f;

        private readonly RimAgentSettings _settings;
        private readonly List<(string Group, List<ReplyStyle> Styles)> _groups;
        private readonly float _width;
        private readonly float _height;

        public override Vector2 InitialSize => new(_width, _height);

        private ReplyStylePopup(RimAgentSettings settings, Rect rect, List<(string Group, List<ReplyStyle> Styles)> groups)
            : base(rect)
        {
            layer = WindowLayer.Super;
            _settings = settings;
            _groups = groups;
            _width = rect.width;
            _height = rect.height;
        }

        public static void Toggle(RimAgentSettings settings, Rect triggerScreenRect)
        {
            ReplyStylePopup? existing = Find.WindowStack.WindowOfType<ReplyStylePopup>();
            if (existing != null)
            {
                existing.Close(doCloseSound: false);
                return;
            }
            if (ClosedThisFrame<ReplyStylePopup>()) return;

            List<(string Group, List<ReplyStyle> Styles)> groups = BuildGroups();
            float width = Mathf.Max(360f, triggerScreenRect.width);
            float height = MeasureHeight(groups);
            float x = Mathf.Clamp(triggerScreenRect.x, 8f, Mathf.Max(8f, Verse.UI.screenWidth - width - 8f));
            float belowY = triggerScreenRect.yMax + 4f;
            float y = belowY + height <= Verse.UI.screenHeight - 8f
                ? belowY
                : Mathf.Max(8f, triggerScreenRect.y - height - 4f);
            Find.WindowStack.Add(new ReplyStylePopup(settings, new Rect(x, y, width, height), groups));
        }

        public override void DoWindowContents(Rect inRect)
        {
            Window_Agent.DrawRoundedBox(inRect, new Color(0.125f, 0.125f, 0.125f, 0.98f), Window_Agent.BorderColor, 12f);
            float y = Pad;
            float innerWidth = inRect.width - Pad * 2f;
            float cellWidth = (innerWidth - CellGap * (Columns - 1)) / Columns;

            for (int g = 0; g < _groups.Count; g++)
            {
                (string group, List<ReplyStyle> styles) = _groups[g];
                Text.Font = GameFont.Tiny;
                GUI.color = Window_Agent.MutedTextColor;
                Widgets.Label(new Rect(Pad + 6f, y, innerWidth - 6f, GroupHeaderHeight), ("RimAgent.ReplyStyleGroup." + group).Translate());
                GUI.color = Color.white;
                Text.Font = GameFont.Small;
                y += GroupHeaderHeight + 2f;

                int rows = (styles.Count + Columns - 1) / Columns;
                for (int i = 0; i < styles.Count; i++)
                {
                    ReplyStyle style = styles[i];
                    var cell = new Rect(
                        Pad + (i % Columns) * (cellWidth + CellGap),
                        y + (i / Columns) * (CellHeight + CellGap),
                        cellWidth,
                        CellHeight);
                    bool selected = string.Equals(_settings.replyStyle, style.Id, StringComparison.Ordinal);
                    bool hover = Mouse.IsOver(cell);
                    DrawHighlightRow(cell, selected, hover, radius: 8f, selectedBorder: true);

                    string label = ("RimAgent.ReplyStyle." + style.Id).Translate();
                    string desc = ("RimAgent.ReplyStyle." + style.Id + "Desc").Translate();
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Text.WordWrap = false;
                    GUI.color = PickTextColor(selected, hover, Window_Agent.ToolTextColor);
                    Widgets.Label(new Rect(cell.x + 8f, cell.y, cell.width - 14f, cell.height), label.Truncate(cell.width - 14f));
                    GUI.color = Color.white;
                    Text.WordWrap = true;
                    Text.Anchor = TextAnchor.UpperLeft;

                    if (hover) TooltipHandler.TipRegion(cell, desc);
                    if (Widgets.ButtonInvisible(cell))
                    {
                        _settings.replyStyle = style.Id;
                        Close(doCloseSound: false);
                        return;
                    }
                }
                y += rows * (CellHeight + CellGap) + (g < _groups.Count - 1 ? GroupGap : 0f);
            }
        }

        private static List<(string Group, List<ReplyStyle> Styles)> BuildGroups()
        {
            var result = new List<(string Group, List<ReplyStyle> Styles)>();
            foreach (ReplyStyle style in ReplyStyleCatalog.All)
            {
                if (result.Count == 0 || !string.Equals(result[^1].Group, style.Group, StringComparison.Ordinal))
                    result.Add((style.Group, []));
                result[^1].Styles.Add(style);
            }
            return result;
        }

        private static float MeasureHeight(List<(string Group, List<ReplyStyle> Styles)> groups)
        {
            float height = Pad * 2f;
            for (int i = 0; i < groups.Count; i++)
            {
                int rows = (groups[i].Styles.Count + Columns - 1) / Columns;
                height += GroupHeaderHeight + 2f + rows * (CellHeight + CellGap);
                if (i < groups.Count - 1) height += GroupGap;
            }
            return height;
        }
    }

    internal static Color PickTextColor(bool selected, bool hover, Color normal)
    {
        if (selected) return Window_Agent.ToolActionColor;
        return hover ? Window_Agent.TitleColor : normal;
    }

    internal static Color PickCardFill(bool active, Color activeFill, bool hover)
    {
        if (active) return activeFill;
        return hover ? CardHoverColor : Window_Agent.PillColor;
    }

    internal static void DrawDivider(Rect rect)
    {
        if (Event.current.type != EventType.Repaint) return;
        GUI.color = Window_Agent.DividerColor;
        GUI.DrawTexture(rect, BaseContent.WhiteTex);
        GUI.color = Color.white;
    }

    internal static void DrawHighlightRow(Rect rect, bool selected, bool hover, float radius, bool selectedBorder = false)
    {
        if (selected) Window_Agent.DrawRoundedBox(rect, ActiveAccentFill, selectedBorder ? ActiveAccentBorder : Color.clear, radius);
        else if (hover) Window_Agent.DrawRoundedBox(rect, Window_Agent.DropdownHoverColor, Color.clear, radius);
    }
}
