using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimAgent.Game;

public interface IBuildingLossWatch : IDisposable
{
    IReadOnlyList<PlacedBuilding> Lost { get; }
}

/// <summary>
/// 掛在 Building.Destroy 而不用 map.events.BuildingDespawned：那個事件不帶 DestroyMode，分不出被毀、拆除與搬移。
/// 傷害、爆炸、屋頂坍塌都經 Thing.Kill 以 KillFinalize 銷毀；拆除是 Deconstruct，搬移只 DeSpawn（RimWorld 1.7 Verse/Thing.cs、Verse/Building.cs）。
/// </summary>
internal sealed class BuildingLossWatch : IBuildingLossWatch
{
    private static readonly List<BuildingLossWatch> Active = [];
    private static bool _patched;

    private readonly Map? _map;
    private readonly List<PlacedBuilding> _lost = [];

    public BuildingLossWatch(Map? map)
    {
        EnsurePatched();
        _map = map;
        Active.Add(this);
    }

    public IReadOnlyList<PlacedBuilding> Lost => _lost;

    public void Dispose() => Active.Remove(this);

    private static void EnsurePatched()
    {
        if (_patched) return;
        new Harmony("greenmushroom.rimagent.buildingloss").Patch(
            AccessTools.Method(typeof(Building), nameof(Building.Destroy)),
            prefix: new HarmonyMethod(typeof(BuildingLossWatch), nameof(DestroyPrefix)));
        _patched = true;
    }

    private static void DestroyPrefix(Building __instance, DestroyMode mode)
    {
        if (Active.Count == 0 || mode != DestroyMode.KillFinalize) return;
        if (!__instance.Spawned || __instance.Faction != Faction.OfPlayer) return;
        var lost = new PlacedBuilding(__instance.Label, __instance.Position.x, __instance.Position.z);
        foreach (BuildingLossWatch watch in Active)
        {
            if (watch._map == __instance.Map) watch._lost.Add(lost);
        }
    }
}
