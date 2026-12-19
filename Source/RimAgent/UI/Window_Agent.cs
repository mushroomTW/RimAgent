using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimLLM;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI;

[StaticConstructorOnStartup]
public partial class Window_Agent : Window
{
    private const string ColorTagPrefix = "<color=#";
    private const string ColorTagClose = "</color>";
    private const string ColorTagCloseSpace = "</color> ";

    private const string InputControlName = "RimAgentFloatingInput";
    private const float EntryGap = 6f;
    private const float TurnGap = 14f;
    private const float BubbleMaxRatio = 0.8f;
    private const float BubblePadX = 8f;
    private const float BubblePadY = 4f;
    private const int BubbleRadius = 12;
    private const float StickToBottomSlack = 4f;
    private const float JumpButtonWidth = 130f;
    private const float JumpButtonHeight = 22f;
    private const int MaxInputHistory = 50;
    private const float SlashRowHeight = 26f;
    private const float SlashPopupWidth = 460f;
    private const int MaxResultChars = 600;
    /// <summary>截圖預覽快取張數；要大於一個視窗同時看得到的張數，否則會每幀互相擠掉重載。</summary>
    private const int MaxCachedScreenshots = 12;
    /// <summary>截圖預覽縮到的最大寬度（像素）；原圖全解析度一張就是數十 MB。</summary>
    private const int MaxScreenshotWidth = 800;
    private const int ScreenshotRetryMs = 1000;
    private const int ReflowDelayMs = 150;
    private const float AvatarSize = 76f;
    private const float AvatarBubbleHeight = 32f;
    private const float AvatarBubbleGap = 4f;
    private const float AvatarBubbleMaxWidth = 260f;
    private const float IconClickSlack = 4f;
    internal const float WindowRadius = 12f;
    private const float ControlRadius = 6f;

    internal static readonly Color BgColor = new(0.094f, 0.094f, 0.094f, 0.97f);
    internal static readonly Color BorderColor = new(0.23f, 0.23f, 0.23f);
    internal static readonly Color TitleColor = new(0.925f, 0.925f, 0.925f);

    private const string EmergencyHex = "FF5959"; // 亮紅橙：[危險急停]
    private const string PauseHex = "FFC846";     // 金黃：[自動暫停]
    private const string AutoActionHex = "73CCFF"; // 冷青藍：[自動處理]
    private const string TextHex = "ECECEC";       // 柔和淺白：內文敘述
    private const string SubTextHex = "A8A8A8";    // 淺灰：次要細節 / 結果
    private const string NoticeHex = "FFD670";     // 提示黃
    private const string ReasoningHex = "B9A6E0";  // 淡紫：模型思考
    private const string ReasoningBodyHex = "8C8C8C"; // 中灰：思考內文
    private const float ReasoningIndent = 10f;
    private const string RecapHex = "8FC48F";      // 淡綠：摘要卡片標題
    private static readonly Color RecapBgColor = new(0.122f, 0.149f, 0.129f);
    private const float RecapPadX = 10f;
    private const float NextStepPadX = 12f;
    private const float NextStepPadY = 4f;
    private const float NextStepArrowWidth = 14f;
    private const float NextStepGapX = 6f;
    private const float NextStepGapY = 6f;

    internal static readonly Color ControlBgColor = new(0.188f, 0.188f, 0.188f);
    internal static readonly Color ControlBorderColor = new(0.227f, 0.227f, 0.227f);
    internal static readonly Color ToolActionColor = new(0.62f, 0.70f, 1f);
    internal static readonly Color ToolTextColor = new(0.74f, 0.74f, 0.74f);
    private static readonly Color EmergencyColor = new(1f, 0.35f, 0.35f);
    private static readonly Color PauseColor = new(1f, 0.80f, 0.28f);
    internal static readonly Color NoticeColor = new(0.95f, 0.85f, 0.45f);
    private static readonly Color BubbleColor = new(0.184f, 0.184f, 0.184f);
    private static readonly Color BubbleBorderColor = new(0.23f, 0.23f, 0.23f);
    internal static readonly Color DividerColor = new(0.149f, 0.149f, 0.149f);

