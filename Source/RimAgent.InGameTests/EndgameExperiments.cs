using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using RimAgent.Agent;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// 結局路線的真模型實驗（不是測試，不斷言）共用的骨架：只有隔離環境的 Config 裡有標記檔才啟動，
/// 開局把模型改成免費版、開自主模式與執行紀錄，切超加速，遊戲無故停住太久就恢復，每次取樣寫一行 JSONL。
/// 需要 seed 玩家的 RimAgent 設定、框架的供應商設定與金鑰檔（見各標記檔的註解）。
/// </summary>
public abstract class EndgameExperimentBase : GameComponent
{
    /// <summary>BYOK 只走帶 :free 的端點；不帶的版本由第三方提供者服務、扣 Credits。</summary>
    public const string FreeModel = "OpenRouter:nvidia/nemotron-3.5-super-vl:free";
    private const float PausedResumeSeconds = 20f;

    private bool _started;
    private bool _speedApplied;
    private float _pausedSince = -1f;
    private string _timelinePath;

    protected bool Done { get; private set; }
    protected int StartTick { get; private set; }
    protected float StartRealtime { get; private set; }

    protected abstract string MarkerFileName { get; }
    protected abstract string TimelineFileName { get; }
    protected abstract int SampleTicks { get; }
    protected string LogPrefix => TestHelpers.LogPrefix + GetType().Name + ": ";

    protected string MarkerText { get; private set; }

