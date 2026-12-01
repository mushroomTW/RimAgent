using System.Collections.Generic;

namespace RimAgent.Game;

/// <summary>百科與 Def 查詢所需的最小世界介面，供 <see cref="Tools.DefLookupTools"/> 使用。</summary>
public interface IDefLookupWorld
{
    IReadOnlyList<DefInfo> Buildables { get; }
    BuildingInfo? GetBuildingInfo(string buildableDefName);
    IReadOnlyList<DefInfo> GetLookupCatalog(string kind);
    DefLookupInfo? LookupDef(string kind, string defName);
}