    private enum LineKind
    {
        Text,
        PlayerBubble,
        ToolHeader,
        /// <summary>每句指令一次的戰鬥延遲提醒；畫法同 Text，重排該筆時要讓它重新出現。</summary>
        CombatNote,
        Screenshot,
        UserImages,
        ToolGroupHeader,
        Table,
        /// <summary>回覆後的摘要卡片：摘要與「後續步驟」標題。</summary>
        Recap,
        /// <summary>摘要卡片裡的橫向後續步驟按鈕群；點了直接送出。</summary>
        NextSteps,
        /// <summary>模型思考：Tiny 字、左側細線縮排，量高與繪製都要用同一字型。</summary>
        Reasoning
    }

    private readonly record struct NextStepChip(string RichText, string RawText, Rect RelativeRect);

    private struct TranscriptLine
    {
        public LineKind Kind;
        public string? Text;
        public string? PlainText;
        public float Height;
        public float BubbleWidth;
        public string? ImagePath;
        /// <summary>這行屬於哪筆紀錄；ToolHeader 點擊時靠它找出同一筆的所有行，只重排那一筆。</summary>
        public TranscriptEntry? Entry;
        /// <summary>ToolGroupHeader 專用：這組的第一筆工具紀錄，同時是展開狀態的鍵。</summary>
        public TranscriptEntry? GroupFirst;
        /// <summary>ToolGroupHeader 專用：是否為展開群組尾端的「▴ 收合」列。</summary>
        public bool IsGroupFooter;
        /// <summary>工具摘要列或群組摘要列後面畫盾牌：決策模型審過這次（或這組裡的）工具呼叫。</summary>
        public bool Reviewed;
        public bool TurnStart;
        public RimLLM.Mod.RimLLMMarkdownTable? Table;
        public List<NextStepChip>? NextStepChips;
    }

    private static readonly List<string> InputHistory = [];
    private static Texture2D? _iconTex;
    private static Texture2D? _discTex;
    private static Texture2D IconTex => _iconTex ??= LoadedModManager.GetMod<RimAgentMod>()?.Content?.ModMetaData?.Icon
        ?? ContentFinder<Texture2D>.Get("UI/Buttons/MainButtons/RimAgent");

    private bool _collapsed;
    /// <summary>這次點圓盤的按下動作已經把面板關掉，放開時不再重開。</summary>
    private bool _gaugeClosedPanel;
    private int _collapsedVersion;
    private bool _iconPressed;
    private Vector2 _iconPressPos;
    /// <summary>頭像左上角的螢幕座標；視窗會因泡泡伸縮，頭像才是位置的錨點。</summary>
    private Vector2 _avatarPos;
    private Vector2 _laidOutPos;
    private bool _bubbleOnLeft = true;
    private string? _bubbleText;
    private int _bubbleState = -1;
    private AgentActivity? _bubbleActivity;
    private string? _bubbleMeasuredText;
    private float _bubbleWidth;

    private string _input = string.Empty;

    private const int MaxPastedImages = 4;

    private sealed class PastedImage
    {
        public required byte[] Jpeg;
        public required Texture2D Thumbnail;
    }

    private readonly List<PastedImage> _pastedImages = new();
    private Vector2 _scroll;
    private float _lastMaxScroll;
    private bool _scrollToBottom = true;
    /// <summary>最後一次停在底部時的逐字稿 Version（單調遞增，裁切舊紀錄也不會倒退）；之後變了就顯示「有新訊息」。</summary>
    private int _seenVersion;
    private int _historyIndex = -1;
    private string _historyDraft = string.Empty;
    private readonly Dictionary<TranscriptEntry, bool> _toolExpanded = [];
    private readonly Dictionary<TranscriptEntry, bool> _groupExpanded = [];
    // 逐步排版時正在累積的連續工具群組；逐字稿重排時歸零。
    private TranscriptEntry? _groupFirst;
    private int _groupHeaderIndex = -1;
    private int _groupCount;
    private int _groupFailed;
    private int _groupThoughts;
    private bool _groupReviewed;
    private readonly List<string> _groupToolNames = [];
    private bool _groupPending;

