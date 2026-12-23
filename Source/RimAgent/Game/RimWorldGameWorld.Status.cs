using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace RimAgent.Game;

internal sealed partial class RimWorldGameWorld
{
    public ColonyOverview GetOverview()
    {
        Map map = Map;
        List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned;
        return new ColonyOverview
        {
            ColonyName = map.Parent?.Label ?? Faction.OfPlayer?.Name ?? string.Empty,
            ColonistCount = colonists.Count,
            Year = GenLocalDate.Year(map),
            Season = GenLocalDate.Season(map).ToString(),
            DayOfSeason = GenLocalDate.DayOfSeason(map),
            Hour = GenLocalDate.HourInteger(map),
            Weather = map.weatherManager.curWeather?.label ?? string.Empty,
            OutdoorTemperatureC = map.mapTemperature.OutdoorTemp,
            Wealth = map.wealthWatcher.WealthTotal,
            Factions = [.. Find.FactionManager.AllFactionsVisible.Where(f => !f.IsPlayer)
                .Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Name} {f.PlayerGoodwill:+0;-0;0} ({f.PlayerRelationKind.GetLabel()})"))],
            HostileCount = CountHostiles(map),
            ColonistsNearMentalBreak = colonists.Count(IsNearMentalBreak)
        };
    }

    private struct SignalsAccumulator
    {
        public int HostileCount;
        public float FoodNutrition;
        public int Fires;
        public int ColonistCount;
        public int NearMentalBreak;
        public int DownedOrBleeding;

        public void AccumulateColonists(List<Pawn>? colonists)
        {
            if (colonists == null) return;
            for (int p = 0; p < colonists.Count; p++)
            {
                AccumulateColonist(colonists[p]);
            }
        }

        public void AccumulateColonist(Pawn pawn)
        {
            // 每 500 tick 跑一次，外層抓到例外就整次作廢：其他模組的 pawn 一丟例外自主模式就停擺。
            // 逐個隔離，全部讀完才一起計入，壞掉的那一位整個不算，不留半套計數。
            bool nearBreak;
            bool downed;
            try
            {
                nearBreak = IsNearMentalBreak(pawn);
                downed = IsMedicalEmergency(pawn);
            }
            catch (Exception ex)
            {
                WarnModError(pawn, "autonomous signals", ex);
                return;
            }
            ColonistCount++;
            if (nearBreak) NearMentalBreak++;
            if (downed) DownedOrBleeding++;
        }
    }

    /// <summary>
    /// 自主排程器每 500 tick 要的數字，不建完整快照（GetOverview／GetResources 會為每個威脅與資源配置物件）。
    /// 除了應急訊號，也收遊戲目前的警報，讓排程器看出基地在慢慢壞掉。
    /// </summary>
    internal static Agent.AutonomousSignals GetAutonomousSignals()
    {
        List<Map>? maps = Find.Maps;
        var accumulator = new SignalsAccumulator();
        List<(string Label, bool Critical)> alerts = [.. ActiveAlerts().Select(a => (a.Label, a.Priority == AlertPriority.Critical))];
        var mapIncidents = new List<string>();

        if (maps != null)
        {
            CollectAllMapSignals(maps, ref accumulator, mapIncidents);
        }

        CollectCaravanSignals(alerts, ref accumulator);

        return new Agent.AutonomousSignals
        {
            HostileCount = accumulator.HostileCount,
            NearMentalBreakCount = accumulator.NearMentalBreak,
            FoodNutrition = accumulator.FoodNutrition,
            ColonistCount = accumulator.ColonistCount,
            DownedOrBleedingCount = accumulator.DownedOrBleeding,
            FireCount = accumulator.Fires,
            AlertCount = alerts.Count(a => !a.Critical),
            CriticalAlertCount = alerts.Count(a => a.Critical),
            Alerts = string.Join("; ", alerts.Select(a => (a.Critical ? "[Critical] " : string.Empty) + a.Label)),
            MapIncidents = string.Join("; ", mapIncidents)
        };
    }

    private static void CollectAllMapSignals(
        List<Map> maps,
        ref SignalsAccumulator accumulator,
        List<string> mapIncidents)
    {
        bool multiMap = maps.Count > 1;
        for (int m = 0; m < maps.Count; m++)
        {
            int prevHostiles = accumulator.HostileCount, prevFires = accumulator.Fires, prevEmergencies = accumulator.DownedOrBleeding;
            AccumulateMapSignals(maps[m], ref accumulator);
            if (!multiMap || maps[m] is not { } map) continue;

            string? incident = FormatMapIncident(map, accumulator.HostileCount - prevHostiles, accumulator.Fires - prevFires, accumulator.DownedOrBleeding - prevEmergencies);
            if (incident != null) mapIncidents.Add(incident);
        }
    }

