using System.Collections.Generic;

namespace RimAgent.Game;

/// <summary>戰鬥自動駕駛負責的一名殖民者，以及主模型劃定的防守範圍。</summary>
public sealed class CombatPost
{
    public int PawnId { get; set; }
    public int AnchorX { get; set; }
    public int AnchorZ { get; set; }
    public int Radius { get; set; }
}

public enum CombatOptionKind
{
    Hold,
    Move,
    FallBack,
    Engage
}

/// <summary>程式碼算好的合法動作；決策模型只在這些之中挑，不自己給座標。</summary>
public sealed class CombatOption
{
    public string Key { get; set; } = string.Empty;
    public CombatOptionKind Kind { get; set; }
    public int X { get; set; }
    public int Z { get; set; }
    public int TargetId { get; set; }
    public string TargetLabel { get; set; } = string.Empty;
    /// <summary>看得到這格的敵人平均被擋下的機率；沒有敵人看得到時為 1。</summary>
    public float Cover { get; set; }
    public int ExposedTo { get; set; }
    public int TargetsInRange { get; set; }
    public float NearestEnemy { get; set; }
    public float Travel { get; set; }
}

public sealed class Combatant
{
    public int PawnId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Downed { get; set; }
    public bool Drafted { get; set; }
    public float Health { get; set; }
    public bool Bleeding { get; set; }
    public bool CriticallyWounded { get; set; }
    public bool Melee { get; set; }
    public string Weapon { get; set; } = string.Empty;
    public float Range { get; set; }
    public int X { get; set; }
    public int Z { get; set; }
    /// <summary>目前是玩家強制的移動時的目的格；用來認出玩家親手接管。</summary>
    public int? ForcedX { get; set; }
    public int? ForcedZ { get; set; }
    public IReadOnlyList<CombatOption> Options { get; set; } = [];
}

public sealed class CombatSituation
{
    public IReadOnlyList<Combatant> Combatants { get; set; } = [];
    public IReadOnlyList<ThreatInfo> Enemies { get; set; } = [];
}