    private readonly List<TranscriptLine> _lines = [];
    private readonly Dictionary<string, Texture2D> _screenshotTextures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<byte[], Texture2D> _userImageTextures = new(ReferenceEqualityComparer.Instance);
    /// <summary>最近用到的排在最後；繪製時會把用到的移到最後，淘汰從最前面開始。</summary>
    private readonly List<string> _screenshotOrder = [];
    private readonly Dictionary<string, int> _screenshotFailedAt = new(StringComparer.OrdinalIgnoreCase);
    private string? _pendingScreenshot;
    private string? _readingScreenshot;
    private Task<byte[]?>? _screenshotRead;
    // 每個 IMGUI 事件都會重畫；帶參數的翻譯字串只在值變了才重組，免得每幀配置一堆字串。
    private readonly TextCache<AgentMode> _modeLabel = new();
    private readonly TextCache<int> _reasoningLabel = new();
    private TextCache<string> _modelLabel = new();
    private readonly TextCache<int> _autoUsageLabel = new();
    private AgentActivity? _workingActivity;
    private int _workingPhase = -1;
    private string? _workingText;
    private readonly TextCache<bool> _jumpLabel = new();
    private string? _toolToggleTip;
    private float _workingHeight;
    private float _workingHeightWidth = -1f;
    private string? _workingHeightText;
    private float _settlingWidth = -1f;
    private int _settlingSince;
    private float _linesTotal;
    private float _linesWidth = -1f;
    private int _linesEntryCount = -1;
    private int _linesTranscriptVersion = -1;
    private int _linesTranscriptEpoch = -1;
    private AgentTranscript? _linesTranscript;
    private readonly HashSet<int> _combatNoted = [];
    private string? _capabilityWarning;
    private DateTime _nextCapabilityProbe;
    private CancellationTokenSource? _cts;
    /// <summary>被新一輪取代、但舊工作可能還在跑的 CTS 與其工作；停止時一併取消，工作結束後釋放。</summary>
    private readonly List<(CancellationTokenSource Cts, Task Work)> _retiredCts = [];
    private int _slashIndex;
    private int _skillIndex;
    private bool _posInitialized;
    // 發射後不管的請求：async 方法的 throw 變成 faulted Task，同步 try/catch 抓不到，
    // 這裡在主線程逐幀收割，faulted 才補忙碌提示（Translate 只能在主線程呼叫）。
    private Task? _observedTask;
    private ColonyAgentSession? _observedSession;

    protected override float Margin => 0f;

    public override Vector2 InitialSize => RimAgentMod.Settings != null
        ? RimAgentMod.Settings.WindowSize
        : new Vector2(RimAgentSettings.DefaultWindowWidth, RimAgentSettings.DefaultWindowHeight);

    public Window_Agent()
    {
        layer = WindowLayer.GameUI;
        draggable = true;
        resizeable = true;
        doWindowBackground = false;
        // 原生陰影是方形，會在圓角框外露出一條黑邊。
        drawShadow = false;
        closeOnClickedOutside = false;
        absorbInputAroundWindow = false;
        closeOnAccept = false;
        closeOnCancel = false;
        preventCameraMotion = false;
        soundAppear = null;
        soundClose = SoundDefOf.TabClose;
        RimAgentGameComponent.GameTornDown += OnGameTornDown;
    }

    /// <summary>遊戲被換掉或回主選單時視窗不會收到 PostClose，故取消進行中的指令並釋放截圖貼圖（事件在主線程觸發）。</summary>
    private void OnGameTornDown()
    {
        RimAgentGameComponent.GameTornDown -= OnGameTornDown;
        CancelRunCts();
        TakePastedImages();
        ReleaseScreenshotTextures();
    }

    private void ReleaseScreenshotTextures()
    {
        foreach (Texture2D texture in _screenshotTextures.Values) UnityEngine.Object.Destroy(texture);
        _screenshotTextures.Clear();
        _screenshotOrder.Clear();
        foreach (Texture2D texture in _userImageTextures.Values) UnityEngine.Object.Destroy(texture);
        _userImageTextures.Clear();
    }

    public static bool IsOpenNow => Find.WindowStack != null && Find.WindowStack.IsOpen<Window_Agent>();

    public static void Toggle()
    {
        Window_Agent? existing = Find.WindowStack.WindowOfType<Window_Agent>();
        if (existing is { _collapsed: true })
        {
            existing.Expand();
        }
        else if (existing != null)
        {
            existing.Close();
        }
        else
        {
            Find.WindowStack.Add(new Window_Agent());
        }
    }

    public override void PreOpen()
    {
        base.PreOpen();
        ProbeCapabilities();
    }

    protected override void SetInitialSizeAndPosition()
    {
        RimAgentSettings? settings = RimAgentMod.Settings;
        windowRect = settings != null
            ? settings.GetWindowBounds(Verse.UI.screenWidth, Verse.UI.screenHeight)
            : new Rect(10f, 40f, RimAgentSettings.DefaultWindowWidth, RimAgentSettings.DefaultWindowHeight);
        _posInitialized = true;
        if (_startAsFloatingIcon)
        {
            float y = Current.ProgramState == ProgramState.Entry
                ? Verse.UI.screenHeight - AvatarSize - FloatingIconMargin
                : FloatingIconMargin;
            CollapseAt(new Vector2(Verse.UI.screenWidth - AvatarSize - FloatingIconMargin, y),
                RimAgentGameComponent.Active?.ExistingSession?.Transcript.Version ?? 0);
        }
    }

