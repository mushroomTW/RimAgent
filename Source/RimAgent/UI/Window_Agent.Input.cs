using System;
using System.Collections.Generic;
using System.Linq;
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
    private void DrawBottomBar(Rect inputRect, Rect buttonRect, ColonyAgentSession session)
    {
        if (session.HasPendingConfirmation && !session.IsBusy)
        {
            DrawConfirmBar(inputRect, session);
            return;
        }

        bool canSend = !session.IsBusy && _capabilityWarning == null;
        string? suggestion = session.IsBusy || RimAgentMod.Settings?.promptSuggestions != true ? null : session.PromptSuggestion;

        // 目標列的編輯框是多行輸入，Enter 屬於它；且只在主輸入框聚焦時攔截 Enter。
        bool inputFocused = GUI.GetNameOfFocusedControl() == InputControlName;
        bool editingGoal = GUI.GetNameOfFocusedControl() == GoalEditControlName;
        bool handledPopup = !editingGoal && (HandleSuggestionKey(suggestion) || HandleHistoryKeys() || HandleSlashKeys(session) || HandleSubcommandKeys(session) || HandleSkillKeys());
        Event e = Event.current;
        bool isEnterKey = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
        bool isNewlineChar = e.type == EventType.KeyDown && (e.character == '\n' || e.character == '\r');
        // Shift+Enter 交給 TextArea 換行；純 Enter 送出，並同時吃掉成對的 '\n' 字元事件免得在清空後的輸入框留下換行。
        bool enterPressed = inputFocused && !handledPopup && !e.shift && isEnterKey;
        if (enterPressed || (inputFocused && !handledPopup && !e.shift && isNewlineChar))
        {
            e.Use();
        }

        HandlePasteImage(session);
        DrawInputField(inputRect, session.IsBusy, suggestion);
        DrawSendOrStop(session, buttonRect, canSend, enterPressed);
    }

    private void DrawSendOrStop(ColonyAgentSession session, Rect buttonRect, bool canSend, bool enterPressed)
    {
        bool isSlash = _input.Length > 0 && _input[0] == '/';
        if (session.IsBusy)
        {
            if (DrawRoundIconButton(buttonRect, StopTex, EmergencyColor, Color.white, "RimAgent.Stop".Translate(), enabled: true))
            {
                StopRun();
            }
            // 忙碌時按鈕留給停止；Enter 送出斜線指令或插話（Send 依忙碌狀態分流）。
            if (enterPressed && _input.Trim().Length > 0) Send(session);
            return;
        }

        bool enabled = canSend || isSlash;
        bool clicked = DrawRoundIconButton(buttonRect, SendTex, ToolActionColor, AccentTextColor, "RimAgent.Send".Translate(), enabled);
        if ((clicked || enterPressed) && enabled) Send(session);
    }

    private static readonly Texture2D SendTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Send");
    private static readonly Texture2D StopTex = ContentFinder<Texture2D>.Get("UI/RimAgent/Stop");

    private static bool DrawRoundIconButton(Rect rect, Texture2D icon, Color fill, Color iconColor, string tip, bool enabled)
    {
        bool hover = enabled && Mouse.IsOver(rect);
        Color shown = fill;
        if (!enabled) shown = ControlBorderColor;
        else if (hover) shown = Color.Lerp(fill, Color.white, 0.15f);
        DrawRoundedBox(rect, shown, Color.clear, rect.height / 2f);
        GUI.color = enabled ? iconColor : FaintTextColor;
        const float size = 18f;
        GUI.DrawTexture(new Rect(rect.center.x - size / 2f, rect.center.y - size / 2f, size, size), icon);
        GUI.color = Color.white;
        TooltipHandler.TipRegion(rect, tip);
        return enabled && Widgets.ButtonInvisible(rect);
    }

    private void StopRun()
    {
        CancelRunCts();
        A2A.A2AServerController.CancelActiveInstruction();
        RimAgentGameComponent? component = RimAgentGameComponent.Active;
        component?.CancelContinuation();
        component?.StopAutonomousRun();
        if (component?.IsGoalRunning == true) component.PauseGoal();
    }

    private const float InputScrollBarWidth = 16f;
    private const float InputVerticalPad = 4f;
    private static GUIStyle? _bareTextAreaStyle;
    private static readonly GUIContent InputMeasureContent = new();
    private Vector2 _inputScroll;
    private bool _inputWasScrollable;

    internal static GUIStyle GetBareTextAreaStyle()
    {
        if (_bareTextAreaStyle != null) return _bareTextAreaStyle;
        GameFont old = Text.Font;
        Text.Font = GameFont.Small;
        // 改名：Waylith 把背景皆為 null、名稱為 textarea/textfield 的樣式當唯讀框選層，打不進字；
        // 背景改非 null 又會畫出外框（UnityStubs GUI.TextFieldImpl／DrawTextFieldChrome，RimWorld 1.7.5028）。
        _bareTextAreaStyle = new GUIStyle(Text.CurTextAreaStyle) { name = "RimAgentInput", wordWrap = true };
        Text.Font = old;
        foreach (GUIStyleState state in new[]
                 {
                     _bareTextAreaStyle.normal, _bareTextAreaStyle.hover, _bareTextAreaStyle.focused, _bareTextAreaStyle.active,
                     _bareTextAreaStyle.onNormal, _bareTextAreaStyle.onHover, _bareTextAreaStyle.onFocused, _bareTextAreaStyle.onActive
                 })
        {
            state.background = null;
        }
        return _bareTextAreaStyle;
    }

    // Waylith 的 TextArea 只在游標超出框時往下捲，框變高也不回捲（UnityStubs GUI.DrawTextAreaContent，RimWorld 1.7.5028）。
    // 列高是按鍵前量的，換行或折行那一下框還差一行，首行就會被永久捲掉；按鍵事件不繪製，給足高度讓它不捲，下一幀列高已跟上。
    // PageUp／PageDown 以框高換算一頁，不加高。
    internal static Rect InputTextRect(Rect rect)
    {
        Event e = Event.current;
        bool headroom = e.type == EventType.KeyDown && e.keyCode is not (KeyCode.PageUp or KeyCode.PageDown);
        return headroom ? new Rect(rect.x, rect.y, rect.width, rect.height + KeyDownHeadroom) : rect;
    }

    private const float KeyDownHeadroom = 10000f;

    private static float MeasureInputHeight(string text, float innerWidth)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        InputMeasureContent.text = text;
        return Mathf.Ceil(GetBareTextAreaStyle().CalcHeight(InputMeasureContent, Mathf.Max(40f, innerWidth)));
    }

    /// <summary>剪貼簿有文字時不攔截，輸入框照常貼上文字。</summary>
    private void HandlePasteImage(ColonyAgentSession session)
    {
        Event e = Event.current;
        if (e.type != EventType.KeyDown || e.keyCode != KeyCode.V || !(e.control || e.command)) return;
        if (!session.ImageInputEnabled) return;
        byte[]? jpeg = ClipboardImage.TryRead();
        if (jpeg == null || jpeg.Length == 0) return;
        e.Use();
        if (_pastedImages.Count >= MaxPastedImages)
        {
            Notice(session, "RimAgent.ImageLimit".Translate(MaxPastedImages));
            return;
        }
        var thumbnail = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false);
        if (!thumbnail.LoadImage(jpeg))
        {
            UnityEngine.Object.Destroy(thumbnail);
            return;
        }
        _pastedImages.Add(new PastedImage { Jpeg = jpeg, Thumbnail = thumbnail });
    }

    private void DrawPastedImages(Rect rect, float thumbSize)
    {
        const float gap = 8f;
        const float badgeSize = 16f;
        for (int i = 0; i < _pastedImages.Count; i++)
        {
            var thumbRect = new Rect(rect.x + i * (thumbSize + gap), rect.y, thumbSize, thumbSize);
            bool hover = Mouse.IsOver(thumbRect);
            DrawRoundedBox(thumbRect, GoalBarColor, hover ? TitleColor : ControlBorderColor, 8f);
            GUI.DrawTexture(thumbRect.ContractedBy(3f), _pastedImages[i].Thumbnail, ScaleMode.ScaleToFit);
            var badge = new Rect(thumbRect.xMax - badgeSize - 2f, thumbRect.y + 2f, badgeSize, badgeSize);
            DrawRoundedBox(badge, new Color(0.06f, 0.06f, 0.06f, 0.85f), Color.clear, badgeSize / 2f);
            GUI.color = hover ? EmergencyColor : TitleColor;
            GUI.DrawTexture(badge.ContractedBy(3f), CloseTex);
            GUI.color = Color.white;
            TooltipHandler.TipRegion(thumbRect, "RimAgent.PastedImageTip".Translate());
            if (!Widgets.ButtonInvisible(thumbRect)) continue;
            UnityEngine.Object.Destroy(_pastedImages[i].Thumbnail);
            _pastedImages.RemoveAt(i);
            break;
        }
    }

    private List<byte[]> TakePastedImages()
    {
        if (_pastedImages.Count == 0) return [];
        List<byte[]> images = [.. _pastedImages.Select(p => p.Jpeg)];
        foreach (PastedImage image in _pastedImages) UnityEngine.Object.Destroy(image.Thumbnail);
        _pastedImages.Clear();
        return images;
    }

    private const float CaretBlinkSeconds = 0.53f;
    private float _caretBlinkStart;

    private string DrawInputTextArea(Rect rect, GUIStyle style, bool focused)
    {
        Event e = Event.current;
        // 未聚焦時持續歸零，程式聚焦（選斜線指令等）的第一拍游標就是亮的。
        if (!focused || e.type is EventType.KeyDown or EventType.MouseDown) _caretBlinkStart = Time.realtimeSinceStartup;
        // Waylith 的輸入框游標恆亮，也不理會 GUI.skin.settings.cursorFlashSpeed（UnityStubs GUI.DrawTextAreaContent，RimWorld 1.7.5028）；
        // 熄滅的半拍在 Repaint 暫時移開焦點，引擎就不畫游標。有選取或組字時不閃，免得反白與組字跟著消失。
        int keyboard = GUIUtility.keyboardControl;
        bool caretOff = focused && e.type == EventType.Repaint
            && (Time.realtimeSinceStartup - _caretBlinkStart) % (CaretBlinkSeconds * 2f) >= CaretBlinkSeconds
            && string.IsNullOrEmpty(Input.compositionString)
            && !((TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), keyboard)).hasSelection;
        if (caretOff) GUIUtility.keyboardControl = 0;
        // 必須緊貼在 TextArea 前呼叫，否則前面的 ButtonInvisible 會搶走控制項名稱，導致提示字不消失。
        GUI.SetNextControlName(InputControlName);
        string text = GUI.TextArea(InputTextRect(rect), _input ?? string.Empty, style);
        if (caretOff) GUIUtility.keyboardControl = keyboard;
        return text;
    }

    private bool _mouseOverInput;

    // 引擎不會因為點到別處就收回文字框焦點，游標會一直閃；點到地圖或其他視窗時本視窗收不到 MouseDown，只能在 WindowUpdate 看滑鼠。
    private void ReleaseInputFocusOnOutsideClick()
    {
        if (_mouseOverInput || !(Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))) return;
        if (GUI.GetNameOfFocusedControl() == InputControlName) Verse.UI.UnfocusCurrentControl();
    }

    /// <summary>空白輸入框按 Tab 採用建議；同一次按鍵可能再送一個 Tab 字元事件，輸入框已是建議時一併吃掉。</summary>
    private bool HandleSuggestionKey(string? suggestion)
    {
        Event e = Event.current;
        if (suggestion == null || e.type != EventType.KeyDown || (e.keyCode != KeyCode.Tab && e.character != '\t')) return false;
        if (GUI.GetNameOfFocusedControl() != InputControlName) return false;
        if (_input.Length == 0) SetInput(suggestion);
        else if (!string.Equals(_input, suggestion, StringComparison.Ordinal)) return false;
        e.Use();
        return true;
    }

    private void DrawInputField(Rect inputRect, bool busy, string? suggestion)
    {
        var innerInputRect = inputRect.ContractedBy(4f, 2f);
        if (Event.current.type == EventType.Repaint) _mouseOverInput = Mouse.IsOver(innerInputRect);
        string before = _input;
        bool wasFocused = GUI.GetNameOfFocusedControl() == InputControlName;
        GUIStyle style = GetBareTextAreaStyle();
        float contentHeight = MeasureInputHeight(_input, innerInputRect.width);
        bool scrollable = contentHeight > innerInputRect.height;
        if (scrollable)
        {
            float viewWidth = Mathf.Max(40f, innerInputRect.width - InputScrollBarWidth);
            float viewHeight = Mathf.Max(innerInputRect.height, MeasureInputHeight(_input, viewWidth));
            var view = new Rect(0f, 0f, viewWidth, viewHeight);
            Widgets.BeginScrollView(innerInputRect, ref _inputScroll, view);
            _input = DrawInputTextArea(view, style, wasFocused);
            Widgets.EndScrollView();
        }
        else
        {
            _inputScroll = Vector2.zero;
            _input = DrawInputTextArea(innerInputRect, style, wasFocused);
        }
        // 切換 BeginScrollView 會改變 IMGUI control ID 順序，保留既有焦點避免打字中斷。
        if (scrollable != _inputWasScrollable)
        {
            _inputWasScrollable = scrollable;
            if (wasFocused) GUI.FocusControl(InputControlName);
        }
        ApplyPendingCaret();
        // 玩家自己改了內容就不算在瀏覽歷史：↓ 不會拿舊草稿蓋掉新字，打 / 也讓方向鍵回到斜線選單。
        if (_input != before) _historyIndex = -1;

        if (_input.Length == 0 && string.IsNullOrEmpty(Input.compositionString) && suggestion != null)
        {
            DrawSuggestionGhost(innerInputRect, suggestion);
        }
        else if (_input.Length == 0 && string.IsNullOrEmpty(Input.compositionString) && GUI.GetNameOfFocusedControl() != InputControlName)
        {
            GUI.color = new Color(0.5f, 0.55f, 0.6f);
            Text.WordWrap = false;
            Text.Anchor = TextAnchor.UpperLeft;
            string placeholder = (busy ? "RimAgent.PlaceholderBusy" : "RimAgent.Placeholder").Translate();
            Widgets.Label(new Rect(innerInputRect.x + 2f, innerInputRect.y + 3f, innerInputRect.width - 2f, innerInputRect.height), placeholder.Truncate(innerInputRect.width - 2f));
            Text.Anchor = TextAnchor.UpperLeft;
            Text.WordWrap = true;
            GUI.color = Color.white;
        }
    }

    private string? _suggestionTip;

    private void DrawSuggestionGhost(Rect rect, string suggestion)
    {
        const string key = "Tab";
        float keyWidth = MeasureTiny(key) + 8f;
        Text.WordWrap = false;
        GUI.color = new Color(0.5f, 0.55f, 0.6f);
        float textWidth = Mathf.Min(Text.CalcSize(suggestion).x, rect.width - keyWidth - 10f);
        Widgets.Label(new Rect(rect.x + 2f, rect.y + 3f, textWidth, rect.height), suggestion.Truncate(textWidth));
        var keyRect = new Rect(rect.x + 2f + textWidth + 6f, rect.y + 4f, keyWidth, 16f);
        DrawRoundedBox(keyRect, Color.clear, ControlBorderColor, 3f);
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleCenter;
        GUI.color = ToolTextColor;
        Widgets.Label(new Rect(keyRect.x, keyRect.y + 1f, keyRect.width, keyRect.height), key);
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        Text.WordWrap = true;
        GUI.color = Color.white;
        if (Mouse.IsOver(rect)) TooltipHandler.TipRegion(rect, _suggestionTip ??= "RimAgent.Suggestion.Tip".Translate());
    }

    private bool HandleHistoryKeys()
    {
        if (Event.current.type != EventType.KeyDown || InputHistory.Count == 0) return false;
        KeyCode key = Event.current.keyCode;
        if (key != KeyCode.UpArrow && key != KeyCode.DownArrow) return false;
        if (GUI.GetNameOfFocusedControl() != InputControlName) return false;
        if (_historyIndex < 0 && _input.Contains('\n')) return false;
        if (_historyIndex < 0 && (SlashCommands.Match(_input).Count > 0 || SlashCommands.MatchSubcommands(_input).Count > 0 || SkillMatches().Count > 0)) return false;

        if (key == KeyCode.UpArrow)
        {
            NavigateHistoryUp();
        }
        else if (_historyIndex >= 0)
        {
            NavigateHistoryDown();
        }
        Event.current.Use();
        return true;
    }

    private void NavigateHistoryUp()
    {
        if (_historyIndex < 0)
        {
            _historyDraft = _input;
            _historyIndex = InputHistory.Count - 1;
        }
        else if (_historyIndex > 0)
        {
            _historyIndex--;
        }
        SetInput(InputHistory[_historyIndex]);
    }

    private void NavigateHistoryDown()
    {
        _historyIndex++;
        if (_historyIndex >= InputHistory.Count)
        {
            _historyIndex = -1;
            SetInput(_historyDraft);
        }
        else
        {
            SetInput(InputHistory[_historyIndex]);
        }
    }

    private static void RememberInput(string text)
    {
        if (InputHistory.Count > 0 && InputHistory[InputHistory.Count - 1] == text) return;
        InputHistory.Add(text);
        if (InputHistory.Count > MaxInputHistory) InputHistory.RemoveAt(0);
    }

    private bool HandleSlashKeys(ColonyAgentSession session)
    {
        if (Event.current.type != EventType.KeyDown) return false;
        List<SlashCommand> matches = SlashCommands.Match(_input);
        if (matches.Count == 0) return false;
        _slashIndex = Mathf.Clamp(_slashIndex, 0, matches.Count - 1);
        switch (Event.current.keyCode)
        {
            case KeyCode.UpArrow:
                _slashIndex = (_slashIndex + matches.Count - 1) % matches.Count;
                break;
            case KeyCode.DownArrow:
                _slashIndex = (_slashIndex + 1) % matches.Count;
                break;
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
                if (string.Equals(_input, "/" + matches[_slashIndex].Name, StringComparison.OrdinalIgnoreCase)) return false;
                AcceptSlash(session, matches[_slashIndex]);
                break;
            case KeyCode.Tab:
                AcceptSlash(session, matches[_slashIndex]);
                break;
            default:
                return false;
        }
        Event.current.Use();
        return true;
    }

    private bool HandleSubcommandKeys(ColonyAgentSession session)
    {
        if (Event.current.type != EventType.KeyDown) return false;
        if (!SlashCommands.TryGetSubcommandToken(_input, out SlashCommand? parent, out string prefix)) return false;
        List<SlashCommand> matches = SlashCommands.MatchSubcommands(_input);
        if (matches.Count == 0) return false;
        _slashIndex = Mathf.Clamp(_slashIndex, 0, matches.Count - 1);
        switch (Event.current.keyCode)
        {
            case KeyCode.UpArrow:
                _slashIndex = (_slashIndex + matches.Count - 1) % matches.Count;
                break;
            case KeyCode.DownArrow:
                _slashIndex = (_slashIndex + 1) % matches.Count;
                break;
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
                // 只打 "/goal " 就按 Enter 是檢視目標，不能被選單吃掉。
                if (prefix.Length == 0 || string.Equals(prefix, matches[_slashIndex].Name, StringComparison.OrdinalIgnoreCase)) return false;
                AcceptSubcommand(session, parent, matches[_slashIndex]);
                break;
            case KeyCode.Tab:
                AcceptSubcommand(session, parent, matches[_slashIndex]);
                break;
            default:
                return false;
        }
        Event.current.Use();
        return true;
    }

    private void AcceptSubcommand(ColonyAgentSession session, SlashCommand parent, SlashCommand subcommand)
    {
        if (subcommand.TakesArgs)
        {
            SetInput("/" + parent.Name + " " + subcommand.Name + " ");
            return;
        }
        _input = string.Empty;
        RunSlash(session, parent, subcommand.Name);
    }

    private List<string> SkillMatches()
    {
        IReadOnlyList<Microsoft.Agents.AI.AgentSkill>? skills = RimAgentGameComponent.Active?.Skills.Items;
        if (skills == null || skills.Count == 0) return [];
        return SlashCommands.MatchSkills(_input, skills.Select(s => s.Frontmatter.Name));
    }

    private bool HandleSkillKeys()
    {
        if (Event.current.type != EventType.KeyDown) return false;
        List<string> matches = SkillMatches();
        if (matches.Count == 0) return false;
        _skillIndex = Mathf.Clamp(_skillIndex, 0, matches.Count - 1);
        switch (Event.current.keyCode)
        {
            case KeyCode.UpArrow:
                _skillIndex = (_skillIndex + matches.Count - 1) % matches.Count;
                break;
            case KeyCode.DownArrow:
                _skillIndex = (_skillIndex + 1) % matches.Count;
                break;
            case KeyCode.Return:
            case KeyCode.KeypadEnter:
            case KeyCode.Tab:
                AcceptSkill(matches[_skillIndex]);
                break;
            default:
                return false;
        }
        Event.current.Use();
        return true;
    }

    private void AcceptSkill(string name)
    {
        SlashCommands.TryGetSkillToken(_input, out _, out int start);
        SetInput(_input[..start] + "$" + name + " ");
    }

    private void DrawSkillPopup(Rect bottom)
    {
        List<string> matches = SkillMatches();
        if (matches.Count == 0) return;
        _skillIndex = Mathf.Clamp(_skillIndex, 0, matches.Count - 1);

        const int maxRows = 8;
        int shown = Mathf.Min(matches.Count, maxRows);
        float height = shown * SlashRowHeight + 8f;
        var popup = new Rect(bottom.x, bottom.y - height - 4f, Mathf.Min(SlashPopupWidth, bottom.width), height);
        DrawRoundedBox(popup, BgColor, BorderColor, WindowRadius);

        AgentSkillCatalog skills = RimAgentGameComponent.Active?.Skills ?? AgentSkillCatalog.Empty;
        Text.Anchor = TextAnchor.MiddleLeft;
        Text.WordWrap = false;
        int first = Mathf.Clamp(_skillIndex - maxRows + 1, 0, matches.Count - shown);
        for (int i = 0; i < shown; i++)
        {
            string name = matches[first + i];
            var row = new Rect(popup.x + 4f, popup.y + 4f + i * SlashRowHeight, popup.width - 8f, SlashRowHeight);
            Widgets.DrawHighlightIfMouseover(row);
            if (first + i == _skillIndex) Widgets.DrawHighlightSelected(row);

            // 選單已經在 $ 底下，名稱前不再重複 $；有翻譯就顯示在地化的名稱與說明，玩家自訂的技能沿用 SKILL.md。
            Microsoft.Agents.AI.AgentSkill? skill = skills.Find(name);
            string label = SkillLabel(name);
            float nameWidth = Text.CalcSize(label).x;
            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(row.x + 6f, row.y, nameWidth, row.height), label);

            var descRect = new Rect(row.x + 6f + nameWidth + 10f, row.y, row.width - nameWidth - 22f, row.height);
            GUI.color = ToolTextColor;
            Widgets.Label(descRect, SkillDescription(name, skill?.Frontmatter.Description).Truncate(descRect.width));
            GUI.color = Color.white;

            if (Widgets.ButtonInvisible(row)) AcceptSkill(name);
        }
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;
    }

    private static string SkillLabel(string name)
    {
        return ("RimAgent.Skill." + name + ".Label").TryTranslate(out TaggedString label) ? label.ToString() : name;
    }

    private static string SkillDescription(string name, string? fallback)
    {
        return ("RimAgent.Skill." + name + ".Desc").TryTranslate(out TaggedString desc) ? desc.ToString() : fallback ?? string.Empty;
    }

    private void AcceptSlash(ColonyAgentSession session, SlashCommand command)
    {
        if (command.TakesArgs)
        {
            SetInput("/" + command.Name + " ");
            return;
        }
        _input = string.Empty;
        RunSlash(session, command, string.Empty);
    }

    private void SetInput(string text)
    {
        _input = text;
        if (GUI.GetNameOfFocusedControl() != InputControlName) return;
        var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
        editor.text = text;
        editor.MoveTextEnd();
    }

    private void DrawSlashPopup(Rect bottom, ColonyAgentSession session)
    {
        List<SlashCommand> matches = SlashCommands.Match(_input);
        if (matches.Count > 0)
        {
            DrawCommandPopup(bottom, matches, "/", usage: null, command => AcceptSlash(session, command));
            return;
        }
        if (!SlashCommands.TryGetSubcommandToken(_input, out SlashCommand? parent, out string prefix)) return;
        matches = SlashCommands.MatchSubcommands(_input);
        if (matches.Count == 0) return;
        string? usage = prefix.Length == 0 ? (parent.DescriptionKey + ".Usage").Translate().ToString() : null;
        DrawCommandPopup(bottom, matches, string.Empty, usage, command => AcceptSubcommand(session, parent, command));
    }

    private void DrawCommandPopup(Rect bottom, List<SlashCommand> matches, string namePrefix, string? usage, Action<SlashCommand> accept)
    {
        _slashIndex = Mathf.Clamp(_slashIndex, 0, matches.Count - 1);

        int usageRows = usage == null ? 0 : 1;
        float height = (matches.Count + usageRows) * SlashRowHeight + 8f;
        var popup = new Rect(bottom.x, bottom.y - height - 4f, Mathf.Min(SlashPopupWidth, bottom.width), height);

        DrawRoundedBox(popup, BgColor, BorderColor, WindowRadius);

        Text.Anchor = TextAnchor.MiddleLeft;
        Text.WordWrap = false;
        if (usage != null)
        {
            GUI.color = ToolTextColor;
            Widgets.Label(new Rect(popup.x + 10f, popup.y + 4f, popup.width - 20f, SlashRowHeight), usage.Truncate(popup.width - 20f));
            GUI.color = Color.white;
        }
        for (int i = 0; i < matches.Count; i++)
        {
            SlashCommand command = matches[i];
            var row = new Rect(popup.x + 4f, popup.y + 4f + (i + usageRows) * SlashRowHeight, popup.width - 8f, SlashRowHeight);
            Widgets.DrawHighlightIfMouseover(row);
            if (i == _slashIndex) Widgets.DrawHighlightSelected(row);

            string name = namePrefix + command.Name;
            float nameWidth = Text.CalcSize(name).x;
            GUI.color = ToolActionColor;
            Widgets.Label(new Rect(row.x + 6f, row.y, nameWidth, row.height), name);

            var descRect = new Rect(row.x + 6f + nameWidth + 10f, row.y, row.width - nameWidth - 22f, row.height);
            GUI.color = ToolTextColor;
            Widgets.Label(descRect, command.DescriptionKey.Translate().ToString().Truncate(descRect.width));
            GUI.color = Color.white;

            if (Widgets.ButtonInvisible(row)) accept(command);
        }
        Text.WordWrap = true;
        Text.Anchor = TextAnchor.UpperLeft;
    }
}