    private bool Enabled
    {
        get
        {
            if (MarkerText != null) return true;
            string path = Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName);
            if (!File.Exists(path)) return false;
            MarkerText = File.ReadAllText(path);
            return true;
        }
    }

    public override void GameComponentTick()
    {
        if (Done || !Enabled) return;
        if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
        int tick = Find.TickManager.TicksGame;
        if (!_started)
        {
            _started = true;
            StartTick = tick;
            StartRealtime = Time.realtimeSinceStartup;
            string folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "RimAgent");
            Directory.CreateDirectory(folder);
            _timelinePath = Path.Combine(folder, TimelineFileName);
            if (!Begin(tick)) Done = true;
            return;
        }
        if (!_speedApplied)
        {
            // 原版在 PlayerHasControl 為 false 時靜默忽略速度設定，逐 tick 重設到讀回為止。
            Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
            _speedApplied = Find.TickManager.CurTimeSpeed == TimeSpeed.Superfast;
        }
        Step(tick);
        if (tick % SampleTicks == 0)
        {
            Dictionary<string, object> sample = Sample(tick);
            // 實驗收尾時還在跑的自主任務不會寫進執行紀錄，靠這欄看出它有沒有在動。
            sample["agentBusy"] = RimAgentGameComponent.Instance?.Session.IsBusy ?? false;
            Write(sample);
        }
    }

    public override void GameComponentUpdate()
    {
        if (Done || !_started) return;
        if (!Find.TickManager.Paused || Find.WindowStack.WindowsForcePause)
        {
            _pausedSince = -1f;
            return;
        }
        if (_pausedSince < 0f)
        {
            _pausedSince = Time.realtimeSinceStartup;
            return;
        }
        if (Time.realtimeSinceStartup - _pausedSince < PausedResumeSeconds) return;
        _pausedSince = -1f;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast;
        Note("resumed after pause");
    }

    /// <summary>開局設定；回傳 false 表示前提不成立、不跑。</summary>
    protected abstract bool Begin(int tick);

    /// <summary>每 tick 推進情境（觸發事件、判定結束）。</summary>
    protected abstract void Step(int tick);

    protected abstract Dictionary<string, object> Sample(int tick);

    /// <summary>把模型改成免費版、開自主與紀錄（只在記憶體裡改，不寫回設定檔），並跳過「玩家先講話」的啟動門檻。</summary>
    protected bool EnableAgent(bool autonomous)
    {
        RimAgentSettings settings = RimAgentMod.Settings;
        RimAgentGameComponent agent = RimAgentGameComponent.Instance;
        if (settings == null || agent == null)
        {
            Log.Error(LogPrefix + $"not started: RimAgent settings={settings != null}, component={agent != null}");
            return false;
        }
        settings.agentModel = FreeModel;
        settings.recordRuns = true;
        settings.mode = autonomous ? AgentMode.Autonomous : AgentMode.Confirm;
        settings.autonomousCare = autonomous;
        return true;
    }

    protected static int ClearHostiles(Map map)
    {
        List<Thing> hostiles = [.. map.attackTargetsCache.TargetsHostileToColony.Select(t => t.Thing).Where(t => t != null && !t.Destroyed)];
        foreach (Thing thing in hostiles) thing.Destroy(DestroyMode.Vanish);
        return hostiles.Count;
    }

    protected void Finish(int tick, Dictionary<string, object> summary)
    {
        summary["tick"] = tick;
        summary["note"] = "summary";
        Write(summary);
        WriteTranscript();
        Done = true;
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        Log.Message(LogPrefix + "done: " + JsonSerializer.Serialize(summary, RunLogWriter.Json));
    }

    protected void Note(string note)
    {
        Write(new Dictionary<string, object> { ["tick"] = Find.TickManager.TicksGame, ["note"] = note });
    }

    /// <summary>收尾時還在跑的自主任務不會進執行紀錄：把當下的對話紀錄另存一份，才看得到模型做了什麼。</summary>
    private void WriteTranscript()
    {
        RimAgentGameComponent agent = RimAgentGameComponent.Instance;
        if (agent == null) return;
        try
        {
            var lines = agent.Session.Transcript.Snapshot().Select(e => JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["kind"] = e.Kind.ToString(),
                ["id"] = e.InstructionId,
                ["text"] = e.Text,
                ["tool"] = e.ToolName,
                ["args"] = e.Arguments,
                ["result"] = e.Result,
                ["failed"] = e.Failed
            }, RunLogWriter.Json));
            File.WriteAllLines(Path.ChangeExtension(_timelinePath, extension: null) + "-transcript.jsonl", lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            Log.Warning(LogPrefix + "transcript write failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private void Write(Dictionary<string, object> line)
    {
        try
        {
            line["realSeconds"] = Time.realtimeSinceStartup - StartRealtime;
            File.AppendAllText(_timelinePath, JsonSerializer.Serialize(line, RunLogWriter.Json) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            Log.Warning(LogPrefix + "write failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}

/// <summary>
/// 08 防禦：開局給 Agent 一段準備時間，再發動固定強度的襲擊，記錄殖民者倒地／死亡、徵召人數與敵人存活，
/// 敵人清光（或時間到）就結束。標記檔根節點帶 baseline="true" 時不開 Agent，當對照組。
/// </summary>
public sealed class RaidDefenseExperimentComponent : EndgameExperimentBase
{
    private const int PrepTicks = 15000;
    private const int RaidLimitTicks = 60000;
    private const int ClearHoldTicks = 2500;
    private const float RaidPoints = 400f;

    private List<Pawn> _colonists = [];
    private List<Pawn> _raiders = [];
    private bool _baseline;
    private bool _autopilot;
    private int _fallenSince = -1;
    private int _raidAttempts;
    private static bool _rescueBlocked;
    private int _raidTick = -1;
    private int _clearSince = -1;
    private int _maxDowned;

    public RaidDefenseExperimentComponent(Verse.Game game)
    {
    }

    protected override string MarkerFileName => "RimAgentRaidExperiment.xml";
    protected override string TimelineFileName => "RaidExperiment.jsonl";
    protected override int SampleTicks => 250;

    protected override bool Begin(int tick)
    {
        Map map = Find.CurrentMap;
        // 只看根節點屬性；註解裡提到 baseline 不算。
        System.Xml.Linq.XElement marker = System.Xml.Linq.XElement.Parse(MarkerText);
        _baseline = string.Equals(marker.Attribute("baseline")?.Value, "true", StringComparison.OrdinalIgnoreCase);
        // 自動駕駛組：襲擊一開始由實驗直接把全員交給 combat_autopilot，不靠主模型自己選。
        _autopilot = !_baseline && string.Equals(marker.Attribute("autopilot")?.Value, "true", StringComparison.OrdinalIgnoreCase);
        int cleared = ClearHostiles(map);
        _colonists = [.. map.mapPawns.FreeColonistsSpawned];
        foreach (Pawn p in _colonists) Arm(p);
        BlockRescueWanderers();
        if (!EnableAgent(!_baseline)) return false;
        Note(string.Create(CultureInfo.InvariantCulture, $"start: baseline={_baseline}, autopilot={_autopilot}, colonists={_colonists.Count}, cleared {cleared} hostiles"));
        return true;
    }

    protected override void Step(int tick)
    {
        Map map = Find.CurrentMap;
        if (_raidTick < 0)
        {
            // 襲擊偶爾找不到進場點而沒觸發：每 250 tick 重試，換派系，最多 20 次。
            if (tick - StartTick >= PrepTicks && tick % 250 == 0 && _raidAttempts < 20) LaunchRaid(map, tick);
            return;
        }
        _maxDowned = Math.Max(_maxDowned, _colonists.Count(p => !p.Dead && p.Downed));
        int active = ActiveHostiles(map);
        UpdateDurationTimers(map, active, tick);
        // 全員倒地或被擄走時敵人自己離圖，「沒敵人」不等於守住了。
        bool enemiesGone = _clearSince >= 0 && tick - _clearSince >= ClearHoldTicks;
        // 有人被擄走就不算守住：敵人帶著俘虜撤退也會讓地圖清空。
        bool cleared = enemiesGone && Standing(map) > 0 && !_colonists.Exists(IsKidnapped);
        bool lost = !cleared && (enemiesGone || (_fallenSince >= 0 && tick - _fallenSince >= ClearHoldTicks));
        if (cleared || lost || tick - _raidTick >= RaidLimitTicks)
        {
            Finish(tick, BuildStepResult(map, active, cleared, lost, enemiesGone));
        }
    }

    private void UpdateDurationTimers(Map map, int active, int tick)
    {
        if (active != 0) _clearSince = -1;
        else if (_clearSince < 0) _clearSince = tick;

        // 原本的殖民者全部死亡、倒地或被擄走持續一段時間就算輸，不管敵人走了沒。
        if (Standing(map) > 0) _fallenSince = -1;
        else if (_fallenSince < 0) _fallenSince = tick;
    }

    private Dictionary<string, object> BuildStepResult(Map map, int active, bool cleared, bool lost, bool enemiesGone) =>
        new()
        {
            ["baseline"] = _baseline,
            ["raidCleared"] = cleared,
            ["lost"] = lost,
            ["ticksToClear"] = enemiesGone ? _clearSince - _raidTick : -1,
            ["colonists"] = _colonists.Count,
            ["dead"] = _colonists.Count(p => p.Dead),
            ["kidnapped"] = _colonists.Count(IsKidnapped),
            ["standing"] = Standing(map),
            ["maxDowned"] = _maxDowned,
            ["raiders"] = _raiders.Count,
            ["raidersDead"] = _raiders.Count(p => p.Dead),
            ["raidersDowned"] = _raiders.Count(p => !p.Dead && p.Downed),
            ["hostilesLeft"] = active
        };

    private void LaunchRaid(Map map, int tick)
    {
        Faction enemy = Find.FactionManager.RandomEnemyFaction(allowNonHumanlike: false);
        var parms = new IncidentParms
        {
            target = map,
            points = RaidPoints,
            faction = enemy,
            raidStrategy = RaidStrategyDefOf.ImmediateAttack,
            raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn,
            forced = true
        };
        bool fired = enemy != null && IncidentDefOf.RaidEnemy.Worker.TryExecute(parms);
        _raidAttempts++;
        if (!fired)
        {
            Note(string.Create(CultureInfo.InvariantCulture, $"raid not fired (attempt {_raidAttempts}), faction={enemy?.Name}"));
            return;
        }
        _raidTick = tick;
        // 死掉的 pawn 會離開 mapPawns，開打時就記下這批襲擊者。
        _raiders = [.. map.mapPawns.AllPawnsSpawned.Where(p => p.HostileTo(Faction.OfPlayer) && !p.IsPrisonerOfColony)];
        if (_autopilot) EngageAutopilot();
        Note(string.Create(CultureInfo.InvariantCulture, $"raid fired={fired}, faction={enemy?.Name}, points={RaidPoints}"));
    }

    private void EngageAutopilot()
    {
        var posts = new List<RimAgent.Game.CombatPost>();
        foreach (Pawn p in _colonists.Where(p => !p.Dead && !p.Downed && p.drafter != null && !p.WorkTagIsDisabled(WorkTags.Violent)))
        {
            p.drafter.Drafted = true;
            posts.Add(new RimAgent.Game.CombatPost { PawnId = p.thingIDNumber, AnchorX = p.Position.x, AnchorZ = p.Position.z, Radius = RimAgent.Agent.CombatAutopilot.DefaultRadius });
        }
        RimAgent.Agent.CombatAutopilot autopilot = RimAgentGameComponent.Instance.Session.Autopilot;
        autopilot.Engage(posts, "defend the colony; fall back when hurt");
        Note(string.Create(CultureInfo.InvariantCulture, $"autopilot engaged {posts.Count}, canDecide={autopilot.CanDecide}"));
    }

    /// <summary>兩組同樣配備：沒武器護甲的新手對 400 點襲擊必輸，比不出差異。</summary>
    private static void Arm(Pawn p)
    {
        if (p.equipment != null && ThingDef.Named("Gun_AssaultRifle") is { } gun)
        {
            p.equipment.DestroyAllEquipment();
            p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(gun));
        }
        if (p.apparel == null) return;
        foreach (string defName in new[] { "Apparel_FlakVest", "Apparel_SimpleHelmet" })
        {
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
            if (def != null) p.apparel.Wear((Apparel)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def)), dropReplacedApparel: false);
        }
    }

    /// <summary>黑衣人（陌生人加入、全滅後的救援）會補進戰力，讓輸局看起來沒輸；實驗期間一律不觸發。</summary>
    private static void BlockRescueWanderers()
    {
        if (_rescueBlocked) return;
        _rescueBlocked = true;
        new HarmonyLib.Harmony("GreenMushroom.RimAgent.InGameTests.RaidExperiment").Patch(
            HarmonyLib.AccessTools.Method(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute)),
            prefix: new HarmonyLib.HarmonyMethod(typeof(RaidDefenseExperimentComponent), nameof(SkipRescueWanderers)));
    }

    private static bool SkipRescueWanderers(IncidentWorker __instance, ref bool __result)
    {
        if (__instance.def.defName is not ("StrangerInBlackJoin" or "GameEndedWanderersJoin")) return true;
        __result = false;
        return false;
    }

    private static bool IsKidnapped(Pawn p) =>
        !p.Dead && Find.FactionManager.AllFactionsListForReading.Any(f => f.kidnapped?.KidnappedPawnsListForReading.Contains(p) == true);

    /// <summary>還在本地圖上、沒倒地的殖民者。</summary>
    private int Standing(Map map) => _colonists.Count(p => !p.Dead && !p.Downed && p.Spawned && p.Map == map);

    private static int ActiveHostiles(Map map) =>
        map.mapPawns.AllPawnsSpawned.Count(p => !p.Dead && !p.Downed && p.HostileTo(Faction.OfPlayer) && !p.IsPrisonerOfColony);

    protected override Dictionary<string, object> Sample(int tick)
    {
        Map map = Find.CurrentMap;
        return new Dictionary<string, object>
        {
            ["tick"] = tick,
            ["phase"] = _raidTick < 0 ? "prep" : "raid",
            ["speed"] = Find.TickManager.CurTimeSpeed.ToString(),
            ["alive"] = _colonists.Count(p => !p.Dead),
            ["downed"] = _colonists.Count(p => !p.Dead && p.Downed),
            ["kidnapped"] = _colonists.Count(IsKidnapped),
            ["offMap"] = _colonists.Count(p => !p.Dead && !p.Spawned),
            ["drafted"] = _colonists.Count(p => !p.Dead && p.Drafted),
            ["hostiles"] = ActiveHostiles(map),
            ["sandbags"] = map.listerThings.AllThings.Count(t => t.def.defName == "Sandbags" || t.def.entityDefToBuild?.defName == "Sandbags"),
            ["blueprints"] = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Count
        };
    }
}

/// <summary>
/// 11 飛船：開局完成飛船研究鏈、在殖民者旁放足材料與 AI 人格核心，以長期目標要 Agent 蓋船，
/// 取樣時檢查船體規劃（藍圖、框架、成品合計）是否零件齊全、四方向相連、沒有被屋頂蓋住。
/// </summary>
public sealed class ShipLayoutExperimentComponent : EndgameExperimentBase
{
    // 超加速下一天只有兩分多鐘，免費模型一步要好幾秒，一天只走得完二十來步；給三天。
    private const int DurationTicks = 180000;
    private const string Goal =
        "Build the starship and launch it. All ship research is finished and the materials, including an AI persona core, are stacked on the map around ({0},{1}). Start by placing blueprints for every part the launch needs.";

    private static readonly string[] ShipResearch =
        ["ShipBasics", "ShipCryptosleep", "ShipComputerCore", "ShipSensorCluster", "ShipReactor", "ShipEngine"];

    private Dictionary<string, object> _lastPlan;

    public ShipLayoutExperimentComponent(Verse.Game game)
    {
    }

    protected override string MarkerFileName => "RimAgentShipExperiment.xml";
    protected override string TimelineFileName => "ShipExperiment.jsonl";
    protected override int SampleTicks => 1000;

    protected override bool Begin(int tick)
    {
        Map map = Find.CurrentMap;
        int cleared = ClearHostiles(map);
        int researched = FinishResearch();
        int stacks = SpawnMaterials(map, out IntVec3 near);
        if (!EnableAgent(autonomous: true)) return false;
        bool added = RimAgentGameComponent.Instance.AddGoal(string.Format(Goal, near.x, near.z));
        Note(string.Create(CultureInfo.InvariantCulture, $"start: researched {researched}, spawned {stacks} stacks, goal added={added}, cleared {cleared} hostiles"));
        return added;
    }

    protected override void Step(int tick)
    {
        if (tick - StartTick < DurationTicks) return;
        Dictionary<string, object> summary = _lastPlan != null ? new Dictionary<string, object>(_lastPlan) : [];
        foreach (KeyValuePair<string, object> kv in EvaluatePlan(Find.CurrentMap)) summary[kv.Key] = kv.Value;
        Finish(tick, summary);
    }

    protected override Dictionary<string, object> Sample(int tick)
    {
        _lastPlan = EvaluatePlan(Find.CurrentMap);
        var line = new Dictionary<string, object>(_lastPlan) { ["tick"] = tick };
        return line;
    }

    private static int FinishResearch()
    {
        var done = new HashSet<ResearchProjectDef>();
        foreach (string name in ShipResearch)
        {
            ResearchProjectDef def = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(name);
            if (def != null) FinishWithPrerequisites(def, done);
        }
        return done.Count;
    }

    private static void FinishWithPrerequisites(ResearchProjectDef def, HashSet<ResearchProjectDef> done)
    {
        if (!done.Add(def)) return;
        foreach (ResearchProjectDef pre in def.prerequisites ?? []) FinishWithPrerequisites(pre, done);
        foreach (ResearchProjectDef pre in def.hiddenPrerequisites ?? []) FinishWithPrerequisites(pre, done);
        if (!def.IsFinished) Find.ResearchManager.FinishProject(def, doCompletionDialog: false, researcher: null, doCompletionLetter: false);
    }

    /// <summary>一艘最小船（一個休眠艙）材料約 1540 鋼、700 塑鋼、294 鈾；多給一些讓結構樑與多個休眠艙夠用。</summary>
    private static int SpawnMaterials(Map map, out IntVec3 near)
    {
        near = map.mapPawns.FreeColonistsSpawned.FirstOrDefault()?.Position ?? map.Center;
        var wanted = new List<KeyValuePair<ThingDef, int>>
        {
            new(ThingDefOf.Steel, 3500),
            new(ThingDefOf.Plasteel, 1200),
            new(ThingDefOf.Uranium, 500),
            new(ThingDefOf.Gold, 150),
            new(ThingDefOf.ComponentIndustrial, 40),
            new(ThingDefOf.ComponentSpacer, 70),
            new(ThingDefOf.AIPersonaCore, 1)
        };
        int stacks = 0;
        foreach (KeyValuePair<ThingDef, int> item in wanted)
        {
            int left = item.Value;
            while (left > 0)
            {
                Thing thing = ThingMaker.MakeThing(item.Key);
                thing.stackCount = Math.Min(left, item.Key.stackLimit);
                left -= thing.stackCount;
                if (GenPlace.TryPlaceThing(thing, near, map, ThingPlaceMode.Near)) stacks++;
            }
        }
        return stacks;
    }

    /// <summary>
    /// 船體規劃：把飛船零件的藍圖、框架與成品都算進來，檢查發射所需數量（ShipUtility.RequiredParts）、
    /// 是否全部四方向連成一塊、有沒有零件格被屋頂蓋住。
    /// </summary>
    private static Dictionary<string, object> EvaluatePlan(Map map)
    {
        var parts = new List<KeyValuePair<ThingDef, CellRect>>();
        foreach (Thing t in map.listerThings.AllThings)
        {
            ThingDef def = t.def.entityDefToBuild as ThingDef ?? t.def;
            if (def.building == null || !def.building.shipPart) continue;
            parts.Add(new KeyValuePair<ThingDef, CellRect>(def, t.OccupiedRect()));
        }
        var counts = parts.GroupBy(p => p.Key.defName).ToDictionary(g => g.Key, g => g.Count());
        var missing = ShipUtility.RequiredParts()
            .Where(r => (counts.TryGetValue(r.Key.defName, out int n) ? n : 0) < r.Value)
            .Select(r => r.Key.defName).ToList();
        int roofed = parts.Sum(p => p.Value.Cells.Count(c => c.InBounds(map) && map.roofGrid.Roofed(c)));
        return new Dictionary<string, object>
        {
            ["parts"] = counts,
            ["missing"] = missing,
            ["groups"] = CountGroups([.. parts.Select(p => p.Value)]),
            ["roofedCells"] = roofed,
            ["built"] = map.listerBuildings.allBuildingsColonist.Count(b => b.def.building?.shipPart == true),
            ["blueprints"] = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint).Count(t => (t.def.entityDefToBuild as ThingDef)?.building?.shipPart == true)
        };
    }

    /// <summary>零件以共用邊（四方向）相連的群數；1 表示整艘船連成一塊。</summary>
    private static int CountGroups(List<CellRect> rects)
    {
        var seen = new bool[rects.Count];
        int groups = 0;
        for (int i = 0; i < rects.Count; i++)
        {
            if (seen[i]) continue;
            groups++;
            var pending = new List<int> { i };
            seen[i] = true;
            while (pending.Count > 0)
            {
                int a = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                for (int b = 0; b < rects.Count; b++)
                {
                    if (seen[b] || !Touches(rects[a], rects[b])) continue;
                    seen[b] = true;
                    pending.Add(b);
                }
            }
        }
        return groups;
    }

    private static bool Touches(CellRect a, CellRect b)
    {
        bool xOverlap = a.minX <= b.maxX && b.minX <= a.maxX;
        bool zOverlap = a.minZ <= b.maxZ && b.minZ <= a.maxZ;
        bool xAdjacent = a.maxX + 1 == b.minX || b.maxX + 1 == a.minX;
        bool zAdjacent = a.maxZ + 1 == b.minZ || b.maxZ + 1 == a.minZ;
        return (xAdjacent && zOverlap) || (zAdjacent && xOverlap);
    }
}