    public override void WindowUpdate()
    {
        base.WindowUpdate();
        DrainObservedTask();
        LoadPendingScreenshot();
        if (DateTime.UtcNow >= _nextCapabilityProbe) ProbeCapabilities();
        if (!_posInitialized) return;
        if (_collapsed)
        {
            UpdateCollapsedIcon();
            return;
        }
        ReleaseInputFocusOnOutsideClick();

        // 小於可讀尺寸時保留玩家正在調整的大小，不跳回預設寬高。
        windowRect.width = Mathf.Max(RimAgentSettings.MinWindowWidth, windowRect.width);
        windowRect.height = Mathf.Max(RimAgentSettings.MinWindowHeight, windowRect.height);

        float minX = -(windowRect.width - 60f);
        float maxX = Verse.UI.screenWidth - 40f;
        float minY = 0f;
        float maxY = Verse.UI.screenHeight - 32f;

        float clampedX = Mathf.Clamp(windowRect.x, minX, maxX);
        float clampedY = Mathf.Clamp(windowRect.y, minY, maxY);

        if (Mathf.Abs(windowRect.x - clampedX) > 0.5f || Mathf.Abs(windowRect.y - clampedY) > 0.5f)
        {
            windowRect.x = clampedX;
            windowRect.y = clampedY;
        }

        RimAgentMod.Settings?.UpdateBounds(windowRect);
    }

    public override void PostClose()
    {
        base.PostClose();
        ComposerPopupPanel.CloseAll();
        // 關窗後不該再讓進行中的對話繼續跑；下一次送出會建立新的 CTS。
        RimAgentGameComponent.GameTornDown -= OnGameTornDown;
        CancelRunCts();
        // 已取消的 CTS 可能仍被收尾中的工作讀取 Token，不 Dispose，交給 GC。
        _cts = null;
        ReleaseScreenshotTextures();
        _screenshotOrder.Clear();
        _screenshotFailedAt.Clear();
        _pendingScreenshot = null;
        _readingScreenshot = null;
        _screenshotRead = null;
        TakePastedImages();
        if (RimAgentMod.Settings != null)
        {
            // 收合時 windowRect 是圖標大小，設定裡留的展開尺寸才是要記住的。
            if (!_collapsed) RimAgentMod.Settings.UpdateBounds(windowRect);
            RimAgentMod.Settings.Write();
        }
    }

    public override void DoWindowContents(Rect inRect)
    {
        if (_collapsed)
        {
            DrawCollapsedIcon(inRect);
            return;
        }

        DrawCustomWindowFrame(inRect);

        RimAgentGameComponent? component = RimAgentGameComponent.Active;
        if (component == null)
        {
            var emptyRect = inRect.ContractedBy(12f);
            GUI.color = TitleColor;
            Text.Font = GameFont.Small;
            Widgets.Label(emptyRect, "RimAgent.NoGame".Translate());
            GUI.color = Color.white;
            return;
        }

        ColonyAgentSession session = component.Session;

        bool sidebarShown = SidebarOpen && SidebarFits(inRect.width);
        DrawNavRail(new Rect(inRect.x, inRect.y, NavRailWidth, inRect.height));
        float mainRight = inRect.xMax;
        if (sidebarShown)
        {
            var sidebar = new Rect(inRect.xMax - SidebarWidth, inRect.y, SidebarWidth, inRect.height);
            DrawSidebar(sidebar, component, session);
            mainRight = sidebar.x;
        }
        var main = Rect.MinMaxRect(inRect.x + NavRailWidth + MainPadX, inRect.y + 10f, mainRight - MainPadX, inRect.yMax - 14f);

        float controlsLeft = DrawWindowControls(inRect.xMax - 10f, inRect.y + 10f, session, sidebarShown);
        if (_collapsed) return;
        float pillLeft = DrawStatusPill(sidebarShown ? main.xMax : controlsLeft - 8f, main.y, component.IsMainMenu);

        var contentRect = Rect.MinMaxRect(main.x, main.y + HeaderHeight + 8f, main.xMax, main.yMax);
        if (Page != AgentPage.Chat)
        {
            DrawPage(Rect.MinMaxRect(main.x, main.y, main.xMax, main.yMax), component, pillLeft - 12f);
            DrawResizeHint(inRect);
            return;
        }

        float top = DrawCapabilityWarning(contentRect, contentRect.y);
        DrawChatWorkspace(contentRect, top, component, session, sidebarShown);
        DrawResizeHint(inRect);
    }

