using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DevTools.Testing;
using RimAgent.Game;
using RimWorld;
using Verse;

namespace RimAgent.InGameTests;

internal sealed partial class MapWorldTests
{
    /// <summary>遠到接不上彼此電網的距離；用電設備會自動連到 6 格內的導線（PowerConnectionMaker.ConnectMaxDist）。</summary>
    private const float SeparateNetDistance = 15f;

    /// <summary>回歸：空接的發電機與缺電的設備被全部電網的加總蓋掉，而且 net watts 用的是每 tick 的瓦日，幾乎都是 0。</summary>
    [Test]
    public void PowerIsReportedPerNetworkInWatts()
    {
        const string name = nameof(PowerIsReportedPerNetworkInWatts);
        if (TestHelpers.SkipWithoutMap(name)) return;
        Map map = Find.CurrentMap;
        CellRect? solarSite = BenchmarkComponent.OpenSite(map, 5, 5);
        CellRect? lampSite = solarSite == null ? null : BenchmarkComponent.OpenSite(map, 2, 1, c => FarFrom(c, solarSite.Value));
        CellRect? looseSite = lampSite == null ? null : BenchmarkComponent.OpenSite(map, 1, 1, c => FarFrom(c, solarSite.Value) && FarFrom(c, lampSite.Value));
        if (looseSite == null)
        {
            TestHelpers.Skip(name, "no open sites");
            return;
        }

        var spawned = new List<Thing>();
        var failures = new List<string>();
        try
        {
            PowerInfo before = _world.GetPower();
            Thing solar = SpawnOwned("SolarGenerator", solarSite.Value.CenterCell, map, spawned);
            SpawnOwned("PowerConduit", lampSite.Value.Min, map, spawned);
            Thing lamp = SpawnOwned("StandingLamp", lampSite.Value.Max, map, spawned);
            Thing loose = SpawnOwned("StandingLamp", looseSite.Value.Min, map, spawned);
            map.powerNetManager.UpdatePowerNetsAndConnections_First();
            solar.TryGetComp<CompPowerTrader>().PowerOutput = 1700f;

            PowerInfo power = _world.GetPower();
            PowerNetInfo solarNet = power.Networks.FirstOrDefault(n => n.Generators.Any(g => IsAt(g, solar)));
            PowerNetInfo lampNet = power.Networks.FirstOrDefault(n => n.Unpowered.Any(u => IsAt(u, lamp)));
            if (solarNet == null) failures.Add("the isolated solar generator has no network of its own");
            else if (solarNet.ConsumerCount != 0 || System.Math.Abs(solarNet.ProducedWatts - 1700f) > 1f)
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"solar net: {solarNet.ConsumerCount} consumers, {solarNet.ProducedWatts} W, expected 0 and 1700"));
            if (lampNet == null) failures.Add("the unpowered lamp is not reported on its network");
            else if (lampNet.ConsumerCount != 1 || lampNet.NeededWatts <= 0f)
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"lamp net: {lampNet.ConsumerCount} consumers needing {lampNet.NeededWatts} W"));
            if (!power.Disconnected.Any(d => IsAt(d, loose))) failures.Add("the lamp without any wire nearby is not reported as disconnected");
            if (System.Math.Abs(power.NetWatts - before.NetWatts - 1700f) > 1f)
                failures.Add(string.Create(CultureInfo.InvariantCulture, $"net watts went from {before.NetWatts} to {power.NetWatts}, expected +1700"));
        }
        finally
        {
            DestroyAll(spawned);
        }
        TestHelpers.AssertNone(failures, name);
    }

    /// <summary>回歸：建築被砸毀沒有任何回報；拆除、移除與搬移不能誤報成損失。</summary>
    [Test]
    public void BuildingLossWatchReportsOnlyDestroyedPlayerBuildings()
    {
        const string name = nameof(BuildingLossWatchReportsOnlyDestroyedPlayerBuildings);
        if (TestHelpers.SkipWithoutMap(name)) return;
        Map map = Find.CurrentMap;
        CellRect? site = BenchmarkComponent.OpenSite(map, 7, 1);
        if (site == null)
        {
            TestHelpers.Skip(name, "no open site");
            return;
        }

        var spawned = new List<Thing>();
        var failures = new List<string>();
        try
        {
            Thing[] walls = [.. site.Value.Cells.Select(c => SpawnOwned("Wall", c, map, spawned))];
            walls[5].SetFaction(null);
            using IBuildingLossWatch watch = _world.WatchBuildingLosses();
            walls[0].TakeDamage(new DamageInfo(DamageDefOf.Bomb, 100000f));
            walls[1].Kill();
            walls[2].Destroy(DestroyMode.Deconstruct);
            walls[3].Destroy();
            walls[4].DeSpawn();
            walls[5].Kill();
            if (!walls[0].Destroyed) failures.Add("the damaged wall survived; the test setup is wrong");
            string lost = string.Join(' ', watch.Lost.Select(b => b.X).Order());
            string expected = string.Create(CultureInfo.InvariantCulture, $"{site.Value.minX} {site.Value.minX + 1}");
            if (lost != expected) failures.Add($"lost buildings at x = [{lost}], expected [{expected}]");
            watch.Dispose();
            walls[6].Kill();
            if (watch.Lost.Any(b => b.X == site.Value.maxX)) failures.Add("still recording after Dispose");
        }
        finally
        {
            DestroyAll(spawned);
        }
        TestHelpers.AssertNone(failures, name);
    }

    private static bool FarFrom(IntVec3 cell, CellRect rect) => cell.DistanceTo(rect.CenterCell) > SeparateNetDistance;

    private static bool IsAt(PlacedBuilding building, Thing thing) => building.X == thing.Position.x && building.Z == thing.Position.z;

    private static Thing SpawnOwned(string defName, IntVec3 cell, Map map, List<Thing> spawned)
    {
        ThingDef def = DefDatabase<ThingDef>.GetNamed(defName);
        Thing thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? ThingDefOf.Steel : null);
        thing.SetFactionDirect(Faction.OfPlayer);
        spawned.Add(GenSpawn.Spawn(thing, cell, map));
        return thing;
    }

    private static void DestroyAll(List<Thing> things)
    {
        foreach (Thing thing in things.Where(t => !t.Destroyed)) thing.Destroy();
    }
}