    private static string? FormatMapIncident(Map map, int hostiles, int fires, int emergencies)
    {
        if (hostiles <= 0 && fires <= 0 && emergencies <= 0) return null;
        string label = map.Parent?.LabelCap ?? ("Map " + map.uniqueID.ToString(CultureInfo.InvariantCulture));
        var issues = new List<string>();
        if (hostiles > 0) issues.Add(string.Create(CultureInfo.InvariantCulture, $"{hostiles} hostiles"));
        if (fires > 0) issues.Add(string.Create(CultureInfo.InvariantCulture, $"{fires} fires"));
        if (emergencies > 0) issues.Add(string.Create(CultureInfo.InvariantCulture, $"{emergencies} medical emergencies"));
        return string.Create(CultureInfo.InvariantCulture, $"[{map.uniqueID}] {label}: {string.Join(", ", issues)}");
    }

    private static void CollectCaravanSignals(List<(string Label, bool Critical)> alerts, ref SignalsAccumulator accumulator)
    {
        WorldObjectsHolder? holder = Find.WorldObjects;
        List<Caravan>? caravans = holder?.Caravans;
        if (holder == null || caravans == null) return;
        for (int i = 0; i < caravans.Count; i++)
        {
            Caravan c = caravans[i];
            if (c == null || !c.IsPlayerControlled) continue;
            try
            {
                if (c.AllOwnersDowned)
                {
                    alerts.Add(($"Caravan {c.LabelCap} all owners downed", true));
                }
                float foodDays = c.DaysWorthOfFood.days;
                if (foodDays < 1.5f)
                {
                    alerts.Add((string.Create(CultureInfo.InvariantCulture, $"Caravan {c.LabelCap} low food ({foodDays:F1} days)"), true));
                }
                if (!c.pather.MovingNow && !c.NightResting && holder.ObjectsAt(c.Tile).Any(o => o != c))
                {
                    alerts.Add(($"Caravan {c.LabelCap} arrived and waiting at destination", false));
                }
                CollectCaravanPawnSignals(c, alerts, ref accumulator);
            }
            catch (Exception ex)
            {
                WarnModError(pawn: null, "caravan signals", ex);
            }
        }
    }

    private static void CollectCaravanPawnSignals(Caravan caravan, List<(string Label, bool Critical)> alerts, ref SignalsAccumulator accumulator)
    {
        List<Pawn>? pawns = caravan.PawnsListForReading;
        if (pawns == null) return;
        int sickOrBleeding = 0;
        int mentalBreak = 0;
        for (int p = 0; p < pawns.Count; p++)
        {
            Pawn pawn = pawns[p];
            if (pawn == null || !pawn.IsFreeColonist) continue;
            accumulator.AccumulateColonist(pawn);
            if (IsMedicalEmergency(pawn) || pawn.health?.hediffSet?.AnyHediffMakesSickThought == true) sickOrBleeding++;
            if (pawn.InMentalState) mentalBreak++;
        }
        if (sickOrBleeding > 0)
        {
            alerts.Add((string.Create(CultureInfo.InvariantCulture, $"Caravan {caravan.LabelCap} has {sickOrBleeding} sick/injured colonist(s)"), true));
        }
        if (mentalBreak > 0)
        {
            alerts.Add((string.Create(CultureInfo.InvariantCulture, $"Caravan {caravan.LabelCap} has {mentalBreak} colonist(s) in mental break"), true));
        }
    }

    private static void AccumulateMapSignals(Map? map, ref SignalsAccumulator accumulator)
    {
        if (map == null) return;
        // 地圖層的讀數不包 try：讀一半就把食物當 0 會造成假警報，寧可整次作廢。
        // 會跑到其他模組程式的攻擊目標已在 CountHostiles 裡逐個隔離。
        accumulator.HostileCount += CountHostiles(map);
        accumulator.FoodNutrition += map.resourceCounter.TotalHumanEdibleNutrition;
        accumulator.Fires += FireCount(map);
        accumulator.AccumulateColonists(map.mapPawns.FreeColonistsSpawned);
    }

    /// <summary>
    /// 構成實際威脅的敵對 pawn 數，沿用原版判定（攻擊目標快取＋IsActiveThreatTo）。
    /// 倒地、休眠中的機兵群、迷霧裡、逃跑中的都不算：留著會讓「襲擊結束」的邊緣永遠不歸零，
    /// 下一波真襲擊就觸發不了。守巢的蟲族照算（蟲災本身就是襲擊）。火與敵方砲塔也不算。
    /// </summary>
    public int GetHostileCount() => CountHostiles(Map);