    private float DrawCapabilityWarning(Rect contentRect, float top)
    {
        if (_capabilityWarning == null) return top;
        float warnHeight = Text.CalcHeight(_capabilityWarning, contentRect.width - 8f) + 8f;
        var banner = new Rect(contentRect.x, top, contentRect.width, warnHeight);
        DrawRoundedBox(banner, new Color(0.45f, 0.12f, 0.12f, 0.75f), EmergencyColor);
        GUI.color = EmergencyColor;
        Widgets.Label(banner.ContractedBy(4f), _capabilityWarning);
        GUI.color = Color.white;
        return top + warnHeight + EntryGap;
    }

    private void DrawChatWorkspace(Rect contentRect, float top, RimAgentGameComponent component, ColonyAgentSession session, bool sidebarShown)
    {
        float composerWidth = Mathf.Min(contentRect.width, ComposerMaxWidth);
        float composerX = contentRect.center.x - composerWidth / 2f;
        float composerHeight = ComposerHeight(composerWidth);
        var composer = new Rect(composerX, contentRect.yMax - composerHeight, composerWidth, composerHeight);
        // 目標列比輸入框內縮，像 Codex 一樣貼在框頂；展開的清單最多佔可用高度的六成。
        float goalWidth = composerWidth - 16f;
        // 側邊欄顯示時目標改在側邊欄管理，輸入框上方不再重複目標列。
        float goalHeight = sidebarShown || component.IsMainMenu ? 0f : GoalAreaHeight(component.Goals, goalWidth, (composer.y - top) * 0.6f);
        var goalRect = new Rect(composerX + 8f, composer.y - goalHeight, goalWidth, goalHeight);
        float composerTop = goalHeight > 0f ? goalRect.y : composer.y;
        float tabsHeight = component.IsMainMenu ? 0f : MapTabsHeight;
        var tabsRect = new Rect(composerX, composerTop - tabsHeight, composerWidth, tabsHeight);
        float confirmHeight = ConfirmationCardHeight(session, composerWidth);
        float confirmTop = confirmHeight > 0f ? tabsRect.y - EntryGap - confirmHeight : tabsRect.y;
        var confirmRect = new Rect(composerX, confirmTop, composerWidth, confirmHeight);
        var transcriptRect = new Rect(contentRect.x, top, contentRect.width, Mathf.Max(0f, confirmTop - top - EntryGap));
        var popupAnchor = new Rect(composerX, composerTop, composerWidth, contentRect.yMax - composerTop);

        if (session.Transcript.Count == 0) DrawEmptyHero(transcriptRect, component.IsMainMenu);
        else DrawTranscript(transcriptRect, session);
        if (confirmHeight > 0f) DrawConfirmationCard(confirmRect, session);
        if (!component.IsMainMenu) DrawMapTabs(tabsRect, composerTop);
        if (goalHeight > 0f) DrawGoalBar(goalRect, component, session);
        DrawComposer(composer, component, session);
        DrawSlashPopup(popupAnchor, session);
        DrawSkillPopup(popupAnchor);
    }

    private static void DrawResizeHint(Rect inRect)
    {
        var grip = new Rect(inRect.xMax - 17f, inRect.yMax - 18f, 14f, 14f);
        GUI.color = ControlBorderColor;
        Text.Font = GameFont.Tiny;
        Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(grip, "◢");
        Text.Anchor = TextAnchor.UpperLeft;
        Text.Font = GameFont.Small;
        GUI.color = Color.white;
        TooltipHandler.TipRegion(grip, "RimAgent.Window.ResizeTip".Translate());
    }

    private static void DrawCustomWindowFrame(Rect inRect)
    {
        // 視窗最右、最下一排像素會被裁掉（截圖量得右框整條消失、下框變暗），外框右下各內縮 1px 才畫得完整。
        DrawRoundedBox(new Rect(inRect.x, inRect.y, inRect.width - 1f, inRect.height - 1f), BgColor, BorderColor, WindowRadius);
    }
}
