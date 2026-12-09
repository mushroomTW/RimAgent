using System;
using RimLLM_Framework.Mod;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

/// <summary>Agent 怎麼做事、怎麼說話；所有存檔共用。模型與連線留在模組設定。</summary>
public sealed class Dialog_AgentSettings : Window
{
    private const float TitleHeight = 40f;
    private const float NavWidth = 170f;
    private const float NavRowHeight = 34f;

    private RimAgentMod.AgentSettingsTab _tab;
    private Vector2 _scroll;
    private float _contentHeight = 600f;

    private Dialog_AgentSettings()
    {
        doCloseX = true;
        forcePause = false;
        absorbInputAroundWindow = false;
        closeOnClickedOutside = false;
        preventCameraMotion = false;
        draggable = true;
        onlyOneOfTypeAllowed = true;
    }

    public override Vector2 InitialSize => new(900f, 720f);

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
        if (RimAgentMod.NotesDirty) RimAgentMod.SaveNotesBuffer();
        LoadedModManager.GetMod<RimAgentMod>()?.WriteSettings();
    }

    public override void DoWindowContents(Rect inRect)
    {
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(inRect.x, inRect.y, inRect.width - 40f, TitleHeight), "RimAgent.Nav.Settings".Translate());
        Text.Font = GameFont.Small;

        var nav = new Rect(inRect.x, inRect.y + TitleHeight, NavWidth, inRect.height - TitleHeight);
        DrawNav(nav);
        var body = new Rect(nav.xMax + 16f, nav.y, inRect.width - NavWidth - 16f, nav.height);
        DrawBody(body);
    }

    private void DrawNav(Rect nav)
    {
        Widgets.DrawBoxSolid(nav, new Color(1f, 1f, 1f, 0.03f));
        float y = nav.y + 6f;
        foreach (RimAgentMod.AgentSettingsTab tab in Enum.GetValues<RimAgentMod.AgentSettingsTab>())
        {
            var row = new Rect(nav.x + 4f, y, nav.width - 8f, NavRowHeight);
            bool selected = tab == _tab;
            RimLLMUIStyle.DrawNavSelection(row, selected);
            Text.Anchor = TextAnchor.MiddleLeft;
            GUI.color = selected ? RimLLMUIStyle.Gold : new Color(0.66f, 0.67f, 0.69f);
            Widgets.Label(new Rect(row.x + 10f, row.y, row.width - 10f, row.height), ("RimAgent.AgentSettings.Tab." + tab).Translate());
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            if (Widgets.ButtonInvisible(row) && !selected) Tab = tab;
            y += NavRowHeight + 2f;
        }

        var reset = new Rect(nav.x + 4f, nav.yMax - NavRowHeight - 6f, nav.width - 8f, NavRowHeight);
        var modSettings = new Rect(reset.x, reset.y - NavRowHeight - 6f, reset.width, NavRowHeight);
        if (Widgets.ButtonText(modSettings, "RimAgent.AgentSettings.OpenModSettings".Translate()))
        {
            Close(doCloseSound: false);
            Find.WindowStack.Add(new Dialog_ModSettings(LoadedModManager.GetMod<RimAgentMod>()));
        }
        if (Widgets.ButtonText(reset, "RimAgent.Settings.ResetDefaults".Translate())) RimAgentMod.ConfirmResetAgentSettings();
    }

    private void DrawBody(Rect body)
    {
        var view = new Rect(0f, 0f, body.width - 24f, Mathf.Max(_contentHeight, body.height));
        Widgets.BeginScrollView(body, ref _scroll, view);
        var listing = new Listing_Standard { maxOneColumn = true };
        listing.Begin(view);
        RimAgentMod.DrawAgentSettingsTab(listing, _tab);
        listing.End();
        _contentHeight = listing.CurHeight + 24f;
        Widgets.EndScrollView();
    }
}
