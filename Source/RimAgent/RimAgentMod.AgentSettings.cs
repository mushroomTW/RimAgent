using System;
using System.Collections.Generic;
using System.IO;
using RimAgent.Agent;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent;

public partial class RimAgentMod
{
    internal enum AgentSettingsTab { Instructions, Tools, Autonomy, Work }

    private const float NotesMinHeight = 220f;
    private const float CustomStyleHeight = 64f;
    private const float StyleLabelWidth = 160f;

    // AGENTS.md 編輯中的內容；開窗時讀檔，按儲存或關窗時寫回。
    private static string _notesBuffer = string.Empty;
    private static string _notesSaved = string.Empty;

    internal static bool NotesDirty => !string.Equals(_notesBuffer, _notesSaved, StringComparison.Ordinal);

    internal static void LoadNotesBuffer()
    {
        _notesSaved = RimAgentGameComponent.PlayerNotes.Read();
        _notesBuffer = _notesSaved;
    }

    internal static void SaveNotesBuffer()
    {
        try
        {
            RimAgentGameComponent.PlayerNotes.Write(_notesBuffer);
            _notesSaved = _notesBuffer;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Messages.Message("RimAgent.AgentSettings.NotesSaveFailed".Translate(ex.Message), MessageTypeDefOf.RejectInput, historical: false);
        }
    }

    internal static void DrawAgentSettingsTab(Listing_Standard listing, AgentSettingsTab tab)
    {
        switch (tab)
        {
            case AgentSettingsTab.Instructions:
                DrawPlayerNotes(listing);
                DrawReplyStyle(listing);
                break;
            case AgentSettingsTab.Tools:
                DrawSectionHeader(listing, "RimAgent.Settings.Section1Title".Translate(), "RimAgent.Settings.Section1Hint".Translate());
                DrawPresetCards(listing);
                DrawPermissionList(listing);
                break;
            case AgentSettingsTab.Autonomy:
                DrawSectionHeader(listing, "RimAgent.Settings.Section2Title".Translate(), "RimAgent.Settings.Section2Hint".Translate());
                DrawAutonomousCare(listing);
                break;
            case AgentSettingsTab.Work:
                DrawWorkHabits(listing);
                break;
        }
    }