    public IReadOnlyList<int> GetColonistsInMedicalEmergency()
    {
        var ids = new List<int>();
        foreach (Pawn pawn in Map.mapPawns.FreeColonistsSpawned)
        {
            // 與排程器訊號一樣逐個隔離：其他模組的 pawn 丟例外就跳過，不讓等待工具整個失敗。
            try
            {
                if (IsMedicalEmergency(pawn)) ids.Add(pawn.thingIDNumber);
            }
            catch (Exception ex)
            {
                WarnModError(pawn, "wait checks", ex);
            }
        }
        return ids;
    }

    public int GetFireCount() => FireCount(Map);

    private static int FireCount(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Fire).Count;

    /// <summary>流血到失血致死不到這麼久才算急診；小擦傷算出來要十幾天，不該打斷等待或起急診任務。</summary>
    private const int LifeThreateningBleedTicks = GenDate.TicksPerDay;

    /// <summary>
    /// 急診的判定，排程器訊號與 wait_for_time 的提早結束共用：倒地，或流血到一天內會失血致死。
    /// 麻醉中的不算：手術時病人本來就會倒地流血，那是排好的醫療行為，不是意外。
    /// </summary>
    private static bool IsMedicalEmergency(Pawn pawn)
    {
        if (pawn.health?.hediffSet == null) return pawn.Downed;
        if (pawn.health.hediffSet.HasHediff(HediffDefOf.Anesthetic)) return false;
        return pawn.Downed || HealthUtility.TicksUntilDeathDueToBloodLoss(pawn) < LifeThreateningBleedTicks;
    }

    private static int CountHostiles(Map map)
    {
        int count = 0;
        foreach (IAttackTarget target in map.attackTargetsCache.TargetsHostileToColony)
        {
            if (target.Thing is not Pawn pawn) continue;
            // IsActiveThreatTo 會跑到模組 pawn 的 Lord／心智狀態；一個丟例外只跳過它，其餘照數。
            try
            {
                if (GenHostility.IsActiveThreatTo(target, Faction.OfPlayer, ignoreHives: false)) count++;
            }
            catch (Exception ex)
            {
                WarnModError(pawn, "threat status", ex);
            }
        }
        return count;
    }

    public ResourceSnapshot GetResources()
    {
        ResourceCounter counter = Map.resourceCounter;
        return new ResourceSnapshot
        {
            TotalHumanEdibleNutrition = counter.TotalHumanEdibleNutrition,
            Items = [.. counter.AllCountedAmounts
                .Where(pair => pair.Value > 0)
                .Select(pair => new ResourceInfo
                {
                    DefName = pair.Key.defName,
                    Label = pair.Key.label,
                    Count = pair.Value,
                    Category = pair.Key.FirstThingCategory?.label ?? pair.Key.category.ToString()
                })]
        };
    }

    // AlertsReadout 的活動清單在 1.6 為私有快取；只讀取遊戲已計算的結果，
    // 找不到欄位時安全地回傳空清單，避免版本差異中斷 agent。
    #pragma warning disable S3011 // RimWorld 私有欄位與方法存取為 Mod 運作必需
    private static readonly FieldInfo? ActiveAlertsField =
        typeof(AlertsReadout).GetField("activeAlerts", BindingFlags.Instance | BindingFlags.NonPublic);

    #pragma warning restore S3011

    private static IEnumerable<Alert> ActiveAlerts()
    {
        if (Find.Alerts == null || ActiveAlertsField?.GetValue(Find.Alerts) is not IEnumerable<Alert> alerts) return [];
        return [.. alerts.Where(a => a != null && a.Active)];
    }

    public IReadOnlyList<AlertInfo> GetAlerts()
    {
        return [.. ActiveAlerts().Select(a => new AlertInfo
        {
            Label = a.Label,
            Priority = a.Priority.ToString()
        })];
    }

    public IReadOnlyList<LetterInfo> GetRecentLetters()
    {
        return [.. Find.LetterStack.LettersListForReading
            .Where(l => l != null)
            .Take(20)
            .Select(l => new LetterInfo { Label = l.Label.ToString() })];
    }

    public IReadOnlyList<ImportantLetterInfo> GetImportantLetters()
    {
        return [.. Find.LetterStack.LettersListForReading
            .Where(IsImportantLetter)
            .Select(l => new ImportantLetterInfo { Id = l.ID, Label = l.Label.ToString() })];
    }

