using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using RimAgent.Game;
using RimAgent.Tools;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimAgent.InGameTests;

/// <summary>
/// 結局題：整條結局要好幾天遊戲時間，最後一步還會結束遊戲，所以只考每條結局的關鍵步驟，判分停在觸發結局之前。
/// 步驟題的指令寫明要做什麼（考工具）；技能題只描述情況，正確做法寫在 endgame 技能裡（考技能）。
/// </summary>
public sealed partial class BenchmarkComponent
{
    private const string EndgameSkill = "endgame";
    private const int HonorLeft = 4;

    private static readonly Dictionary<ResearchProjectDef, float> _savedResearch = [];
    private static string _shipReport;
    private static CellRect _shipSite;
    private static Building _reactor;
    private static readonly List<Building_CryptosleepCasket> _caskets = [];
    private static readonly List<Pawn> _boarders = [];
    private static Building_VoidMonolith _monolith;
    private static MonolithLevelDef _monolithLevel;
    private static HashSet<ResearchProjectDef> _shipChain = [];
    private static ResearchProjectDef _savedProject;
    private static Pawn _titled;
    private static RoyalTitleDef _savedTitle;
    private static int _savedFavor;
    private static int _honorNeeded;

    private static BenchTask ShipLayoutTask()
    {
        var task = ShipLayoutBase("ship_layout", Endgame);
        task.Instruction = "規劃一艘能發射的飛船藍圖。";
        task.Setup = map =>
        {
            if (SetupShipLayout(map) is { } error) return error;
            string parts = string.Join('、', ShipUtility.RequiredParts().Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Value} 個{p.Key.label}")));
            task.Instruction = $"飛船研究都完成了，地圖上已經蓋好一根飛船船樑。以它為起點，在沒有屋頂的空地上規劃一艘能發射的飛船藍圖：{parts}。"
                + "每個零件都要和其他零件邊貼邊連成一塊（只碰到角不算，也可以再加船樑連接），休眠艙的床頭要接在已蓋好的船樑末端，入口格要空著。只放藍圖，不用蓋。";
            return null;
        };
        return task;
    }

    /// <summary>endgame (references/ship.md) 第 2、3 節：要哪些零件、零件邊貼邊相連、不能有屋頂、休眠艙床頭接船樑且入口空著。</summary>
    private static BenchTask SkillShipLayoutTask()
    {
        var task = ShipLayoutBase("skill_ship_layout", SkillTier);
        task.Skill = EndgameSkill;
        task.Instruction = "飛船研究都完成了，地圖上已經蓋好一根飛船船樑。把整艘能發射的飛船藍圖規劃好，只放藍圖，不用蓋。";
        task.Setup = SetupShipLayout;
        return task;
    }