    internal static void ConfirmResetAgentSettings()
    {
        if (Settings is not { } settings) return;
        Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("RimAgent.AgentSettings.ResetConfirm".Translate(), () =>
        {
            bool careWasEnabled = settings.autonomousCare;
            settings.ResetAgentSettings();
            if (careWasEnabled && !settings.autonomousCare) RimAgentGameComponent.Instance?.DisableAutonomousCare();
        }, destructive: true));
    }

    private static void DrawPlayerNotes(Listing_Standard listing)
    {
        DrawSectionHeader(listing, "RimAgent.AgentSettings.NotesTitle".Translate(), "RimAgent.AgentSettings.NotesHint".Translate());
        float width = listing.ColumnWidth;
        // 框高跟著內容長，捲動交給外層頁面；Waylith 的 TextArea 框內捲動不會回捲（見 Window_Agent.Input）。
        float height = Mathf.Max(NotesMinHeight, Text.CalcHeight(_notesBuffer, width - 16f) + 24f);
        _notesBuffer = Widgets.TextArea(listing.GetRect(height), _notesBuffer);

        listing.Gap(4f);
        Rect row = listing.GetRect(28f);
        const float ButtonWidth = 100f;
        var saveRect = new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, 26f);
        var revertRect = new Rect(saveRect.x - ButtonWidth - 6f, row.y, ButtonWidth, 26f);
        var folderRect = new Rect(revertRect.x - OpenFolderButtonWidth - 6f, row.y, OpenFolderButtonWidth, 26f);
        var pathRect = new Rect(row.x, row.y + 3f, folderRect.x - row.x - 8f, 24f);
        string path = RimAgentGameComponent.PlayerNotes.FilePath;
        string status = NotesDirty ? "RimAgent.AgentSettings.NotesUnsaved".Translate().ToString() : path;
        Text.Font = GameFont.Tiny;
        Text.WordWrap = false;
        GUI.color = NotesDirty ? Gold : Dim;
        Widgets.Label(pathRect, status.Truncate(pathRect.width));
        GUI.color = Color.white;
        Text.WordWrap = true;
        Text.Font = GameFont.Small;
        TooltipHandler.TipRegion(pathRect, path);
        if (Widgets.ButtonText(folderRect, "RimAgent.Settings.OpenLogFolder".Translate())) OpenFolder(Path.GetDirectoryName(path)!);
        if (Widgets.ButtonText(revertRect, "RimAgent.AgentSettings.NotesRevert".Translate(), active: NotesDirty)) LoadNotesBuffer();
        if (Widgets.ButtonText(saveRect, "RimAgent.AgentSettings.NotesSave".Translate(), active: NotesDirty)) SaveNotesBuffer();
    }

    private static void DrawReplyStyle(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        DrawSectionHeader(listing, "RimAgent.AgentSettings.StyleTitle".Translate(), "RimAgent.AgentSettings.StyleHint".Translate());

        Rect row = listing.GetRect(28f);
        Widgets.Label(new Rect(row.x, row.y + 3f, StyleLabelWidth, 24f), "RimAgent.AgentSettings.StyleLabel".Translate());
        var dropdown = new Rect(row.x + StyleLabelWidth, row.y, row.width - StyleLabelWidth, 26f);
        ReplyStyle style = ReplyStyleCatalog.Find(settings.replyStyle) ?? ReplyStyleCatalog.All[0];
        if (Widgets.ButtonText(dropdown, StyleOptionLabel(style).Truncate(dropdown.width - 12f)))
        {
            ShowReplyStyleMenu(settings);
        }
        if (!string.IsNullOrEmpty(style.Template))
        {
            listing.Gap(2f);
            DrawHint(listing, style.Template, StyleLabelWidth, Dim);
        }

        listing.Gap(10f);
        listing.Label("RimAgent.AgentSettings.StyleCustom".Translate());
        DrawHint(listing, "RimAgent.AgentSettings.StyleCustomHint".Translate(), 0f, Dim);
        listing.Gap(2f);
        settings.replyStyleCustom = Widgets.TextArea(listing.GetRect(CustomStyleHeight), settings.replyStyleCustom ?? string.Empty);
    }

    private static string StyleOptionLabel(ReplyStyle style)
    {
        return ("RimAgent.ReplyStyle." + style.Id).Translate() + "  —  " + ("RimAgent.ReplyStyle." + style.Id + "Desc").Translate();
    }

    private static void ShowReplyStyleMenu(RimAgentSettings settings)
    {
        var options = new List<FloatMenuOption>();
        string? group = null;
        foreach (ReplyStyle style in ReplyStyleCatalog.All)
        {
            if (!string.Equals(style.Group, group, StringComparison.Ordinal))
            {
                group = style.Group;
                // 沒有動作的選項會畫成灰字，當分組標題用。
                options.Add(new FloatMenuOption("— " + ("RimAgent.ReplyStyleGroup." + group).Translate() + " —", action: null));
            }
            string id = style.Id;
            options.Add(new FloatMenuOption(StyleOptionLabel(style), () => settings.replyStyle = id));
        }
        Find.WindowStack.Add(new FloatMenu(options));
    }

    private static void DrawWorkHabits(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        DrawSectionHeader(listing, "RimAgent.AgentSettings.BuildTitle".Translate(), "RimAgent.AgentSettings.BuildHint".Translate());
        DrawToggleRow(listing, ref settings.layouts, "RimAgent.Settings.Layouts".Translate(), "RimAgent.Settings.LayoutsTip".Translate(), string.Empty, 0f);
        DrawSectionHeader(listing, "RimAgent.Settings.AssistHeader".Translate(), "RimAgent.AgentSettings.AssistHint".Translate());
        DrawToggleRow(listing, ref settings.promptSuggestions, "RimAgent.Settings.PromptSuggestions".Translate(), "RimAgent.Settings.PromptSuggestionsTip".Translate(), string.Empty, 0f);
        DrawToggleRow(listing, ref settings.runRecap, "RimAgent.Settings.RunRecap".Translate(), "RimAgent.Settings.RunRecapTip".Translate(), string.Empty, 0f);
    }
}
