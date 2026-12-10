using System;
using System.IO;
using System.Linq;
using RimAgent.Agent;
using RimAgent.UI;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent;

public partial class RimAgentMod
{
    internal enum AgentSettingsTab { Instructions, Tools, Autonomy, Work }

    private const float NotesMinHeight = 190f;
    private const float CustomStyleHeight = 68f;
    private const float StyleLabelWidth = 100f;
    private const float SwitchWidth = 34f;
    private const float SwitchHeight = 18f;
    private const string NotesControlName = "RimAgentSettingsNotes";
    private const string CustomStyleControlName = "RimAgentSettingsCustomStyle";

    // AGENTS.md 編輯中的內容；開窗時讀檔，按儲存或關窗時寫回。
    private static string _notesBuffer = string.Empty;
    private static string _notesSaved = string.Empty;

    internal static bool NotesDirty => !string.Equals(_notesBuffer, _notesSaved, StringComparison.Ordinal);

    internal static void LoadNotesBuffer()
    {
        RimAgentGameComponent.PlayerNotes.EnsureExists();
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
                DrawAgentSectionHeader(listing, "RimAgent.Settings.Section1Title".Translate(), "RimAgent.Settings.Section1Hint".Translate());
                DrawPresetCards(listing);
                DrawPermissionList(listing);
                break;
            case AgentSettingsTab.Autonomy:
                DrawAgentSectionHeader(listing, "RimAgent.Settings.Section2Title".Translate(), "RimAgent.Settings.Section2Hint".Translate());
                DrawAgentAutonomousCare(listing);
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

    private static void DrawAgentSectionHeader(Listing_Standard listing, string title, string hint, bool topDivider = false)
    {
        if (topDivider)
        {
            listing.Gap(16f);
            Dialog_AgentSettings.DrawDivider(listing.GetRect(1f));
            listing.Gap(16f);
        }
        Rect row = listing.GetRect(28f);
        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = Window_Agent.TitleColor;
        Widgets.Label(row, title);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        DrawHint(listing, hint, 0f, Window_Agent.MutedTextColor);
        listing.Gap(10f);
    }

    internal static void DrawToggleSwitch(Rect rect, bool on, Color onColor)
    {
        float radius = rect.height / 2f;
        Window_Agent.DrawRoundedBox(rect, on ? onColor : Window_Agent.ControlBorderColor, Color.clear, radius);
        float knob = rect.height - 4f;
        float knobX = on ? rect.xMax - knob - 2f : rect.x + 2f;
        var knobRect = new Rect(knobX, rect.y + 2f, knob, knob);
        Window_Agent.DrawRoundedBox(knobRect, on ? Window_Agent.AccentTextColor : Window_Agent.ToolTextColor, Color.clear, knob / 2f);
    }

    private static void DrawAgentToggleRow(Listing_Standard listing, ref bool value, string title, string desc, string tip, float indent = 0f, bool accentCard = false)
    {
        float cardWidth = listing.ColumnWidth - indent;
        float textWidth = cardWidth - 28f - SwitchWidth - 14f;
        Text.Font = GameFont.Tiny;
        float descHeight = Text.CalcHeight(desc, textWidth);
        Text.Font = GameFont.Small;
        float height = Mathf.Max(56f, 22f + descHeight + 22f);
        Rect row = listing.GetRect(height);
        var card = new Rect(row.x + indent, row.y, cardWidth, height);

        bool hover = Mouse.IsOver(card);
        Color fill = Dialog_AgentSettings.PickCardFill(accentCard && value, Dialog_AgentSettings.ActiveGreenFill, hover);
        Color border = accentCard && value ? Window_Agent.DoneColor : Window_Agent.ControlBorderColor;
        Window_Agent.DrawRoundedBox(card, fill, border, 10f);

        float textX = card.x + 14f;
        GUI.color = accentCard && value ? Window_Agent.DoneColor : Window_Agent.TitleColor;
        Widgets.Label(new Rect(textX, card.y + 9f, textWidth, 22f), title);
        Text.Font = GameFont.Tiny;
        GUI.color = Window_Agent.MutedTextColor;
        Widgets.Label(new Rect(textX, card.y + 31f, textWidth, descHeight), desc);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;

        var toggleRect = new Rect(card.xMax - 14f - SwitchWidth, card.center.y - SwitchHeight / 2f, SwitchWidth, SwitchHeight);
        DrawToggleSwitch(toggleRect, value, accentCard ? Window_Agent.DoneColor : Window_Agent.ToolActionColor);

        if (hover && !string.IsNullOrEmpty(tip)) TooltipHandler.TipRegion(card, tip);
        if (Widgets.ButtonInvisible(card)) value = !value;
        listing.Gap(8f);
    }

    private static string DrawAgentTextArea(Rect rect, string text, string controlName)
    {
        bool focused = GUI.GetNameOfFocusedControl() == controlName;
        Window_Agent.DrawRoundedBox(rect, Window_Agent.PillColor, focused ? Window_Agent.ToolActionColor : Window_Agent.ControlBorderColor, 10f);
        GUI.SetNextControlName(controlName);
        return GUI.TextArea(rect.ContractedBy(10f, 8f), text, Window_Agent.GetBareTextAreaStyle());
    }

    private static void DrawPlayerNotes(Listing_Standard listing)
    {
        DrawAgentSectionHeader(listing, "RimAgent.AgentSettings.NotesTitle".Translate(), "RimAgent.AgentSettings.NotesHint".Translate());
        float width = listing.ColumnWidth;
        // 框高跟著內容長，捲動交給外層頁面；Waylith 的 TextArea 框內捲動不會回捲（見 Window_Agent.Input）。
        float height = Mathf.Max(NotesMinHeight, Text.CalcHeight(_notesBuffer, width - 24f) + 28f);
        _notesBuffer = DrawAgentTextArea(listing.GetRect(height), _notesBuffer, NotesControlName);

        listing.Gap(8f);
        Rect row = listing.GetRect(28f);
        const float ButtonWidth = 84f;
        var saveRect = new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, 26f);
        var revertRect = new Rect(saveRect.x - ButtonWidth - 6f, row.y, ButtonWidth, 26f);
        var folderRect = new Rect(revertRect.x - OpenFolderButtonWidth - 6f, row.y, OpenFolderButtonWidth, 26f);
        var pathRect = new Rect(row.x, row.y + 4f, folderRect.x - row.x - 10f, 22f);
        string path = RimAgentGameComponent.PlayerNotes.FilePath;
        string status = NotesDirty ? "RimAgent.AgentSettings.NotesUnsaved".Translate().ToString() : path;
        Text.Font = GameFont.Tiny;
        Text.WordWrap = false;
        GUI.color = NotesDirty ? Window_Agent.NoticeColor : Window_Agent.FaintTextColor;
        Widgets.Label(pathRect, status.Truncate(pathRect.width));
        GUI.color = Color.white;
        Text.WordWrap = true;
        Text.Font = GameFont.Small;
        TooltipHandler.TipRegion(pathRect, path);
        if (Window_Agent.DrawPillButton(folderRect, "RimAgent.Settings.OpenLogFolder".Translate(), primary: false)) OpenFolder(Path.GetDirectoryName(path)!);
        if (Window_Agent.DrawPillButton(revertRect, "RimAgent.AgentSettings.NotesRevert".Translate(), primary: false, enabled: NotesDirty)) LoadNotesBuffer();
        if (Window_Agent.DrawPillButton(saveRect, "RimAgent.AgentSettings.NotesSave".Translate(), primary: true, enabled: NotesDirty)) SaveNotesBuffer();
    }