    private static bool IsImportantLetter(Letter? letter)
    {
        if (letter == null) return false;
        if (letter is ChoiceLetter choice && IsDecisionLetter(choice)) return true;
        LetterDef? def = letter.def;
        return def == LetterDefOf.ThreatBig
               || def == LetterDefOf.ThreatSmall
               || def == LetterDefOf.NegativeEvent
               || def == LetterDefOf.Death;
    }

    public PowerInfo GetPower()
    {
        // 只有導線的殘段沒有狀態可言；遺跡與其他派系的電網不是殖民地的問題。
        List<PowerNet> nets = [.. Map.powerNetManager.AllNetsListForReading
            .Where(n => n.powerComps.Any(IsPlayerOwned) || n.batteryComps.Any(IsPlayerOwned))];
        return new PowerInfo
        {
            NetworkCount = nets.Count,
            // PowerNet.CurrentEnergyGainRate 的單位是每 tick 的瓦日，不是瓦。
            NetWatts = nets.Sum(n => n.powerComps.Where(c => c.PowerOn).Sum(c => c.PowerOutput)),
            StoredEnergy = nets.Sum(n => n.CurrentStoredEnergy()),
            Networks = [.. nets.Select(DescribeNet)],
            Disconnected = [.. Map.listerBuildings.allBuildingsColonist
                .Select(b => b.GetComp<CompPowerTrader>())
                .Where(c => c != null && c.PowerNet == null && IsConsumer(c) && WantsPower(c))
                .Select(Placed)]
        };
    }

    private static PowerNetInfo DescribeNet(PowerNet net)
    {
        List<CompPowerTrader> consumers = [.. net.powerComps.Where(IsConsumer)];
        List<CompPowerTrader> wanting = [.. consumers.Where(WantsPower)];
        return new PowerNetInfo
        {
            ProducedWatts = net.powerComps.Where(c => c.PowerOn).Sum(c => Math.Max(0f, c.PowerOutput)),
            NeededWatts = wanting.Sum(c => Math.Max(0f, -c.PowerOutput)),
            StoredEnergy = net.CurrentStoredEnergy(),
            Generators = [.. net.powerComps.Where(c => c.Props.PowerConsumption < 0f).Select(Placed)],
            ConsumerCount = consumers.Count,
            Unpowered = [.. wanting.Where(c => !c.PowerOn).Select(Placed)]
        };
    }

    private static bool IsPlayerOwned(CompPower comp) => comp.parent.Faction == Faction.OfPlayer;

    private static bool IsConsumer(CompPowerTrader comp) => comp.Props.PowerConsumption > 0f;

    private static bool WantsPower(CompPowerTrader comp) => FlickUtility.WantsToBeOn(comp.parent) && !comp.parent.IsBrokenDown();

    private static PlacedBuilding Placed(CompPower comp) => new(comp.parent.Label, comp.parent.Position.x, comp.parent.Position.z);

    public IBuildingLossWatch WatchBuildingLosses() => new BuildingLossWatch(Find.CurrentMap);

    public IReadOnlyList<ThreatInfo> GetThreats()
    {
        Map map = Map;
        var threats = new List<ThreatInfo>();
        foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.Dead || !pawn.HostileTo(Faction.OfPlayer) || pawn.Fogged()) continue;
            string kind = ResolveThreatKind(pawn);
            threats.Add(new ThreatInfo
            {
                Id = pawn.thingIDNumber,
                Label = pawn.LabelShort,
                Kind = kind,
                Faction = pawn.Faction?.Name ?? string.Empty,
                X = pawn.Position.x,
                Z = pawn.Position.z,
                Downed = pawn.Downed
            });
        }
        foreach (Thing fire in map.listerThings.ThingsOfDef(ThingDefOf.Fire))
        {
            if (fire.Fogged()) continue;
            threats.Add(new ThreatInfo { Id = fire.thingIDNumber, Label = fire.Label, Kind = "Fire", X = fire.Position.x, Z = fire.Position.z });
        }
        return threats;
    }

    /// <summary>
    /// 依 RaceProps 分類，不以「不是類人就是動物」推定：機兵、Anomaly 實體與模組的機器人／異種族都不是動物。
    /// 不用 RaceProps.Animal（要求血肉之軀），模組的非血肉野獸也照動物報。
    /// </summary>
    private static string ResolveThreatKind(Pawn pawn)
    {
        RaceProperties race = pawn.RaceProps;
        if (race.IsMechanoid) return "Mechanoid";
        if (race.IsAnomalyEntity) return "Entity";
        if (race.ToolUser) return "HostilePawn";
        return pawn.InMentalState ? "Manhunter" : "HostileAnimal";
    }
}