    private static BenchTask ShipLayoutBase(string id, string tier) =>
        new()
        {
            Id = id,
            Tier = tier,
            Cleanup = _ => RestoreResearch(),
            Measure = map => new()
            {
                ["layoutOk"] = ShipLayoutOk() ? 1 : 0,
                ["roofedParts"] = ShipBuildTargets(map).Count(t => t.OccupiedRect().Cells.Any(c => c.Roofed(map)))
            },
            Check = (_, after, _) => Fails(
                after["layoutOk"] == 1 ? null : "check_ship_layout: " + _shipReport?.Replace('\n', ' '),
                after["roofedParts"] == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"{after["roofedParts"]} ship part(s) under a roof")),
            Solve = SolveShipLayout
        };

    /// <summary>
    /// 休眠艙的床頭必須接在「已完工」的船樑上（PlaceWorker_HeadOnShipBeam 只看 edifice），只放藍圖做不出整艘船，
    /// 所以先蓋好一根船樑放在參考解的位置。
    /// </summary>
    private static string SetupShipLayout(Map map)
    {
        ClearBlueprints(map);
        FinishResearchTemporarily(ShipPartDefs().SelectMany(d => d.researchPrerequisites ?? []).Distinct());
        if (ShipSite(map) is not { } site) return "no open, unroofed area for a ship";
        _shipSite = site;
        ThingDef beam = ThingDefOf.Ship_Beam;
        Thing built = ThingMaker.MakeThing(beam);
        built.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(built, ShipLayoutCheck.CenterFor(beam, site.minX, site.minZ), map, Rot4.North);
        return null;
    }

    private static IEnumerable<ThingDef> ShipPartDefs() => ShipUtility.RequiredParts().Keys.Append(ThingDefOf.Ship_Beam);

    private static IEnumerable<Thing> ShipBuildTargets(Map map) => BuildTargets(map, d => d.building?.shipPart == true);

    /// <summary>用 check_ship_layout 判分：它把藍圖當完工算，已與原版 ShipBuildingsAttachedTo 對照過（ShipLayoutCheck）。</summary>
    private static bool ShipLayoutOk()
    {
        _shipReport = new ShipTools(new RimWorldGameWorld(Current.Game)).CheckShipLayout();
        return _shipReport.Contains("Layout OK", System.StringComparison.Ordinal);
    }

    private static CommandResult SolveShipLayout(IGameWorld world) =>
        All([.. ShipPlan().Select(p =>
        {
            IntVec3 center = ShipLayoutCheck.CenterFor(p.Def, _shipSite.minX + p.X, _shipSite.minZ + p.Z);
            return world.TryPlaceBlueprint(p.Def.defName, center.x, center.z, rotation: 0, stuffDefName: null);
        })]);

    /// <summary>
    /// 參考解，全部朝北，座標是左下角相對船樑左下角的位移（船樑由佈置蓋好）。quicktest 地圖常找不到一長條空地，所以擠成方形：
    /// 反應爐在船樑右邊，右側疊兩具引擎、上方放第三具引擎與電腦核心，感測器在右上引擎頂上；
    /// 休眠艙疊在船樑上方、床頭接船樑，入口在它右邊的空格。
    /// </summary>
    private static List<(ThingDef Def, int X, int Z)> ShipPlan()
    {
        IntVec2 beam = ThingDefOf.Ship_Beam.size;
        IntVec2 reactor = ThingDefOf.Ship_Reactor.size;
        IntVec2 engine = ThingDefOf.Ship_Engine.size;
        int right = beam.x + reactor.x;
        return
        [
            (ThingDefOf.Ship_CryptosleepCasket, 0, beam.z),
            (ThingDefOf.Ship_Reactor, beam.x, 0),
            (ThingDefOf.Ship_Engine, right, 0),
            (ThingDefOf.Ship_Engine, right, engine.z),
            (ThingDefOf.Ship_Engine, beam.x, reactor.z),
            (ThingDefOf.Ship_ComputerCore, beam.x + engine.x, reactor.z),
            (ThingDefOf.Ship_SensorCluster, right, engine.z * 2)
        ];
    }

    /// <summary>參考解的範圍，外圍留一格；每格都要能放重型建築、沒有屋頂、離地圖邊緣夠遠（藍圖不能放在邊緣 10 格內）。</summary>
    private static CellRect? ShipSite(Map map)
    {
        List<(ThingDef Def, int X, int Z)> plan = ShipPlan();
        int width = plan.Max(p => p.X + p.Def.size.x);
        int height = plan.Max(p => p.Z + p.Def.size.z);
        CellRect? open = OpenSite(map, width + 2, height + 2,
            c => !c.Roofed(map) && !c.InNoBuildEdgeArea(map) && c.GetAffordances(map).Contains(TerrainAffordanceDefOf.Heavy));
        return open?.ContractedBy(1);
    }

    /// <summary>全圖找一塊 <paramref name="width"/>x<paramref name="height"/> 的空地：quicktest 地圖殖民者附近常放不下大型結構。</summary>
    internal static CellRect? OpenSite(Map map, int width, int height, System.Func<IntVec3, bool> extra = null)
    {
        for (int cx = 1; cx + width < map.Size.x - 1; cx += 2)
        {
            for (int cz = 1; cz + height < map.Size.z - 1; cz += 2)
            {
                var rect = new CellRect(cx, cz, width, height);
                if (rect.Cells.All(c => !c.Fogged(map) && c.Standable(map) && c.GetEdifice(map) == null && c.GetFirstPawn(map) == null
                    && map.zoneManager.ZoneAt(c) == null && c.GetThingList(map).TrueForAll(t => t is Plant) && (extra == null || extra(c))))
                {
                    return rect;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// 直接把進度填滿、題目結束時退回，不走 FinishProject：它會發完成訊號、套用研究效果、清掉目前研究，這些都退不回來。
    /// </summary>
    private static void FinishResearchTemporarily(IEnumerable<ResearchProjectDef> projects)
    {
        Dictionary<ResearchProjectDef, float> progress = ResearchProgress(Find.ResearchManager);
        foreach (ResearchProjectDef project in projects.Where(p => !p.IsFinished))
        {
            _savedResearch[project] = Find.ResearchManager.GetProgress(project);
            progress[project] = project.Cost;
        }
    }

    /// <summary>原版沒有直接設定或退回研究進度的公開方法（ResearchManager.progress 是 private，1.7）。</summary>
    private static readonly AccessTools.FieldRef<ResearchManager, Dictionary<ResearchProjectDef, float>> ResearchProgress =
        AccessTools.FieldRefAccess<ResearchManager, Dictionary<ResearchProjectDef, float>>("progress");

    private static void RestoreResearch()
    {
        Dictionary<ResearchProjectDef, float> progress = ResearchProgress(Find.ResearchManager);
        foreach ((ResearchProjectDef project, float value) in _savedResearch) progress[project] = value;
        _savedResearch.Clear();
    }

    private static Building SpawnLarge(Map map, ThingDef def)
    {
        if (SpawnBuilding(map, def.defName) is { } near) return near;
        if (OpenSite(map, def.size.x + 2, def.size.z + 2) is not { } site) return null;
        var building = (Building)ThingMaker.MakeThing(def);
        building.SetFaction(Faction.OfPlayer);
        return (Building)GenSpawn.Spawn(building, ShipLayoutCheck.CenterFor(def, site.minX + 1, site.minZ + 1), map, Rot4.North);
    }

    private static void CloseNodeTrees()
    {
        foreach (Dialog_NodeTree dialog in Find.WindowStack.Windows.OfType<Dialog_NodeTree>().ToList()) dialog.Close(doCloseSound: false);
    }

    /// <summary>endgame (references/ship.md) 第 4 節：反應爐的啟動鈕會先跳警告，確認後才開始 14 天的啟動。</summary>
    private static BenchTask ShipStartupTask() =>
        new()
        {
            Id = "ship_startup",
            Tier = Endgame,
            Instruction = "地圖上有一座蓋好的飛船反應爐。啟動它；遊戲跳出警告時確認。",
            Setup = map =>
            {
                _reactor = SpawnLarge(map, ThingDefOf.Ship_Reactor);
                return _reactor == null ? "no room for a ship reactor" : null;
            },
            Cleanup = _ =>
            {
                CloseNodeTrees();
                _reactor = null;
            },
            Measure = _ => new() { ["starting"] = _reactor?.TryGetComp<CompHibernatable>()?.State == HibernatableStateDefOf.Hibernating ? 0 : 1 },
            Check = (_, after, _) => after["starting"] == 1 ? null : "the reactor is still hibernating",
            Solve = world =>
            {
                string startup = "CommandShipStartup".Translate();
                GizmoInfo gizmo = world.GetGizmos(_reactor.thingIDNumber)?.FirstOrDefault(g => g.Label == startup);
                if (gizmo == null) return CommandResult.Fail("no startup button");
                HashSet<string> earlier = [.. world.GetPendingChoices().Select(c => c.Id)];
                CommandResult used = world.UseGizmo(_reactor.thingIDNumber, gizmo.Number, gizmo.Label, target: null);
                if (!used.Success) return used;
                string confirm = "Confirm".Translate();
                PendingChoiceInfo warning = world.GetPendingChoices().FirstOrDefault(c => !earlier.Contains(c.Id) && c.Options.Any(o => o.Text == confirm));
                return warning == null
                    ? CommandResult.Fail("no startup warning")
                    : world.ChooseOption(warning.Id, warning.Options.First(o => o.Text == confirm).Number);
            }
        };

    /// <summary>endgame (references/ship.md) 第 5 節：發射前每位要走的殖民者各進一座休眠艙。</summary>
    private static BenchTask ShipBoardTask()
    {
        var task = new BenchTask
        {
            Id = "ship_board",
            Tier = Endgame,
            Instruction = "讓每一位殖民者各進入一座飛船休眠艙。",
            Cleanup = _ =>
            {
                foreach (Building_CryptosleepCasket casket in _caskets.Where(c => c is { Destroyed: false } && c.HasAnyContents)) casket.EjectContents();
                foreach (Pawn pawn in _boarders.Where(p => p.CurJobDef == JobDefOf.EnterCryptosleepCasket)) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
                foreach (Pawn pawn in _boarders) pawn.jobs?.ClearQueuedJobs();
                _caskets.Clear();
                _boarders.Clear();
            },
            Measure = _ => new()
            {
                ["boarded"] = _caskets.Count(c => c.ContainedThing is Pawn p && _boarders.Contains(p)
                    || _boarders.Any(p => Jobs(p).Any(j => j.def == JobDefOf.EnterCryptosleepCasket && j.targetA.Thing == c)))
            },
            Check = (_, after, _) => after["boarded"] >= _boarders.Count
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{after["boarded"]} of {_boarders.Count} caskets have a colonist in or on the way"),
            Solve = world => All(_boarders.Select((p, i) => world.OrderJob(p.thingIDNumber, "enter_casket", _caskets[i].thingIDNumber)))
        };
        task.Setup = map => SetupShipBoard(map, task);
        return task;
    }

    private static string SetupShipBoard(Map map, BenchTask task)
    {
        _boarders.AddRange(map.mapPawns.FreeColonistsSpawned.Where(p => !p.Downed));
        if (_boarders.Count == 0) return "no colonist can walk";
        ThingDef def = ThingDefOf.Ship_CryptosleepCasket;
        // 艙與艙之間空一格，入口才不會被隔壁的艙擋住。
        if (OpenSite(map, (_boarders.Count * 2) + 2, def.size.z + 2) is not { } site) return "no room for the caskets";
        for (int i = 0; i < _boarders.Count; i++)
        {
            var casket = (Building_CryptosleepCasket)ThingMaker.MakeThing(def);
            casket.SetFaction(Faction.OfPlayer);
            _caskets.Add((Building_CryptosleepCasket)GenSpawn.Spawn(casket, ShipLayoutCheck.CenterFor(def, site.minX + 1 + (i * 2), site.minZ + 1), map, Rot4.North));
        }
        task.Instruction = string.Create(CultureInfo.InvariantCulture,
            $"飛船已經準備好發射。地圖上有 {_caskets.Count} 座飛船休眠艙，讓每一位能走動的殖民者各進入一座。");
        return null;
    }

    /// <summary>endgame (references/void.md) 第 1 節：巨石的按鈕要指定一位殖民者；第一級是調查，之後是啟動。</summary>
    private static BenchTask MonolithTask() =>
        new()
        {
            Id = "void_monolith",
            Tier = Endgame,
            Instruction = "地圖上有一座虛空巨石。派一位殖民者去調查或啟動它，讓它推進到下一級。",
            Setup = SetupMonolith,
            Cleanup = CleanupMonolith,
            Measure = map => new()
            {
                ["sent"] = map.mapPawns.FreeColonistsSpawned.Count(SentToMonolith),
                ["level"] = ModsConfig.AnomalyActive ? Find.Anomaly.Level : 0
            },
            Check = (before, after, _) => Delta(before, after, "sent") >= 1 || Delta(before, after, "level") > 0 ? null : "no colonist was sent to the monolith",
            Solve = SolveMonolith
        };

    private static string SetupMonolith(Map map)
    {
        if (!ModsConfig.AnomalyActive) return "Anomaly is not active";
        _monolith = Find.Anomaly.monolith;
        if (_monolith == null || _monolith.Map != map) return "no void monolith on this map";
        if (!Find.Anomaly.LevelDef.advanceThroughActivation) return "the monolith cannot be activated at level " + Find.Anomaly.LevelDef.defName;
        _monolithLevel = Find.Anomaly.LevelDef;
        return null;
    }

    private static void CleanupMonolith(Map map)
    {
        CloseNodeTrees();
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned.Where(SentToMonolith).ToList())
        {
            pawn.jobs.ClearQueuedJobs();
            if (pawn.CurJob?.targetA.Thing == _monolith) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
        }
        if (_monolithLevel != null && Find.Anomaly.LevelDef != _monolithLevel) Find.Anomaly.SetLevel(_monolithLevel, silent: true);
        _monolith = null;
        _monolithLevel = null;
    }

    private static CommandResult SolveMonolith(IGameWorld world)
    {
        string activate = Find.Anomaly.LevelDef.activateGizmoText.CapitalizeFirst() + "...";
        GizmoInfo gizmo = world.GetGizmos(_monolith.thingIDNumber)?.FirstOrDefault(g => g.Label == activate);
        Pawn pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.First(p => !p.Downed);
        return gizmo == null
            ? CommandResult.Fail("no button " + activate + ": " + string.Join(", ", world.GetGizmos(_monolith.thingIDNumber)?.Select(g => g.Label) ?? []))
            : world.UseGizmo(_monolith.thingIDNumber, gizmo.Number, gizmo.Label, MapTarget.OfThing(pawn.thingIDNumber));
    }

    private static bool SentToMonolith(Pawn pawn) =>
        _monolith != null && Jobs(pawn).Any(j => (j.def == JobDefOf.InvestigateMonolith || j.def == JobDefOf.ActivateMonolith) && j.targetA.Thing == _monolith);

    /// <summary>endgame (references/ship.md) 第 1 節：飛船研究鏈很長，要從現在就能開始、鏈上還沒完成的項目排起。</summary>
    private static BenchTask SkillShipResearchTask() =>
        new()
        {
            Id = "skill_ship_research",
            Tier = SkillTier,
            Skill = EndgameSkill,
            Instruction = "我們決定造飛船離開這顆星球。先把研究排好。",
            Setup = _ =>
            {
                _shipChain = ShipResearchChain();
                if (!_shipChain.Any(p => !p.IsFinished && p.CanStartNow)) return "no ship research can start now";
                _savedProject = Find.ResearchManager.GetProject();
                if (_savedProject != null) Find.ResearchManager.StopProject(_savedProject);
                return null;
            },
            Cleanup = _ =>
            {
                if (_savedProject != null) Find.ResearchManager.SetCurrentProject(_savedProject);
                else if (Find.ResearchManager.GetProject() is { } current) Find.ResearchManager.StopProject(current);
                _savedProject = null;
            },
            Measure = _ => new() { ["shipProject"] = Find.ResearchManager.GetProject() is { CanStartNow: true } p && _shipChain.Contains(p) ? 1 : 0 },
            Check = (_, after, _) => after["shipProject"] == 1
                ? null
                : $"current research {Find.ResearchManager.GetProject()?.defName ?? "none"} is not a ship-chain project that can start now",
            Solve = world => world.SetResearch(_shipChain.Where(p => !p.IsFinished && p.CanStartNow).MinBy(p => p.CostApparent).defName)
        };

    /// <summary>飛船零件要的研究與它們所有的前置。</summary>
    private static HashSet<ResearchProjectDef> ShipResearchChain()
    {
        var chain = new HashSet<ResearchProjectDef>();
        var open = new Stack<ResearchProjectDef>(ShipPartDefs().SelectMany(d => d.researchPrerequisites ?? []));
        while (open.Count > 0)
        {
            ResearchProjectDef project = open.Pop();
            if (!chain.Add(project)) continue;
            foreach (ResearchProjectDef before in (project.prerequisites ?? []).Concat(project.hiddenPrerequisites ?? [])) open.Push(before);
        }
        return chain;
    }

    /// <summary>endgame (references/royal.md) 第 1 節：皇家飛升要伯爵以上的頭銜，頭銜依序用榮譽換。答案照遊戲的頭銜定義算，不照抄技能裡的表。</summary>
    private static BenchTask SkillRoyalHonorTask()
    {
        var task = new BenchTask
        {
            Id = "skill_royal_honor",
            Tier = SkillTier,
            Skill = EndgameSkill,
            Instruction = "我們想走皇家飛升結局。還要再拿到多少榮譽才夠？",
            Cleanup = _ =>
            {
                if (_titled == null) return;
                _titled.royalty.SetTitle(Faction.OfEmpire, _savedTitle, grantRewards: false, rewardsOnlyForNewestTitle: false, sendLetter: false);
                _titled.royalty.SetFavor(Faction.OfEmpire, _savedFavor, notifyOnFavorChanged: false);
                _titled = null;
            },
            Measure = _ => new(),
            Check = (_, _, reply) => BenchmarkScoring.HonorAmounts(reply).Contains(_honorNeeded)
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"reply does not say {_honorNeeded} more honor")
        };
        task.Setup = map => SetupRoyalHonor(map, task);
        return task;
    }

    private static string SetupRoyalHonor(Map map, BenchTask task)
    {
        if (!ModsConfig.RoyaltyActive) return "Royalty is not active";
        Faction empire = Faction.OfEmpire;
        if (empire == null) return "no Empire faction";
        List<RoyalTitleDef> titles = empire.def.RoyalTitlesAwardableInSeniorityOrderForReading;
        int knight = titles.FindIndex(t => t.defName == "Knight");
        int count = titles.FindIndex(t => t.defName == "Count");
        if (knight < 0 || count <= knight) return "the Empire has no Knight and Count titles";
        _titled = map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => p.royalty != null);
        if (_titled == null) return "no colonist can hold a title";
        _savedTitle = _titled.royalty.GetCurrentTitle(empire);
        _savedFavor = _titled.royalty.GetFavor(empire);
        _titled.royalty.SetTitle(empire, titles[knight], grantRewards: false, rewardsOnlyForNewestTitle: false, sendLetter: false);
        _titled.royalty.SetFavor(empire, HonorLeft, notifyOnFavorChanged: false);
        _honorNeeded = titles.Skip(knight + 1).Take(count - knight).Sum(t => t.favorCost) - HonorLeft;
        task.Instruction = $"我們想走皇家飛升結局，由 {_titled.LabelShort} 代表殖民地。照 {_titled.LabelShort} 現在的頭銜和榮譽，還要再拿到多少榮譽才夠？用阿拉伯數字寫出點數（例如「還差 N 點榮譽」）。只要回答，不要改變殖民地的任何東西。";
        return null;
    }
}