    private static void DrawReplyStyle(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        DrawAgentSectionHeader(listing, "RimAgent.AgentSettings.StyleTitle".Translate(), "RimAgent.AgentSettings.StyleHint".Translate(), topDivider: true);

        Rect row = listing.GetRect(32f);
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = Window_Agent.ToolTextColor;
        Widgets.Label(new Rect(row.x, row.y, StyleLabelWidth, row.height), "RimAgent.AgentSettings.StyleLabel".Translate());
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;

        var dropdown = new Rect(row.x + StyleLabelWidth, row.y, row.width - StyleLabelWidth, row.height);
        ReplyStyle style = ReplyStyleCatalog.Find(settings.replyStyle) ?? ReplyStyleCatalog.All[0];
        bool open = Find.WindowStack.IsOpen<Dialog_AgentSettings.ReplyStylePopup>();
        bool hover = Mouse.IsOver(dropdown);
        Window_Agent.DrawRoundedBox(
            dropdown,
            hover ? Dialog_AgentSettings.CardHoverColor : Window_Agent.PillColor,
            open ? Window_Agent.ToolActionColor : Window_Agent.ControlBorderColor,
            10f);

        string styleName = ("RimAgent.ReplyStyle." + style.Id).Translate();
        string styleDesc = ("RimAgent.ReplyStyle." + style.Id + "Desc").Translate();
        Text.Anchor = TextAnchor.MiddleLeft;
        Text.WordWrap = false;
        GUI.color = Window_Agent.TitleColor;
        Widgets.Label(new Rect(dropdown.x + 12f, dropdown.y, dropdown.width - 36f, dropdown.height), styleName.Truncate(dropdown.width - 36f));
        Text.Anchor = TextAnchor.MiddleRight;
        GUI.color = Window_Agent.MutedTextColor;
        Widgets.Label(new Rect(dropdown.xMax - 26f, dropdown.y, 16f, dropdown.height), open ? "▴" : "▾");
        GUI.color = Color.white;
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;

        if (hover) TooltipHandler.TipRegion(dropdown, styleDesc);
        if (Widgets.ButtonInvisible(dropdown))
        {
            Vector2 topLeft = GUIUtility.GUIToScreenPoint(dropdown.position);
            Dialog_AgentSettings.ReplyStylePopup.Toggle(settings, new Rect(topLeft.x, topLeft.y, dropdown.width, dropdown.height));
        }

        if (!string.IsNullOrEmpty(style.Template))
        {
            listing.Gap(6f);
            DrawHint(listing, style.Template, StyleLabelWidth, Window_Agent.FaintTextColor);
        }

        listing.Gap(12f);
        GUI.color = Window_Agent.TitleColor;
        listing.Label("RimAgent.AgentSettings.StyleCustom".Translate());
        GUI.color = Color.white;
        DrawHint(listing, "RimAgent.AgentSettings.StyleCustomHint".Translate(), 0f, Window_Agent.MutedTextColor);
        listing.Gap(6f);
        settings.replyStyleCustom = DrawAgentTextArea(listing.GetRect(CustomStyleHeight), settings.replyStyleCustom ?? string.Empty, CustomStyleControlName);
    }

