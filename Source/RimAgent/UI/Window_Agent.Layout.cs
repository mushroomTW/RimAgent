using System.Collections.Generic;
using System.Globalization;
using RimAgent.Agent;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    private const float NavRailWidth = 52f;
    private const float NavButtonSize = 38f;
    private const float NavIconSize = 20f;
    private const float SidebarWidth = 280f;
    private const float MainPadX = 16f;
    private const float HeaderHeight = 30f;
    private const float WindowControlSize = 26f;
    private const float MinMainWidthWithSidebar = 380f;
    private const float MapTabsHeight = 26f;
    private const float MapTabMaxWidth = 170f;
    private const float ComposerMaxWidth = 760f;
    private const float TodoIconSize = 16f;
    private const float SidebarSectionGap = 18f;
    private const float SidebarPad = 16f;
    private const float SidebarFooterHeight = 34f;
    private const int RecentToolCount = 5;
    private const int HeroSuggestionCount = 4;
    private const int MainMenuHeroSuggestionCount = 3;

    private static readonly Texture2D NavHomeTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Home");
    private static readonly Texture2D NavSkillsTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Skills");
    private static readonly Texture2D NavMemoryTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Memory");
    private static readonly Texture2D NavMcpTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Mcp");
    private static readonly Texture2D NavSettingsTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Settings");
    private static readonly Texture2D SidebarToggleTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Sidebar");
    private static readonly Texture2D MapTabTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Map");
    private static readonly Texture2D CaravanTabTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Caravan");
    private static readonly Texture2D TodoDoneTex = ContentFinder<Texture2D>.Get("UI/RimAgent/TodoDone");
    private static readonly Texture2D TodoActiveTex = ContentFinder<Texture2D>.Get("UI/RimAgent/TodoActive");
    private static readonly Texture2D TodoPendingTex = ContentFinder<Texture2D>.Get("UI/RimAgent/TodoPending");

    private static readonly Color SidebarColor = new(0.110f, 0.110f, 0.110f, 0.98f);
    private static readonly Color MutedTextColor = new(0.60f, 0.60f, 0.60f);
    private static readonly Color FaintTextColor = new(0.43f, 0.43f, 0.43f);
    private static readonly Color DoneColor = new(0.50f, 0.82f, 0.61f);
    private static readonly Color FailColor = new(0.95f, 0.45f, 0.40f);
    private static readonly Color NavActiveColor = new(0.165f, 0.165f, 0.165f);
    private static readonly Color ActiveRowColor = new(0.149f, 0.165f, 0.20f);
    private static readonly Color TabStripColor = new(0.149f, 0.149f, 0.149f);
    private static readonly Color PillColor = new(0.137f, 0.137f, 0.137f);
    private static readonly Color PendingIconColor = new(0.33f, 0.33f, 0.33f);
    private static readonly Color AccentTextColor = new(0.063f, 0.086f, 0.165f);

    private bool _moveCaretToEnd;
    private Vector2 _sidebarScroll;
    private float _sidebarContentHeight;
    private int _recentToolsVersion = -1;
    private readonly List<TranscriptEntry> _recentTools = [];
    private readonly TextCache<(string Colony, bool Paused)> _statusPill = new();

    // 預設收起：玩家要看時再打開，免得一開窗就擠掉對話寬度。
    internal bool SidebarOpen { get; set; }

    private static bool SidebarFits(float windowWidth) => windowWidth - NavRailWidth - SidebarWidth - MainPadX * 2f >= MinMainWidthWithSidebar;

    private void ToggleSidebar()
    {
        // 視窗太窄放不下側邊欄時，改展開輸入框上方的目標列。
        if (SidebarFits(windowRect.width)) SidebarOpen = !SidebarOpen;
        else ToggleGoalList();
    }

    private void DrawNavRail(Rect rect)
    {
        if (Event.current.type == EventType.Repaint)
        {
            GUI.color = DividerColor;
            GUI.DrawTexture(new Rect(rect.xMax - 1f, rect.y + 1f, 1f, rect.height - 2f), BaseContent.WhiteTex);
            GUI.color = Color.white;
        }

        float y = rect.y + 12f;
        if (NavButton(rect.x, ref y, NavHomeTex, "RimAgent.Nav.Home", Page == AgentPage.Chat)) Page = AgentPage.Chat;
        if (NavButton(rect.x, ref y, NavSkillsTex, "RimAgent.Nav.Skills", Page == AgentPage.Skills)) TogglePage(AgentPage.Skills);
        if (NavButton(rect.x, ref y, NavMemoryTex, "RimAgent.Nav.Memory", Page == AgentPage.Memory)) TogglePage(AgentPage.Memory);
        if (NavButton(rect.x, ref y, NavMcpTex, "RimAgent.Nav.Mcp", Page == AgentPage.Mcp)) TogglePage(AgentPage.Mcp);

        float bottom = rect.yMax - NavButtonSize - 12f;
        if (NavButton(rect.x, ref bottom, NavSettingsTex, "RimAgent.Nav.Settings", active: false))
        {
            Find.WindowStack.Add(new Dialog_ModSettings(LoadedModManager.GetMod<RimAgentMod>()));
        }
    }

    private readonly record struct IconButtonStyle(Color HoverFill, Color? HoverIcon = null, Color? ActiveIcon = null);

    private static bool NavButton(float x, ref float y, Texture2D icon, string tipKey, bool active)
    {
        var button = new Rect(x + (NavRailWidth - NavButtonSize) / 2f, y, NavButtonSize, NavButtonSize);
        y += NavButtonSize + 6f;
        return IconButton(button, icon, NavIconSize, tipKey.Translate(), active, new IconButtonStyle(active ? NavActiveColor : DropdownHoverColor));
    }

    private static bool IconButton(Rect rect, Texture2D icon, float iconSize, string? tip, bool active, IconButtonStyle style)
    {
        bool hover = Mouse.IsOver(rect);
        if (active) DrawRoundedBox(rect, NavActiveColor, Color.clear, 10f);
        else if (hover) DrawRoundedBox(rect, style.HoverFill, Color.clear, 8f);
        GUI.color = active || hover ? TitleColor : MutedTextColor;
        if (hover && style.HoverIcon.HasValue) GUI.color = style.HoverIcon.Value;
        if (active && style.ActiveIcon.HasValue) GUI.color = style.ActiveIcon.Value;
        GUI.DrawTexture(new Rect(rect.center.x - iconSize / 2f, rect.center.y - iconSize / 2f, iconSize, iconSize), icon);
        GUI.color = Color.white;
        if (tip != null) TooltipHandler.TipRegion(rect, tip);
        return Widgets.ButtonInvisible(rect);
    }

    private static bool DrawPillButton(Rect rect, string label, bool primary, bool enabled = true, float radius = -1f)
    {
        bool hover = enabled && Mouse.IsOver(rect);
        float r = radius < 0f ? rect.height / 2f : radius;
        if (primary)
        {
            Color fill = enabled ? ToolActionColor : ControlBorderColor;
            if (hover) fill = Color.Lerp(fill, Color.white, 0.15f);
            DrawRoundedBox(rect, fill, Color.clear, r);
        }
        else
        {
            DrawRoundedBox(rect, hover ? DropdownHoverColor : Color.clear, ControlBorderColor, r);
        }
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleCenter;
        GUI.color = PillTextColor(primary, enabled, hover);
        // 遊戲字型的中文字形偏上約 2px（截圖量得），文字框下移補正才會視覺置中。
        Widgets.Label(new Rect(rect.x, rect.y + 1f, rect.width, rect.height), label);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        return enabled && Widgets.ButtonInvisible(rect);
    }

    private static Color PillTextColor(bool primary, bool enabled, bool hover)
    {
        if (!enabled) return FaintTextColor;
        if (primary) return AccentTextColor;
        return hover ? TitleColor : ToolTextColor;
    }

    private void InsertComposerText(string token)
    {
        string text = _input ?? string.Empty;
        if (text.Length > 0 && !char.IsWhiteSpace(text[^1])) text += " ";
        _input = text + token;
        Page = AgentPage.Chat;
        FocusInputAtEnd();
    }

    private void FocusInputAtEnd()
    {
        GUI.FocusControl(InputControlName);
        _moveCaretToEnd = true;
    }

    /// <summary>程式改了內容並聚焦後，下一次輸入框取得焦點時把游標移到最後，免得新字插在開頭或整段被選取。</summary>
    private void ApplyPendingCaret()
    {
        if (!_moveCaretToEnd || GUI.GetNameOfFocusedControl() != InputControlName) return;
        var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
        editor.text = _input;
        editor.MoveTextEnd();
        _moveCaretToEnd = false;
    }

    private float DrawStatusPill(float right, float y, bool mainMenu)
    {
        bool paused = mainMenu || Find.TickManager.Paused;
        string colony = mainMenu ? string.Empty : Faction.OfPlayer?.Name ?? string.Empty;
        string label = mainMenu
            ? "RimAgent.Status.MainMenu".Translate().ToString()
            : _statusPill.Get((colony, paused), key =>
                (key.Colony.Length > 0 ? key.Colony + " · " : string.Empty)
                + (key.Paused ? "RimAgent.Status.Paused" : "RimAgent.Status.Running").Translate());
        float width = MeasureTiny(label) + 34f;
        var pill = new Rect(right - width, y, width, 28f);
        DrawRoundedBox(pill, PillColor, Color.clear, 14f);
        DrawRoundedBox(new Rect(pill.x + 12f, pill.center.y - 4f, 8f, 8f), paused ? PauseColor : DoneColor, Color.clear, 4f);
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(pill.x + 26f, pill.y + 1f, width - 28f, pill.height), label);
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        return pill.x;
    }

    private void DrawEmptyHero(Rect rect, bool mainMenu)
    {
        const float iconSize = 64f;
        const float chipHeight = 32f;
        string keyPrefix = mainMenu ? "RimAgent.Hero.Menu" : "RimAgent.Hero.";
        int suggestionCount = mainMenu ? MainMenuHeroSuggestionCount : HeroSuggestionCount;
        Text.Font = GameFont.Medium;
        string title = (keyPrefix + "Title").Translate();
        float titleHeight = Text.CalcHeight(title, rect.width);
        Text.Font = GameFont.Small;

        float blockHeight = iconSize + 20f + titleHeight + 20f + chipHeight;
        float y = rect.y + Mathf.Max(0f, (rect.height - blockHeight) / 2f);
        GUI.DrawTexture(new Rect(rect.center.x - iconSize / 2f, y, iconSize, iconSize), IconTex);
        y += iconSize + 20f;

        Text.Font = GameFont.Medium;
        Text.Anchor = TextAnchor.UpperCenter;
        GUI.color = TitleColor;
        Widgets.Label(new Rect(rect.x, y, rect.width, titleHeight), title);
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        GUI.color = Color.white;
        y += titleHeight + 20f;

        var chips = new List<(string Label, float Width)>();
        float total = 0f;
        for (int i = 1; i <= suggestionCount; i++)
        {
            string label = (keyPrefix + "Suggest" + i.ToString(CultureInfo.InvariantCulture)).Translate();
            float width = MeasureTiny(label) + 32f;
            if (total + width > rect.width) break;
            chips.Add((label, width));
            total += width + 10f;
        }
        float x = rect.center.x - (total - 10f) / 2f;
        foreach ((string label, float width) in chips)
        {
            if (DrawPillButton(new Rect(x, y, width, chipHeight), label, primary: false))
            {
                _input = label;
                FocusInputAtEnd();
            }
            x += width + 10f;
        }
    }

    /// <summary>地圖分頁貼在輸入框上緣、底部藏到輸入框後面，像畫布那樣看起來是同一塊。</summary>
    private static void DrawMapTabs(Rect rect, float attachBottom)
    {
        var strip = new Rect(rect.x + 14f, rect.y - 4f, rect.width - 28f, attachBottom - rect.y + 18f);
        DrawRoundedBox(strip, TabStripColor, Color.clear, 14f);
        float x = strip.x + 10f;
        float right = strip.xMax - 10f;
        bool worldShown = WorldRendererUtility.WorldRendered;
        foreach (Map map in Find.Maps)
        {
            if (!map.IsPlayerHome && !map.mapPawns.AnyColonistSpawned) continue;
            bool current = !worldShown && map == Find.CurrentMap;
            if (!MapTab(rect.y, right, ref x, MapTabTex, map.Parent.LabelCap, current)) continue;
            CameraJumper.TryHideWorld();
            Current.Game.CurrentMap = map;
        }
        foreach (Caravan caravan in Find.WorldObjects.Caravans)
        {
            if (!caravan.IsPlayerControlled) continue;
            bool selected = worldShown && Find.WorldSelector.IsSelected(caravan);
            if (MapTab(rect.y, right, ref x, CaravanTabTex, caravan.LabelCap, selected)) CameraJumper.TryJumpAndSelect(caravan);
        }
    }

    private static bool MapTab(float y, float right, ref float x, Texture2D icon, string label, bool current)
    {
        Text.Font = GameFont.Tiny;
        float width = Mathf.Min(MapTabMaxWidth, Text.CalcSize(label).x + 32f);
        if (x + width > right) return false;
        var tab = new Rect(x, y, width, MapTabsHeight - 4f);
        x += width + 6f;
        if (Mouse.IsOver(tab)) DrawRoundedBox(tab, DropdownHoverColor, Color.clear, 8f);
        GUI.color = current ? TitleColor : MutedTextColor;
        GUI.DrawTexture(new Rect(tab.x + 6f, tab.center.y - 7f, 14f, 14f), icon);
        Text.Anchor = TextAnchor.MiddleLeft;
        Text.WordWrap = false;
        Widgets.Label(new Rect(tab.x + 25f, tab.y + 1f, tab.width - 28f, tab.height), label.Truncate(tab.width - 28f));
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        TooltipHandler.TipRegion(tab, "RimAgent.Tabs.JumpTip".Translate(label));
        return Widgets.ButtonInvisible(tab);
    }

    private void DrawSidebar(Rect rect, RimAgentGameComponent component, ColonyAgentSession session)
    {
        // 只要右側兩個圓角：群組裁掉左半邊的圓角，左緣改畫一條分隔線。
        Widgets.BeginGroup(rect);
        DrawRoundedBox(new Rect(-WindowRadius * 2f, 1f, rect.width + WindowRadius * 2f - 2f, rect.height - 2f), SidebarColor, Color.clear, WindowRadius - 1f);
        Widgets.EndGroup();
        if (Event.current.type == EventType.Repaint)
        {
            GUI.color = DividerColor;
            GUI.DrawTexture(new Rect(rect.x, rect.y + 1f, 1f, rect.height - 2f), BaseContent.WhiteTex);
            GUI.color = Color.white;
        }

        var inner = new Rect(rect.x + SidebarPad, rect.y + 10f, rect.width - SidebarPad * 2f, rect.height - 10f - SidebarPad);
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(inner.x, inner.y, inner.width - 120f, WindowControlSize), "RimAgent.Plan.Title".Translate());
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;

        var footer = new Rect(inner.x, inner.yMax - SidebarFooterHeight, inner.width, SidebarFooterHeight);
        DrawSidebarFooter(footer, component, session);

        float top = inner.y + WindowControlSize + 16f;
        var body = new Rect(inner.x, top, inner.width + 8f, footer.y - 10f - top);
        var view = new Rect(0f, 0f, body.width - 16f, Mathf.Max(_sidebarContentHeight, body.height));
        Widgets.BeginScrollView(body, ref _sidebarScroll, view);
        float y = 0f;
        if (!component.IsMainMenu)
        {
            y = DrawSidebarGoals(view.width, y, component, session);
            y += SidebarSectionGap;
        }
        y = DrawSidebarTodos(view.width, y, session);
        y += SidebarSectionGap;
        y = DrawSidebarRecentTools(view.width, y, session);
        Widgets.EndScrollView();
        _sidebarContentHeight = y;
    }

    private void DrawSidebarFooter(Rect rect, RimAgentGameComponent component, ColonyAgentSession session)
    {
        bool hasGoals = component.Goals.Count > 0;
        float half = (rect.width - 8f) / 2f;
        var left = new Rect(rect.x, rect.y, hasGoals ? half : rect.width, rect.height);
        if (hasGoals)
        {
            bool paused = component.GoalPaused;
            if (DrawPillButton(left, (paused ? "RimAgent.Plan.Resume" : "RimAgent.Plan.Pause").Translate(), primary: false, radius: 10f))
            {
                RunGoal(session, paused ? "resume" : "pause");
            }
        }
        var add = hasGoals ? new Rect(left.xMax + 8f, rect.y, half, rect.height) : left;
        if (DrawPillButton(add, "RimAgent.Plan.AddGoal".Translate(), primary: false, radius: 10f)) InsertComposerText("/goal ");
    }

    private float DrawSidebarGoals(float width, float y, RimAgentGameComponent component, ColonyAgentSession session)
    {
        IReadOnlyList<string> goals = component.Goals;
        if (goals.Count == 0)
        {
            y = SidebarHeading(width, y, "RimAgent.Plan.Goals".Translate(), trailing: null);
            return SidebarHint(width, y, "RimAgent.Plan.NoGoal".Translate());
        }

        y = DrawSidebarGoalRows(width, y, component, session, goals);

        IReadOnlyList<TodoSnapshot> todos = session.Todos;
        int done = 0;
        foreach (TodoSnapshot todo in todos) if (todo.IsComplete) done++;
        y += 4f;
        var bar = new Rect(0f, y, width, 6f);
        DrawRoundedBox(bar, new Color(0.173f, 0.173f, 0.173f), Color.clear, 3f);
        if (todos.Count > 0 && done > 0) DrawRoundedBox(new Rect(bar.x, bar.y, Mathf.Max(6f, bar.width * done / todos.Count), bar.height), ToolActionColor, Color.clear, 3f);
        y += 12f;

        bool paused = component.GoalPaused;
        string status = "RimAgent.Goal.BarTurns".Translate(component.GoalTurns, GoalProgress.MaxTurns) + " · "
            + (paused ? "RimAgent.Goal.BarPaused" : "RimAgent.Goal.BarActive").Translate();
        if (todos.Count > 0) status = "RimAgent.Plan.StepCount".Translate(done, todos.Count) + " · " + status;
        Text.Font = GameFont.Tiny;
        GUI.color = paused ? PauseColor : MutedTextColor;
        float statusHeight = Text.CalcHeight(status, width);
        Widgets.Label(new Rect(0f, y, width, statusHeight), status);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        y += statusHeight;

        string? progress = component.GoalLastProgress;
        if (!string.IsNullOrWhiteSpace(progress)) y = SidebarHint(width, y + 6f, progress);
        return y;
    }

    /// <summary>側邊欄太窄，放不下輸入框目標列那套固定寬的操作欄；編輯時存檔按鈕改放在文字框下方。</summary>
    private float DrawSidebarGoalRows(float width, float y, RimAgentGameComponent component, ColonyAgentSession session, IReadOnlyList<string> goals)
    {
        if (_editingGoal >= goals.Count) _editingGoal = -1;
        int saveIndex = -1, removeIndex = -1;
        for (int i = 0; i < goals.Count; i++)
        {
            y = i == _editingGoal
                ? DrawSidebarGoalEditRow(width, y, i, ref saveIndex)
                : DrawSidebarGoalDisplayRow(width, y, goals[i], i, ref removeIndex);
        }

        if (saveIndex >= 0) SaveGoalEdit(component, session, saveIndex);
        else if (removeIndex >= 0) ConfirmRemoveGoal(component, session, removeIndex);
        return y;
    }

    private float DrawSidebarGoalEditRow(float width, float y, int index, ref int saveIndex)
    {
        Text.Font = GameFont.Small;
        float h = Mathf.Max(GoalEditMinHeight, Text.CalcHeight(_goalEditBuffer, width) + 8f);
        _goalEditBuffer = DrawGoalEditTextArea(new Rect(0f, y, width, h));
        y += h + 6f;
        if (DrawPillButton(new Rect(0f, y, 64f, 24f), "RimAgent.Goal.SaveButton".Translate(), primary: true, radius: 8f)) saveIndex = index;
        if (DrawPillButton(new Rect(70f, y, 64f, 24f), "RimAgent.Goal.CancelButton".Translate(), primary: false, radius: 8f)) _editingGoal = -1;
        return y + 24f + 10f;
    }

    private float DrawSidebarGoalDisplayRow(float width, float y, string goal, int index, ref int removeIndex)
    {
        const float actionsWidth = GoalIconSize * 2f + 8f;
        // 第一個目標是現在在跑的，字放大；其餘排隊中的用一般字級。
        Text.Font = index == 0 ? GameFont.Medium : GameFont.Small;
        float textWidth = width - actionsWidth - 6f;
        float rowHeight = Mathf.Max(GoalIconSize + 6f, Text.CalcHeight(goal, textWidth));
        var row = new Rect(0f, y, width, rowHeight);
        GUI.color = index == 0 ? TitleColor : ToolTextColor;
        Widgets.Label(new Rect(0f, y, textWidth, rowHeight), goal);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        if (Mouse.IsOver(row) || index == 0)
        {
            var editRect = new Rect(width - actionsWidth, y + 4f, GoalIconSize, GoalIconSize);
            var removeRect = new Rect(editRect.xMax + 8f, y + 4f, GoalIconSize, GoalIconSize);
            DrawGoalEditRemoveButtons(editRect, removeRect, index, goal, ref removeIndex, tinted: true);
        }
        return y + rowHeight + 6f;
    }

    private static float DrawSidebarTodos(float width, float y, ColonyAgentSession session)
    {
        IReadOnlyList<TodoSnapshot> todos = session.Todos;
        y = SidebarHeading(width, y, "RimAgent.Plan.Steps".Translate(), trailing: null);
        if (todos.Count == 0) return SidebarHint(width, y, "RimAgent.Plan.NoSteps".Translate());

        bool activeShown = false;
        Text.Font = GameFont.Small;
        foreach (TodoSnapshot todo in todos)
        {
            bool active = !todo.IsComplete && !activeShown;
            activeShown |= active;
            float textWidth = width - TodoIconSize - 30f;
            float h = Mathf.Max(TodoIconSize, Text.CalcHeight(todo.Title, textWidth)) + 14f;
            var row = new Rect(0f, y, width, h);
            (Texture2D icon, Color iconColor, Color textColor) = TodoStyle(todo.IsComplete, active);
            if (active) DrawRoundedBox(row, ActiveRowColor, Color.clear, 8f);
            GUI.color = iconColor;
            GUI.DrawTexture(new Rect(10f, y + 7f + 1f, TodoIconSize, TodoIconSize), icon);
            GUI.color = textColor;
            Widgets.Label(new Rect(TodoIconSize + 20f, y + 7f, textWidth, h - 14f), todo.Title);
            GUI.color = Color.white;
            y += h + 2f;
        }
        return y;
    }

    private static (Texture2D Icon, Color IconColor, Color TextColor) TodoStyle(bool complete, bool active)
    {
        // 完成圖示本身就是綠底白勾，不再上色。
        if (complete) return (TodoDoneTex, Color.white, FaintTextColor);
        return active ? (TodoActiveTex, ToolActionColor, TitleColor) : (TodoPendingTex, PendingIconColor, ToolTextColor);
    }

    private float DrawSidebarRecentTools(float width, float y, ColonyAgentSession session)
    {
        RefreshRecentTools(session.Transcript);
        y = SidebarHeading(width, y, "RimAgent.Plan.RecentTools".Translate(), trailing: null);
        if (_recentTools.Count == 0) return SidebarHint(width, y, "RimAgent.Plan.NoTools".Translate());

        Text.Font = GameFont.Tiny;
        Text.WordWrap = false;
        foreach (TranscriptEntry entry in _recentTools)
        {
            GUI.color = entry.Failed ? FailColor : DoneColor;
            Widgets.Label(new Rect(0f, y, 14f, 18f), entry.Failed ? "✕" : "✓");
            GUI.color = ToolTextColor;
            string duration = entry.DurationMs > 0 ? (entry.DurationMs / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + "s" : string.Empty;
            float durationWidth = duration.Length > 0 ? Text.CalcSize(duration).x + 6f : 0f;
            string name = entry.ToolName.Truncate(width - 18f - durationWidth);
            Widgets.Label(new Rect(18f, y, width - 18f - durationWidth, 18f), name);
            GUI.color = FaintTextColor;
            if (durationWidth > 0f) Widgets.Label(new Rect(18f + Text.CalcSize(name).x + 6f, y, durationWidth, 18f), duration);
            GUI.color = Color.white;
            y += 20f;
        }
        Text.WordWrap = true;
        Text.Font = GameFont.Small;
        return y;
    }

    /// <summary>逐字稿每幀都重畫，只在版本變了才重新挑最近的工具呼叫。</summary>
    private void RefreshRecentTools(AgentTranscript transcript)
    {
        if (transcript.Version == _recentToolsVersion) return;
        _recentToolsVersion = transcript.Version;
        _recentTools.Clear();
        IReadOnlyList<TranscriptEntry> entries = transcript.Snapshot();
        for (int i = entries.Count - 1; i >= 0 && _recentTools.Count < RecentToolCount; i--)
        {
            if (entries[i].Kind == TranscriptKind.Tool) _recentTools.Add(entries[i]);
        }
    }

    private static float SidebarHeading(float width, float y, string label, string? trailing, GameFont font = GameFont.Tiny)
    {
        float lineHeight = font == GameFont.Tiny ? 18f : 22f;
        Text.Font = font;
        GUI.color = MutedTextColor;
        Widgets.Label(new Rect(0f, y, width, lineHeight), label);
        if (trailing != null)
        {
            float w = Text.CalcSize(trailing).x;
            Widgets.Label(new Rect(width - w, y, w, lineHeight), trailing);
        }
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        return y + lineHeight + 4f;
    }

    private static float SidebarHint(float width, float y, string text)
    {
        Text.Font = GameFont.Tiny;
        float h = Text.CalcHeight(text, width);
        GUI.color = MutedTextColor;
        Widgets.Label(new Rect(0f, y, width, h), text);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        return y + h;
    }
}
