using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimAgent.Tools;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimAgent.Game;

/// <summary>
/// 把原版要玩家用滑鼠回應的介面（世界地圖選點、選目標器、右鍵選單、儀式、裝載、新殖民地、飛船著陸）
/// 通通當成 pending choice，讓模型只用 list_pending_choices 與 choose_option 就能回應，不必為每種介面加工具。
/// 這些介面的狀態多是私有欄位，缺欄位時回報失敗，不猜測。
/// </summary>
internal sealed partial class RimWorldGameWorld
{
    private const string TileChoiceId = DialogChoicePrefix + "tile";
    private const string WorldTargetChoiceId = DialogChoicePrefix + "world-target";
    private const string MapTargetChoiceId = DialogChoicePrefix + "map-target";
    private const string LandingChoiceId = DialogChoicePrefix + "landing";
    private const string WindowChoicePrefix = DialogChoicePrefix + "window-";
    private const string CancelLabel = "Cancel";
    private const string TileInputHint = "a tile id as printed by list_world_objects or get_world_tile, for example 123 (surface) or Orbit:45";

    private static readonly FieldInfo? TilePickerValidator = AccessTools.Field(typeof(TilePicker), "validator");
    private static readonly FieldInfo? TilePickerChosen = AccessTools.Field(typeof(TilePicker), "tileChosen");
    private static readonly FieldInfo? TilePickerTitle = AccessTools.Field(typeof(TilePicker), "title");
    private static readonly FieldInfo? TilePickerAllowEscape = AccessTools.Field(typeof(TilePicker), "allowEscape");
    private static readonly FieldInfo? TargeterCaster = AccessTools.Field(typeof(Targeter), "caster");
    private static readonly MethodInfo? TilePickerStop = AccessTools.Method(typeof(TilePicker), "StopTargetingInt");
    private static readonly FieldInfo? WorldTargeterAction = AccessTools.Field(typeof(WorldTargeter), "action");
    private static readonly FieldInfo? WorldTargeterCanSelect = AccessTools.Field(typeof(WorldTargeter), "canSelectTarget");
    private static readonly FieldInfo? FloatMenuOptions = AccessTools.Field(typeof(FloatMenu), "options");
    private static readonly FieldInfo? LandingMarkerField = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker");
    private static readonly FieldInfo? ConfigureIdeoNext = AccessTools.Field(typeof(Dialog_ConfigureIdeo), "nextAction");
    private static readonly FieldInfo? LoadTransferables = AccessTools.Field(typeof(Dialog_LoadTransporters), "transferables");
    private static readonly MethodInfo? LoadTryAccept = AccessTools.Method(typeof(Dialog_LoadTransporters), "TryAccept");
    private static readonly PropertyInfo? LordJobWarningText = AccessTools.Property(typeof(Dialog_BeginLordJob), "WarningText");
    private static readonly FieldInfo? NewColonyColonists = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "colonists");
    private static readonly FieldInfo? NewColonyAnimals = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "animals");
    private static readonly FieldInfo? NewColonyRelics = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "relics");
    private static readonly FieldInfo? NewColonyItems = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "items");
    private static readonly FieldInfo? NewColonyCancel = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "cancel");
    private static readonly FieldInfo? NewColonySelected = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "selected");
    private static readonly FieldInfo? NewColonySelectedItemCount = AccessTools.Field(typeof(Dialog_ChooseThingsForNewColony), "selectedItemCount");
    private static readonly PropertyInfo? NewColonyAcceptance = AccessTools.Property(typeof(Dialog_ChooseThingsForNewColony), "AcceptanceReport");
    private static readonly MethodInfo? NewColonyConfirm = AccessTools.Method(typeof(Dialog_ChooseThingsForNewColony), "ConfirmArchonexusSettlementConsequences");
    private static readonly char[] _commaSplit = [','];

    /// <summary>由工具開出來的選單、儀式與裝載畫面；玩家自己開的與自己的選目標狀態不算待回應。</summary>
    private static readonly HashSet<Window> AgentWindows = [];
    private static bool _agentWorldTarget;
    private static bool _agentMapTarget;
    /// <summary>重力飛船的選點要等發射儀式跑完才出現，不在工具呼叫當下，所以從開始儀式起就算在等。</summary>
    private static bool _agentExpectsTile;
    /// <summary>等待選點的期限（遊戲刻）；儀式被取消或確認框被否決時不會有選點，過期後旗標自己失效。</summary>
    private static int _agentExpectsTileDeadline;
    private const int ExpectTileTicks = 3000;

    private static void ExpectTile()
    {
        _agentExpectsTile = true;
        _agentExpectsTileDeadline = Find.TickManager.TicksGame + ExpectTileTicks;
    }

    /// <summary>讀檔或開新遊戲時清掉所有代理人狀態，舊局的視窗與旗標不能帶進新局。須由 RimAgentGameComponent.LoadedGame 等時機呼叫。</summary>
    internal static void ResetAgentUiState()
    {
        AgentWindows.Clear();
        _agentWorldTarget = false;
        _agentMapTarget = false;
        _agentExpectsTile = false;
        _agentExpectsTileDeadline = 0;
        TrackedOrderedJobs.Clear();
    }

    private static bool AnyRitualInProgress()
    {
        return Find.Maps.Any(m => m.lordManager.lords.Any(l => l.LordJob is LordJob_Ritual));
    }

    /// <summary>選項只能是 1 或 2；其他數字不能被當成主要動作。</summary>
    private static CommandResult? RequireTwoOptions(int option)
    {
        return option is 1 or 2 ? null : CommandResult.Fail(string.Create(CultureInfo.InvariantCulture, $"option {option} does not exist; choose 1 or 2"));
    }

    private static bool IsAnswerableWindow(Window window)
    {
        return window is Dialog_NodeTree or Dialog_MessageBox or FloatMenu or Dialog_BeginLordJob
            or Dialog_ConfigureIdeo or Dialog_ChooseThingsForNewColony or Dialog_LoadTransporters;
    }

    /// <summary>開場動畫、製作名單、主分頁自己會結束或無害，不是要玩家回答的視窗，不能關掉。</summary>
    private static bool RunsOnItsOwn(Window window)
    {
        return window is MainTabWindow || window.GetType().Name.StartsWith("Screen_", StringComparison.Ordinal);
    }

    private static void AdoptOpenedWindows(HashSet<Window> before)
    {
        AgentWindows.RemoveWhere(w => !Find.WindowStack.Windows.Contains(w));
        foreach (Window window in Find.WindowStack.Windows.Where(w => !before.Contains(w) && w is FloatMenu or Dialog_BeginLordJob or Dialog_LoadTransporters))
        {
            // 預設滑鼠一離開選單就消失；模型沒有滑鼠。
            if (window is FloatMenu menu) menu.vanishIfMouseDistant = false;
            AgentWindows.Add(window);
        }
        if (Find.TilePicker.Active) ExpectTile();
    }

    /// <summary>原版的選目標要施放者保持選取，否則下一幀就自己取消；玩家按右鍵時殖民者本來就選著。</summary>
    private static void KeepCasterSelected()
    {
        Targeter targeter = Find.Targeter;
        if (!targeter.IsTargeting) return;
        Thing? caster = TargeterCaster?.GetValue(targeter) as Thing ?? targeter.targetingSource?.Caster;
        if (caster is not { Spawned: true } || Find.Selector.IsSelected(caster)) return;
        Find.Selector.ClearSelection();
        Find.Selector.Select(caster, playSound: false, forceDesignatorDeselect: false);
    }

    private static IEnumerable<PendingChoiceInfo> PendingUiChoices()
    {
        // 目標選完或被取消後旗標就失效，不能算到玩家之後自己開的選目標上。
        _agentWorldTarget &= Find.WorldTargeter.IsTargeting;
        _agentMapTarget &= Find.Targeter.IsTargeting;
        if (_agentExpectsTile && !Find.TilePicker.Active)
        {
            // 儀式還在進行（例如重力飛船發射儀式），選點要等它跑完才會出現：期限往後順延，不能中途失效。
            if (AnyRitualInProgress()) _agentExpectsTileDeadline = Find.TickManager.TicksGame + ExpectTileTicks;
            else if (Find.TickManager.TicksGame > _agentExpectsTileDeadline) _agentExpectsTile = false;
        }
        // 不能取消的選點（古樞紐搬家）只可能是任務流程，不是玩家自己開的。
        if (Find.TilePicker.Active && (_agentExpectsTile || TilePickerAllowEscape?.GetValue(Find.TilePicker) is false))
        {
            yield return TileChoice(TileChoiceId, TilePickerTitle?.GetValue(Find.TilePicker) as string ?? "Choose a tile on the world map");
        }
        if (_agentWorldTarget) yield return TileChoice(WorldTargetChoiceId, "Choose a destination on the world map");
        if (_agentMapTarget)
        {
            yield return new PendingChoiceInfo
            {
                Id = MapTargetChoiceId,
                Title = "Choose a target on the map",
                Text = DescribeActiveTarget(),
                InputHint = "#thing id or x,z, for example #1234 or 40,62",
                Options = [.. Buttons("Use the target given as input", CancelLabel)]
            };
        }
        PendingChoiceInfo? landing = LandingChoice();
        if (landing != null) yield return landing;
        foreach (Window window in Find.WindowStack.Windows)
        {
            PendingChoiceInfo? choice = ResolveWindowChoice(window);
            if (choice != null) yield return choice;
        }
    }

    private static PendingChoiceInfo? ResolveWindowChoice(Window window) => window switch
    {
        FloatMenu menu when AgentWindows.Contains(menu) => MenuChoice(menu),
        Dialog_BeginLordJob lordJob when AgentWindows.Contains(lordJob) => LordJobChoice(lordJob),
        Dialog_ConfigureIdeo ideo => new PendingChoiceInfo
        {
            Id = WindowChoicePrefix + ideo.ID.ToString(CultureInfo.InvariantCulture),
            Title = "Ideoligion of the new colony",
            Options = [.. Buttons("Keep the current ideoligion")]
        },
        Dialog_ChooseThingsForNewColony colony => NewColonyChoice(colony),
        Dialog_LoadTransporters load when AgentWindows.Contains(load) => LoadChoice(load),
        _ => null
    };

    private static string DescribeActiveTarget()
    {
        TargetingParameters? parameters = ActiveTargetParams(Find.Targeter);
        return parameters == null ? string.Empty : "Accepts: " + DescribeTargets(parameters);
    }

    // CA1859：傳回 IEnumerable 而非 List，避免為僅供列舉的選項建立不必要的列表。
    private static IEnumerable<ChoiceOptionInfo> Buttons(params string[] labels)
    {
        for (int i = 0; i < labels.Length; i++)
            yield return new ChoiceOptionInfo { Number = i + 1, Text = labels[i] };
    }

    private static PendingChoiceInfo TileChoice(string id, string title)
    {
        return new PendingChoiceInfo
        {
            Id = id,
            Title = title,
            InputHint = TileInputHint,
            Options = [.. Buttons("Use the tile given as input", CancelLabel)]
        };
    }

    private static PendingChoiceInfo? MenuChoice(FloatMenu menu)
    {
        if (FloatMenuOptions?.GetValue(menu) is not List<FloatMenuOption> options) return null;
        return new PendingChoiceInfo
        {
            Id = WindowChoicePrefix + menu.ID.ToString(CultureInfo.InvariantCulture),
            Title = "Menu",
            Options = [.. options.Select((o, i) => new ChoiceOptionInfo { Number = i + 1, Text = o.Label.StripTags(), Disabled = o.Disabled })]
        };
    }

    private static PendingChoiceInfo LordJobChoice(Dialog_BeginLordJob dialog)
    {
        return new PendingChoiceInfo
        {
            Id = WindowChoicePrefix + dialog.ID.ToString(CultureInfo.InvariantCulture),
            Title = dialog.HeaderLabel.Resolve().StripTags(),
            Text = LimitChoiceText(dialog.DescriptionLabel.Resolve().StripTags()),
            Options =
            [
                new ChoiceOptionInfo { Number = 1, Text = "Begin with the default participants", Disabled = !dialog.CanBegin, DisabledReason = LordJobBlock(dialog) },
                new ChoiceOptionInfo { Number = 2, Text = CancelLabel }
            ]
        };
    }

    /// <summary>缺人或缺條件的原因，平常只畫在視窗上；原版也靠它把開始鈕變灰。</summary>
    private static string LordJobBlock(Dialog_BeginLordJob dialog)
    {
        return (LordJobWarningText?.GetValue(dialog) as string)?.StripTags() ?? string.Empty;
    }

    private static List<Thing> NewColonyList(Dialog_ChooseThingsForNewColony dialog, FieldInfo? field)
    {
        return field?.GetValue(dialog) as List<Thing> ?? [];
    }

    /// <summary>序號依人、動物、聖物、物品排列，與回答時解析的順序相同。</summary>
    private static List<Thing> NewColonyCandidates(Dialog_ChooseThingsForNewColony dialog)
    {
        return [.. NewColonyList(dialog, NewColonyColonists), .. NewColonyList(dialog, NewColonyAnimals), .. NewColonyList(dialog, NewColonyRelics), .. NewColonyList(dialog, NewColonyItems)];
    }

    private static PendingChoiceInfo NewColonyChoice(Dialog_ChooseThingsForNewColony dialog)
    {
        return new PendingChoiceInfo
        {
            Id = WindowChoicePrefix + dialog.ID.ToString(CultureInfo.InvariantCulture),
            Title = "Choose what comes along to the new colony",
            Text = "At most about 5 people, 5 animals and 7 item stacks; a refused selection reports why.\n" + NumberedThings(NewColonyCandidates(dialog).Select(t => t.LabelCap)),
            InputHint = "the numbers to bring, for example 1,2,9",
            Options = [.. Buttons("Accept the selection given as input", CancelLabel)]
        };
    }

    private static string NumberedThings(IEnumerable<string> labels)
    {
        return string.Join('\n', labels.Select((label, i) => string.Create(CultureInfo.InvariantCulture, $"{i + 1}) {label.StripTags()}")));
    }

    private static PendingChoiceInfo? LoadChoice(Dialog_LoadTransporters dialog)
    {
        if (LoadTransferables?.GetValue(dialog) is not List<TransferableOneWay> transferables) return null;
        return new PendingChoiceInfo
        {
            Id = WindowChoicePrefix + dialog.ID.ToString(CultureInfo.InvariantCulture),
            Title = "Choose what to load",
            Text = NumberedThings(transferables.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.LabelCap} x{t.MaxCount}"))),
            InputHint = "number=count pairs, for example 1=1,4=50; a number alone loads all of it",
            Options = [.. Buttons("Load the selection given as input", CancelLabel)]
        };
    }

    private static PendingChoiceInfo? LandingChoice()
    {
        WorldComponent_GravshipController? controller = Find.GravshipController;
        if (controller == null || !controller.LandingAreaConfirmationInProgress) return null;
        var marker = LandingMarkerField?.GetValue(controller) as GravshipLandingMarker;
        IntVec3 size = controller.landingMap?.Size ?? IntVec3.Zero;
        return new PendingChoiceInfo
        {
            Id = LandingChoiceId,
            Title = "Gravship landing",
            Text = (marker is { Spawned: true } ? string.Create(CultureInfo.InvariantCulture, $"The marker is at ({marker.Position.x},{marker.Position.z}). ") : "The marker is not placed yet. ")
                   + string.Create(CultureInfo.InvariantCulture, $"Landing map size {size.x}x{size.z}."),
            InputHint = "x,z for option 2",
            Options =
            [
                new ChoiceOptionInfo { Number = 1, Text = "Land at the marker", Disabled = marker is not { Spawned: true }, DisabledReason = "place the marker first" },
                new ChoiceOptionInfo { Number = 2, Text = "Move the marker to the cell given as input" }
            ]
        };
    }

    public CommandResult ChooseOption(string choiceId, int option, string? input = null)
    {
        if (IsLoadingMainMenuOrMap(Current.ProgramState, LongEventHandler.AnyEventNowOrWaiting))
            return CommandResult.Fail(LoadingInProgressError);
        string id = choiceId?.Trim() ?? string.Empty;
        if (Current.ProgramState == ProgramState.Entry)
        {
            return string.Equals(id, MainMenuChoiceId, StringComparison.OrdinalIgnoreCase)
                ? AnswerMainMenu(option)
                : AnswerDialogOrLetter(id, option);
        }
        var before = new HashSet<Window>(Find.WindowStack.Windows);
        bool wasMapTarget = Find.Targeter.IsTargeting;
        bool wasWorldTarget = Find.WorldTargeter.IsTargeting;
        CommandResult result = AnswerPendingUi(id, option, input) ?? AnswerDialogOrLetter(id, option);
        // 回答可能接著開下一步：新的選目標與選單交回 choose_option，回答不了的視窗收掉並回報。
        SetTargetingState(
            _agentMapTarget || (!wasMapTarget && Find.Targeter.IsTargeting),
            _agentWorldTarget || (!wasWorldTarget && Find.WorldTargeter.IsTargeting));
        if (_agentMapTarget) KeepCasterSelected();
        CommandResult? windowFailure = CloseUnsupportedWindows(before, "the answer");
        return result.Success && windowFailure != null ? windowFailure : result;
    }

    private static CommandResult? AnswerPendingUi(string id, int option, string? input)
    {
        var watch = new MessageWatch();
        if (string.Equals(id, TileChoiceId, StringComparison.OrdinalIgnoreCase)) return AnswerTilePicker(option, input, watch);
        if (string.Equals(id, WorldTargetChoiceId, StringComparison.OrdinalIgnoreCase)) return AnswerWorldTarget(option, input, watch);
        if (string.Equals(id, MapTargetChoiceId, StringComparison.OrdinalIgnoreCase)) return AnswerMapTarget(option, input, watch);
        if (string.Equals(id, LandingChoiceId, StringComparison.OrdinalIgnoreCase)) return AnswerLanding(option, input, watch);
        if (!TryParseChoiceId(id, WindowChoicePrefix, out int windowId)) return null;
        return Find.WindowStack.Windows.FirstOrDefault(w => w.ID == windowId) switch
        {
            FloatMenu menu when AgentWindows.Contains(menu) => AnswerMenu(menu, option, watch),
            Dialog_BeginLordJob lordJob when AgentWindows.Contains(lordJob) => AnswerLordJob(lordJob, option, watch),
            Dialog_ConfigureIdeo ideo => AnswerConfigureIdeo(ideo, option),
            Dialog_ChooseThingsForNewColony colony => AnswerNewColony(colony, option, input, watch),
            Dialog_LoadTransporters load when AgentWindows.Contains(load) => AnswerLoad(load, option, input, watch),
            _ => CommandResult.Fail(ChoiceNotFound)
        };
    }

    private static bool TryParseTile(string? input, out PlanetTile tile)
    {
        tile = PlanetTile.Invalid;
        string text = input?.Trim() ?? string.Empty;
        PlanetLayer? layer = Find.WorldGrid.Surface;
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            string name = text.Substring(0, colon).Trim();
            layer = Find.WorldGrid.PlanetLayers.Values.FirstOrDefault(l => string.Equals(l.Def.defName, name, StringComparison.OrdinalIgnoreCase));
            text = text.Substring(colon + 1);
        }
        if (layer == null || !int.TryParse(text.Trim(), CultureInfo.InvariantCulture, out int id)) return false;
        tile = new PlanetTile(id, layer);
        return TileInWorld(tile);
    }

    private static CommandResult Refused(string what, MessageWatch watch)
    {
        return CommandResult.Fail(WithGameMessages(what, watch));
    }

    private static CommandResult AnswerTilePicker(int option, string? input, MessageWatch watch)
    {
        if (!Find.TilePicker.Active) return CommandResult.Fail(ChoiceNotFound);
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            _agentExpectsTile = false;
            Find.TilePicker.StopTargeting();
            return CommandResult.Ok(CancelLabel);
        }
        if (TilePickerValidator?.GetValue(Find.TilePicker) is not Func<PlanetTile, bool> validator
            || TilePickerChosen?.GetValue(Find.TilePicker) is not Action<PlanetTile> chosen
            || TilePickerStop == null)
        {
            return CommandResult.Fail("this game version does not expose the tile picker");
        }
        if (!TryParseTile(input, out PlanetTile tile)) return CommandResult.Fail("give " + TileInputHint);
        if (!validator(tile)) return Refused($"tile {input} was refused", watch);
        _agentExpectsTile = false;
        TilePickerStop.Invoke(Find.TilePicker, parameters: null);
        chosen(tile);
        return CommandResult.Ok(WithGameMessages("tile " + (input ?? string.Empty).Trim(), watch));
    }

    private static CommandResult AnswerWorldTarget(int option, string? input, MessageWatch watch)
    {
        WorldTargeter targeter = Find.WorldTargeter;
        if (!targeter.IsTargeting) return CommandResult.Fail(ChoiceNotFound);
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            targeter.StopTargeting();
            return CommandResult.Ok(CancelLabel);
        }
        if (WorldTargeterAction?.GetValue(targeter) is not Func<GlobalTargetInfo, bool> action)
            return CommandResult.Fail("this game version does not expose the world targeter");
        if (!TryParseTile(input, out PlanetTile tile)) return CommandResult.Fail("give " + TileInputHint);
        // 同原版點世界地圖：格子上有世界物件就是點到物件。
        WorldObject? worldObject = Find.WorldObjects.ObjectsAt(tile).FirstOrDefault();
        GlobalTargetInfo target = worldObject != null ? new GlobalTargetInfo(worldObject) : new GlobalTargetInfo(tile);
        var canSelect = WorldTargeterCanSelect?.GetValue(targeter) as Func<GlobalTargetInfo, bool>;
        if ((canSelect != null && !canSelect(target)) || !action(target)) return Refused($"tile {input} was refused", watch);
        targeter.StopTargeting();
        return CommandResult.Ok(WithGameMessages("tile " + (input ?? string.Empty).Trim(), watch));
    }

    private static CommandResult AnswerMapTarget(int option, string? input, MessageWatch watch)
    {
        Targeter targeter = Find.Targeter;
        if (!targeter.IsTargeting) return CommandResult.Fail(ChoiceNotFound);
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            targeter.StopTargeting();
            return CommandResult.Ok(CancelLabel);
        }
        if (!TryParseMapTarget(input, out MapTarget? target) || !TryResolveTarget(target, out LocalTargetInfo local, out _))
        {
            return CommandResult.Fail("give #thing id or x,z");
        }
        object? sourceBefore = targeter.targetingSource;
        object? actionBefore = TargeterActionField?.GetValue(targeter);
        CommandResult applied;
        try
        {
            applied = ApplyTarget(targeter, "target", local, watch);
        }
        catch
        {
            // 動作本身拋例外：狀態不明，收掉選目標，免得玩家下一次點擊落進殘留的選目標。
            targeter.StopTargeting();
            throw;
        }
        // 被拒絕時保持選目標，讓模型改給別的目標（同無法解析的輸入）。
        if (!applied.Success) return applied;
        // 動作若接著開了新一步的選目標（來源或動作換了），不能把它關掉。
        bool chained = targeter.IsTargeting
            && (!ReferenceEquals(targeter.targetingSource, sourceBefore) || !ReferenceEquals(TargeterActionField?.GetValue(targeter), actionBefore));
        if (!chained) targeter.StopTargeting();
        return CommandResult.Ok(string.IsNullOrEmpty(applied.Message) ? "target " + (input ?? string.Empty).Trim() : applied.Message);
    }

    private static bool TryParseMapTarget(string? input, [NotNullWhen(true)] out MapTarget? target)
    {
        target = null;
        string text = input?.Trim().TrimStart('#') ?? string.Empty;
        string[] parts = text.Split(',');
        Result<MapTarget?> parsed;
        if (parts.Length == 2 && int.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, out int x) && int.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out int z)) parsed = TargetResolver.ResolveMapTarget(-1, x, z);
        else if (parts.Length == 1 && int.TryParse(text, CultureInfo.InvariantCulture, out int id)) parsed = TargetResolver.ResolveMapTarget(id, -1, -1);
        else return false;
        target = parsed.Success ? parsed.Value : null;
        return target != null;
    }

    private static CommandResult AnswerLanding(int option, string? input, MessageWatch watch)
    {
        WorldComponent_GravshipController? controller = Find.GravshipController;
        if (controller == null || !controller.LandingAreaConfirmationInProgress) return CommandResult.Fail(ChoiceNotFound);
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (LandingMarkerField?.GetValue(controller) is not GravshipLandingMarker marker)
            return CommandResult.Fail("this game version does not expose the landing marker");
        if (option == 1)
        {
            if (!marker.Spawned) return CommandResult.Fail("place the marker first (option 2)");
            if (Find.DesignatorManager.SelectedDesignator is Designator_MoveGravship) Find.DesignatorManager.Deselect();
            // 同原版「確認著陸」按鈕。
            marker.BeginLanding(controller);
            LandingMarkerField.SetValue(controller, value: null);
            return CommandResult.Ok("landing");
        }
        string[] parts = (input ?? string.Empty).Split(',');
        if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, out int x) || !int.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out int z))
            return CommandResult.Fail("give the cell as x,z");
        var cell = new IntVec3(x, 0, z);
        Designator_MoveGravship designator = controller.MoveDesignator();
        AcceptanceReport report = designator.CanDesignateCell(cell);
        if (!report.Accepted) return CommandResult.Fail(report.Reason.NullOrEmpty() ? "the gravship cannot land there" : report.Reason.StripTags());
        designator.DesignateSingleCell(cell);
        return CommandResult.Ok(WithGameMessages(string.Create(CultureInfo.InvariantCulture, $"marker at ({x},{z})"), watch));
    }

    /// <summary>安裝與重新安裝：原版靠目前選取判斷要裝哪一個，所以先選取，再照點地圖的順序驗證與放置。</summary>
    private static CommandResult UseInstallButton(Thing thing, Designator_Install install, string label, LocalTargetInfo target)
    {
        if (!target.IsValid || target.HasThing) return CommandResult.Fail($"\"{label}\" needs a cell: pass targetX and targetZ");
        if (thing.Map != Find.CurrentMap) return CommandResult.Fail($"\"{label}\": switch to the map of that thing first");
        // 安裝完把玩家原本的選取放回去。
        List<object> playerSelection = [.. Find.Selector.SelectedObjects];
        try
        {
            Find.Selector.ClearSelection();
            Find.Selector.Select(thing, playSound: false, forceDesignatorDeselect: false);
            AcceptanceReport report = install.CanDesignateCell(target.Cell);
            if (!report.Accepted) return CommandResult.Fail(report.Reason.NullOrEmpty() ? "it cannot be placed there" : report.Reason.StripTags());
            InstallBlueprintUtility.CancelBlueprintsFor(thing);
            install.DesignateSingleCell(target.Cell);
            return CommandResult.Ok(string.Create(CultureInfo.InvariantCulture, $"a builder will place it at ({target.Cell.x},{target.Cell.z})"));
        }
        finally
        {
            Find.Selector.ClearSelection();
            foreach (object selected in playerSelection.Where(o => o is not Thing { Spawned: false })) Find.Selector.Select(selected, playSound: false, forceDesignatorDeselect: false);
        }
    }

    private static CommandResult AnswerMenu(FloatMenu menu, int option, MessageWatch watch)
    {
        if (FloatMenuOptions?.GetValue(menu) is not List<FloatMenuOption> options) return CommandResult.Fail("this game version does not expose menus");
        FloatMenuOption? picked = option >= 1 && option <= options.Count ? options[option - 1] : null;
        if (picked == null) return CommandResult.Fail(string.Create(CultureInfo.InvariantCulture, $"option {option} does not exist"));
        if (picked.Disabled) return CommandResult.Fail($"\"{picked.Label.StripTags()}\" is disabled");
        string label = picked.Label.StripTags();
        // 同 FloatMenu 被點到：先跑選項，再關選單。
        picked.Chosen(menu.givesColonistOrders, menu);
        Find.WindowStack.TryRemove(menu, doCloseSound: false);
        return CommandResult.Ok(WithGameMessages(label, watch));
    }

    private static CommandResult AnswerLordJob(Dialog_BeginLordJob dialog, int option, MessageWatch watch)
    {
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            dialog.Close(doCloseSound: false);
            return CommandResult.Ok(CancelLabel);
        }
        // 同開始鈕：條件不符時原版鈕是灰的（Enter 鍵不檢查，所以要自己擋）；通過後仍可能丟訊息、視窗留著。
        if (!dialog.CanBegin) return CommandResult.Fail("it cannot begin yet: " + LordJobBlock(dialog));
        if (Find.WindowStack.Windows.Any(w => w is Dialog_MessageBox)) return CommandResult.Fail("answer the open confirmation first");
        var before = new HashSet<Window>(Find.WindowStack.Windows);
        dialog.OnAcceptKeyPressed();
        // 確認框被否決或儀式沒有選點時，期限一到旗標就自己失效（見 PendingUiChoices）。
        ExpectTile();
        if (Find.WindowStack.Windows.Any(w => w is Dialog_MessageBox && !before.Contains(w))) return CommandResult.Ok(WithGameMessages("it asks for confirmation first", watch));
        if (Find.WindowStack.Windows.Contains(dialog))
        {
            _agentExpectsTile = false;
            return Refused("it cannot begin yet", watch);
        }
        return CommandResult.Ok(WithGameMessages("begun", watch));
    }

    private static CommandResult AnswerConfigureIdeo(Dialog_ConfigureIdeo dialog, int option)
    {
        if (option != 1) return CommandResult.Fail("option must be 1");
        if (ConfigureIdeoNext?.GetValue(dialog) is not Action next) return CommandResult.Fail("this game version does not expose this dialog");
        // 同「下一步」按鈕；沒改任何選擇時它只做這兩件事。
        dialog.Close();
        next();
        return CommandResult.Ok("kept the current ideoligion");
    }

    private static CommandResult AnswerNewColony(Dialog_ChooseThingsForNewColony dialog, int option, string? input, MessageWatch watch)
    {
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            (NewColonyCancel?.GetValue(dialog) as Action)?.Invoke();
            dialog.Close();
            return CommandResult.Ok(CancelLabel);
        }
        if (NewColonySelected?.GetValue(dialog) is not HashSet<Thing> selected
            || NewColonySelectedItemCount is not FieldInfo selectedItemCount
            || NewColonyAcceptance == null
            || NewColonyConfirm == null)
        {
            return CommandResult.Fail("this game version does not expose this dialog");
        }

        if (ParseNewColonyPicks(input, NewColonyCandidates(dialog), out List<Thing> picked) is { } parseFail) return parseFail;
        // AcceptanceReport 讀的是對話框自己的選取集合，所以先套用；被拒絕就還原，不留下半套選擇。
        var previous = new List<Thing>(selected);
        object? previousItemCount = selectedItemCount.GetValue(dialog);
        void RestoreSelection()
        {
            selected.Clear();
            selected.UnionWith(previous);
            selectedItemCount.SetValue(dialog, previousItemCount);
        }
        AcceptanceReport report;
        try
        {
            selected.Clear();
            selected.UnionWith(picked);
            List<Thing> items = NewColonyList(dialog, NewColonyItems);
            selectedItemCount.SetValue(dialog, picked.Count(items.Contains));
            report = NewColonyAcceptance.GetValue(dialog) is AcceptanceReport r ? r : AcceptanceReport.WasRejected;
        }
        catch (Exception ex)
        {
            RestoreSelection();
            return CommandResult.Fail("selection validation failed: " + ex.Message);
        }
        if (!report.Accepted)
        {
            RestoreSelection();
            return CommandResult.Fail(report.Reason.NullOrEmpty() ? "the selection is not allowed" : report.Reason.StripTags());
        }
        var colonists = picked.OfType<Pawn>().Where(p => p.IsColonist);
        bool onlySlaves = colonists.Any() && colonists.All(p => p.IsSlaveOfColony);
        // 同「接受」按鈕：後果確認框留給 choose_option。
        NewColonyConfirm.Invoke(dialog, [picked, onlySlaves]);
        return CommandResult.Ok(WithGameMessages($"selected {picked.Count}", watch));
    }

    private static CommandResult? ParseNewColonyPicks(string? input, List<Thing> candidates, out List<Thing> picked)
    {
        picked = new List<Thing>();
        foreach (string part in (input ?? string.Empty).Split(_commaSplit, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part.Trim(), CultureInfo.InvariantCulture, out int number) || number < 1 || number > candidates.Count)
                return CommandResult.Fail($"\"{part.Trim()}\" is not a listed number");
            if (!picked.Contains(candidates[number - 1])) picked.Add(candidates[number - 1]);
        }
        return null;
    }

    private static CommandResult AnswerLoad(Dialog_LoadTransporters dialog, int option, string? input, MessageWatch watch)
    {
        if (RequireTwoOptions(option) is { } badOption) return badOption;
        if (option == 2)
        {
            dialog.Close();
            return CommandResult.Ok(CancelLabel);
        }
        if (LoadTransferables?.GetValue(dialog) is not List<TransferableOneWay> transferables || LoadTryAccept == null)
            return CommandResult.Fail("this game version does not expose this dialog");
        // 先全部驗過，再從零開始套用：上一次失敗留下的數量不能混進這次。
        CommandResult? parseFail = ParseLoadCounts(input, transferables, out var counts);
        if (parseFail != null) return parseFail;
        foreach (TransferableOneWay row in transferables) row.AdjustTo(0);
        foreach ((TransferableOneWay row, int rowCount) in counts) row.AdjustTo(rowCount);
        // TryAccept 檢查失敗時丟訊息並回傳 false，視窗留著。
        if (LoadTryAccept.Invoke(dialog, parameters: null) is not true) return Refused("the loading was refused", watch);
        dialog.Close(doCloseSound: false);
        return CommandResult.Ok(WithGameMessages("loading started", watch));
    }

    private static CommandResult? ParseLoadCounts(string? input, List<TransferableOneWay> transferables, out List<(TransferableOneWay Row, int Count)> counts)
    {
        counts = new List<(TransferableOneWay Row, int Count)>();
        foreach (string part in (input ?? string.Empty).Split(_commaSplit, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = part.Split('=');
            if (!int.TryParse(pair[0].Trim(), CultureInfo.InvariantCulture, out int number) || number < 1 || number > transferables.Count) return CommandResult.Fail($"\"{part.Trim()}\" is not a listed number");
            TransferableOneWay transferable = transferables[number - 1];
            int count = transferable.MaxCount;
            if (pair.Length > 1 && !int.TryParse(pair[1].Trim(), CultureInfo.InvariantCulture, out count)) return CommandResult.Fail($"\"{part.Trim()}\" has no valid count");
            AcceptanceReport report = transferable.CanAdjustTo(count);
            if (!report.Accepted) return CommandResult.Fail($"{transferable.LabelCap}: " + (report.Reason.NullOrEmpty() ? "that count is not allowed" : report.Reason.StripTags()));
            counts.Add((transferable, count));
        }
        return null;
    }
}