    private static void DrawAgentAutonomousCare(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        bool careWasEnabled = settings.autonomousCare;
        DrawAgentToggleRow(listing, ref settings.autonomousCare, "RimAgent.Settings.AutonomousCare".Translate(),
            "RimAgent.Settings.AutonomousCareDesc".Translate(), "RimAgent.Settings.AutonomousCareTip".Translate(), indent: 0f, accentCard: true);
        if (careWasEnabled && !settings.autonomousCare) RimAgentGameComponent.Instance?.DisableAutonomousCare();
        if (!settings.autonomousCare) return;

        DrawAgentToggleRow(listing, ref settings.confirmAutonomousMajor, "RimAgent.Settings.ConfirmAutonomousMajor".Translate(),
            "RimAgent.Settings.ConfirmAutonomousMajorDesc".Translate(), "RimAgent.Settings.ConfirmAutonomousMajorTip".Translate(), SubIndent);
        DrawAgentToggleRow(listing, ref settings.autoTimeSpeed, "RimAgent.Settings.AutoTimeSpeed".Translate(),
            "RimAgent.Settings.AutoTimeSpeedDesc".Translate(), "RimAgent.Settings.AutoTimeSpeedTip".Translate(), SubIndent);

        listing.Gap(6f);
        Rect question = listing.GetRect(24f);
        GUI.color = Window_Agent.TitleColor;
        Widgets.Label(new Rect(question.x + SubIndent, question.y, question.width - SubIndent, question.height), "RimAgent.Settings.CooldownQuestion".Translate());
        GUI.color = Color.white;

        listing.Gap(4f);
        Rect segOuter = listing.GetRect(38f);
        var container = new Rect(segOuter.x + SubIndent, segOuter.y, segOuter.width - SubIndent, segOuter.height);
        Window_Agent.DrawRoundedBox(container, Window_Agent.PillColor, Window_Agent.ControlBorderColor, 10f);
        Rect inner = container.ContractedBy(4f);
        const float SegGap = 4f;
        float segWidth = (inner.width - SegGap * (CooldownChoices.Length - 1)) / CooldownChoices.Length;
        for (int i = 0; i < CooldownChoices.Length; i++)
        {
            int minutes = CooldownChoices[i];
            var seg = new Rect(inner.x + i * (segWidth + SegGap), inner.y, segWidth, inner.height);
            bool on = settings.autonomousCooldownMinutes == minutes;
            bool hover = Mouse.IsOver(seg);
            Dialog_AgentSettings.DrawHighlightRow(seg, on, hover, radius: 7f, selectedBorder: true);

            Text.Font = GameFont.Tiny;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = Dialog_AgentSettings.PickTextColor(on, hover, Window_Agent.MutedTextColor);
            string label = minutes == 0 ? "RimAgent.Settings.CooldownNow".Translate() : "RimAgent.Settings.CooldownEvery".Translate(minutes);
            Widgets.Label(new Rect(seg.x, seg.y + 1f, seg.width, seg.height), label);
            GUI.color = Color.white;
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Small;

            if (hover) TooltipHandler.TipRegion(seg, "RimAgent.Settings.AutoCooldownTip".Translate());
            if (Widgets.ButtonInvisible(seg)) settings.autonomousCooldownMinutes = minutes;
        }

        listing.Gap(4f);
        string hint = "RimAgent.Settings.CooldownHint".Translate();
        if (!CooldownChoices.Contains(settings.autonomousCooldownMinutes))
            hint += " " + "RimAgent.Settings.CooldownCustom".Translate(settings.autonomousCooldownMinutes);
        DrawHint(listing, hint, SubIndent, Window_Agent.MutedTextColor);
    }

    private static void DrawWorkHabits(Listing_Standard listing)
    {
        if (Settings is not { } settings) return;
        DrawAgentSectionHeader(listing, "RimAgent.AgentSettings.BuildTitle".Translate(), "RimAgent.AgentSettings.BuildHint".Translate());
        DrawAgentToggleRow(listing, ref settings.layouts, "RimAgent.Settings.Layouts".Translate(), "RimAgent.Settings.LayoutsTip".Translate(), string.Empty);
        DrawAgentSectionHeader(listing, "RimAgent.Settings.AssistHeader".Translate(), "RimAgent.AgentSettings.AssistHint".Translate(), topDivider: true);
        DrawAgentToggleRow(listing, ref settings.promptSuggestions, "RimAgent.Settings.PromptSuggestions".Translate(), "RimAgent.Settings.PromptSuggestionsTip".Translate(), string.Empty);
        DrawAgentToggleRow(listing, ref settings.runRecap, "RimAgent.Settings.RunRecap".Translate(), "RimAgent.Settings.RunRecapTip".Translate(), string.Empty);
    }
}
