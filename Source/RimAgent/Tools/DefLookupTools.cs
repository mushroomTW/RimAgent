using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Game;

namespace RimAgent.Tools;

/// <summary>遊戲百科工具：查詢物品、建築、地形、研究、健康狀態與啟用模組的完整資訊與規則。</summary>
public sealed class DefLookupTools
{
    private const int MaxAmbiguousShown = 4;
    private const int DefaultStatBudget = 30;
    private const int MaxDescriptionChars = 800;
    private const int MaxSemanticShown = 5;

    private static readonly Dictionary<string, string> PlaceWorkerRules = new(StringComparer.Ordinal)
    {
        ["PlaceWorker_NotUnderRoof"] = "must not be under a roof",
        ["Placeworker_OnlyUnderThickRoof"] = "must be under a thick rock roof",
        ["PlaceWorker_MustBeIndoors"] = "must be in an enclosed room, not open to the map edge",
        ["Placeworker_AttachedToWall"] = "must be attached to a wall (rotation points at the wall)",
        ["PlaceWorker_OnSteamGeyser"] = "must sit on a steam geyser"
    };

    private readonly IDefLookupWorld _world;
    private readonly DefSemanticIndex? _semantic;

    public DefLookupTools(IDefLookupWorld world, DefSemanticIndex? semantic = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _semantic = semantic;
    }

    [AgentTool("lookup_def", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Live game data for one known item, building, plant, animal, floor, research project, health condition, or workbench recipe or surgery, modded included, by name or defName. What things are, how they work, or which ones exist: wiki_search. Reports description and exact stats; how to get it (recipes, harvest, mining, animals, traders); what uses it; research status, prerequisites and unlocks; hediff stages and lethality; and when in-game, current colony stock, built/missing workbenches and material shortages. Buildables add size, rotation, cost, ground support, builder skill, placement rules, power and interaction cell: use it before planning a layout. kind=mod gives an active mod's metadata by name or packageId: Def counts and which game code it patches; for its content use wiki_search.")]
    public async Task<string> LookupDefAsync(
        [Description("Name or defName, e.g. \"component\", \"ship reactor\", \"Ship_Engine\", \"plague\", \"microelectronics\".")] string name,
        [Description("Optional: thing, terrain, research, hediff or recipe (workbench bills and surgeries) to narrow the search, or mod to look up a mod. Empty searches all but mod, recipes last.")] string kind = "",
        [Description("Optional: a stat group to show in full, named as listed under \"More stat groups\", or \"all\". Empty shows the main groups.")] string detail = "",
        CancellationToken cancellationToken = default)
    {
        string text = Lookup(name, kind, detail, out bool noMatch);
        if (!noMatch || _semantic == null) return text;
        return text + await SemanticHintAsync(name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只用名稱比對、不呼叫嵌入服務的版本。</summary>
    public string LookupDef(string name, string kind = "", string detail = "") => Lookup(name, kind, detail, out _);

    private string Lookup(string name, string kind, string detail, out bool noMatch)
    {
        noMatch = false;
        string wanted = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (wanted.Length > 0 && wanted is not (DefLookupKind.Mod or DefLookupKind.Recipe) && !DefLookupKind.All.Contains(wanted, StringComparer.Ordinal))
        {
            return ToolText.Error($"unknown kind \"{kind}\"; use {string.Join(", ", DefLookupKind.All)}, {DefLookupKind.Recipe}, {DefLookupKind.Mod} or leave it empty.");
        }

        // 各種類的目錄合併後一起比對，名稱層級（精確 → 前綴 → 包含）才是全域的；再以參考對回種類。
        var kindOf = new Dictionary<DefInfo, string>();
        List<DefInfo> candidates = CollectLookupCandidates(wanted, kindOf);
        Result<DefInfo> def = DefResolver.Resolve(name, candidates, wanted.Length > 0 ? wanted : "def", string.Empty, out IReadOnlyList<DefInfo> ambiguous, abbreviations: true);
        if (def.Success) return DescribeDef(def.Value, kindOf[def.Value], detail);
        if (wanted.Length == 0 && DefResolver.IsNoMatch(def))
        {
            Result<DefInfo> recipe = DefResolver.Resolve(name, _world.GetLookupCatalog(DefLookupKind.Recipe), DefLookupKind.Recipe, string.Empty, out IReadOnlyList<DefInfo> recipes, abbreviations: true);
            if (recipe.Success) return DescribeDef(recipe.Value, DefLookupKind.Recipe, detail);
            if (recipes.Count > 0) return DescribeAmbiguous(name, recipes, _ => DefLookupKind.Recipe, recipe.Error, detail);
        }
        noMatch = wanted != DefLookupKind.Mod && DefResolver.IsNoMatch(def);
        if (wanted.Length > 0 && noMatch) return def.Error + OtherKindHint(name, wanted);
        if (ambiguous.Count == 0) return def.Error;
        return DescribeAmbiguous(name, ambiguous, d => kindOf[d], def.Error, detail);
    }

    private string DescribeAmbiguous(string name, IReadOnlyList<DefInfo> matches, Func<DefInfo, string> kindOf, string error, string detail)
    {
        if (matches.Count > MaxAmbiguousShown) return error;
        return string.Create(CultureInfo.InvariantCulture, $"\"{name.Trim()}\" matches {matches.Count}; use the exact defName elsewhere.\n\n")
            + string.Join("\n\n", matches.Select(d => DescribeDef(d, kindOf(d), detail)));
    }

    private string DescribeDef(DefInfo def, string resolvedKind, string detail)
    {
        DefLookupInfo? info = _world.LookupDef(resolvedKind, def.DefName);
        if (info == null) return ToolText.Error($"no data for {def.DefName}.");

        var sb = new StringBuilder();
        sb.Append(info.Label).Append(" (").Append(info.DefName).Append("), ").AppendLine(resolvedKind);
        if (info.Description.Length > 0)
        {
            sb.AppendLine(info.Description.Length > MaxDescriptionChars ? info.Description[..MaxDescriptionChars] + "…" : info.Description);
        }
        AppendStats(sb, info.Stats, (detail ?? string.Empty).Trim());
        AppendLookupFacts(sb, info);
        if (IsPlaceableBuildable(resolvedKind, info))
        {
            BuildingInfo? building = _world.GetBuildingInfo(info.DefName);
            if (building != null) sb.AppendLine("Building:").AppendLine(FormatBuildingInfo(building));
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>語意備援只補候選、不直接選定：意思相近不代表就是玩家要的那個。</summary>
    private async Task<string> SemanticHintAsync(string name, CancellationToken cancellationToken)
    {
        List<(DefInfo Def, string Kind)> pool = [.. DefLookupKind.All.Append(DefLookupKind.Recipe)
            .SelectMany(k => _world.GetLookupCatalog(k).Select(d => (d, k)))];
        IReadOnlyList<int> nearest = await _semantic!.FindAsync(name, [.. pool.Select(p => $"{p.Def.DefName} {p.Def.Label}")], MaxSemanticShown, cancellationToken).ConfigureAwait(false);
        if (nearest.Count == 0) return string.Empty;
        return " Closest in meaning: " + string.Join(", ", nearest.Select(i => $"{pool[i].Def.DefName} ({pool[i].Def.Label}), {pool[i].Kind}")) + ". Look one up by its defName and kind.";
    }

    private string OtherKindHint(string name, string wanted)
    {
        var kindOf = new Dictionary<DefInfo, string>();
        // 配方分開比對：同名 hediff 的精確命中會把「安裝它的手術」擠出結果。
        List<DefInfo> found = [.. MatchesOutsideKind(name, string.Empty, wanted, kindOf), .. MatchesOutsideKind(name, DefLookupKind.Recipe, wanted, kindOf)];
        if (found.Count == 0) return string.Empty;
        return " Found under another kind: " + string.Join(", ", found.Select(d => $"{d.DefName} ({d.Label}), {kindOf[d]}")) + ". Look it up with that kind or leave kind empty.";
    }

    private IEnumerable<DefInfo> MatchesOutsideKind(string name, string catalog, string excludedKind, Dictionary<DefInfo, string> kindOf)
    {
        List<DefInfo> others = [.. CollectLookupCandidates(catalog, kindOf).Where(d => kindOf[d] != excludedKind)];
        Result<DefInfo> def = DefResolver.Resolve(name, others, "def", string.Empty, out IReadOnlyList<DefInfo> ambiguous, abbreviations: true);
        return def.Success ? [def.Value] : ambiguous.Take(MaxAmbiguousShown);
    }

    private List<DefInfo> CollectLookupCandidates(string wanted, Dictionary<DefInfo, string> kindOf)
    {
        var candidates = new List<DefInfo>();
        foreach (string k in wanted.Length > 0 ? [wanted] : DefLookupKind.All)
        {
            foreach (DefInfo d in _world.GetLookupCatalog(k))
            {
                kindOf[d] = k;
                candidates.Add(d);
            }
        }
        return candidates;
    }

    private static void AppendLookupFacts(StringBuilder sb, DefLookupInfo info)
    {
        if (info.Facts.Count > 0)
        {
            sb.AppendLine("Facts:");
            foreach (string fact in info.Facts) sb.Append("- ").AppendLine(fact);
        }
    }

    private bool IsPlaceableBuildable(string resolvedKind, DefLookupInfo info)
    {
        return string.Equals(resolvedKind, DefLookupKind.Thing, StringComparison.OrdinalIgnoreCase)
            || (string.Equals(resolvedKind, DefLookupKind.Terrain, StringComparison.OrdinalIgnoreCase)
                && _world.Buildables.Any(b => b.DefName == info.DefName));
    }

    private static void AppendStats(StringBuilder sb, IReadOnlyList<DefStatEntry> stats, string detail)
    {
        if (stats.Count == 0) return;
        // 以顯示名稱分組：原版的 Basics、BasicsImportant、BasicsNonPawn 等類別同名，分開列會重複出現好幾行。
        List<IGrouping<string, DefStatEntry>> groups = [.. stats.GroupBy(s => s.CategoryLabel, StringComparer.Ordinal)];
        var shown = SelectShownGroups(groups, detail, sb);

        if (shown.Count > 0)
        {
            sb.AppendLine("Stats:");
            foreach (IGrouping<string, DefStatEntry> g in shown)
            {
                sb.AppendLine(FormatStatGroup(g));
            }
        }
        AppendHiddenGroups(sb, groups, shown);
    }

    private static List<IGrouping<string, DefStatEntry>> SelectShownGroups(List<IGrouping<string, DefStatEntry>> groups, string detail, StringBuilder sb)
    {
        bool all = string.Equals(detail, "all", StringComparison.OrdinalIgnoreCase);
        var shown = new List<IGrouping<string, DefStatEntry>>();
        if (all)
        {
            shown.AddRange(groups);
        }
        else if (detail.Length > 0)
        {
            shown.AddRange(groups.Where(g => string.Equals(g.Key, detail, StringComparison.OrdinalIgnoreCase) ||
                                             g.Any(s => string.Equals(s.Category, detail, StringComparison.OrdinalIgnoreCase))));
            if (shown.Count == 0) sb.Append("No stat group \"").Append(detail).AppendLine("\".");
        }
        else
        {
            int used = 0;
            foreach (IGrouping<string, DefStatEntry> g in groups)
            {
                int n = g.Count();
                if (shown.Count > 0 && used + n > DefaultStatBudget) continue;
                shown.Add(g);
                used += n;
            }
        }
        return shown;
    }

    private static void AppendHiddenGroups(StringBuilder sb, List<IGrouping<string, DefStatEntry>> groups, List<IGrouping<string, DefStatEntry>> shown)
    {
        List<IGrouping<string, DefStatEntry>> hidden = [.. groups.Where(g => !shown.Contains(g))];
        if (hidden.Count > 0)
        {
            sb.Append("More stat groups (pass detail=<name> or \"all\"): ")
              .AppendJoin(", ", hidden.Select(g => $"{g.Key} ({g.Count()})")).AppendLine(".");
        }
    }

    private static string FormatStatGroup(IGrouping<string, DefStatEntry> g)
    {
        return $"[{g.Key}] " + string.Join("; ", g.Select(s => s.Value.Length > 0 ? $"{s.Label}: {s.Value}" : s.Label));
    }

    private static string FormatBuildingInfo(BuildingInfo b)
    {
        var sb = new StringBuilder();
        AppendSizeAndRotation(sb, b);
        AppendCost(sb, b);
        AppendGround(sb, b);
        AppendResearch(sb, b);
        AppendBuilderSkill(sb, b);
        AppendPlacement(sb, b);
        AppendShipPart(sb, b);
        AppendPower(sb, b);
        AppendInteractionCell(sb, b);
        return sb.ToString().TrimEnd('\r', '\n');
    }

    private static void AppendSizeAndRotation(StringBuilder sb, BuildingInfo b)
    {
        sb.Append("Size: ").Append(b.Width).Append('x').Append(b.Height).Append(" (x by z, facing north). ");
        sb.AppendLine(b.Width == b.Height
            ? "Rotation does not change the footprint."
            : string.Create(CultureInfo.InvariantCulture, $"Rotation 1 or 3 (east/west) makes it {b.Height}x{b.Width}."));
        if (b.Width > 1 || b.Height > 1) sb.AppendLine("place_blueprint x,z is the center cell; its reply lists the covered rectangle.");
    }

    private static void AppendCost(StringBuilder sb, BuildingInfo b)
    {
        var cost = new List<string>(b.Costs.Select(c => $"{c.Label} x{c.Count}"));
        if (b.StuffCount > 0) cost.Add(string.Create(CultureInfo.InvariantCulture, $"{b.StuffCount} of a material ({string.Join(", ", b.StuffCategories)})"));
        sb.Append("Cost: ").AppendLine(cost.Count == 0 ? "none" : string.Join(", ", cost));
    }

    private static void AppendGround(StringBuilder sb, BuildingInfo b)
    {
        if (b.TerrainAffordance.Length > 0)
        {
            sb.Append("Ground: needs ").Append(b.TerrainAffordance).Append(" support under every covered cell")
              .AppendLine(b.AffordanceFromStuff ? " (may depend on the material)." : ".");
        }
    }

    private static void AppendResearch(StringBuilder sb, BuildingInfo b)
    {
        if (b.Research.Count == 0) sb.AppendLine("Research: none.");
        else sb.Append("Research: ").AppendJoin(", ", b.Research.Select(r => r.Label + (r.Done ? " (done)" : " (NOT done)"))).AppendLine();
    }

    private static void AppendBuilderSkill(StringBuilder sb, BuildingInfo b)
    {
        if (b.ConstructionSkill > 0 || b.ArtisticSkill > 0)
        {
            var skills = new List<string>();
            if (b.ConstructionSkill > 0) skills.Add(string.Create(CultureInfo.InvariantCulture, $"construction {b.ConstructionSkill}"));
            if (b.ArtisticSkill > 0) skills.Add(string.Create(CultureInfo.InvariantCulture, $"artistic {b.ArtisticSkill}"));
            sb.Append("Builder skill: ").AppendJoin(", ", skills).AppendLine(".");
        }
    }

    private static void AppendPlacement(StringBuilder sb, BuildingInfo b)
    {
        if (b.PlaceWorkers.Count > 0)
        {
            sb.Append("Placement: ").AppendJoin("; ", b.PlaceWorkers.Select(w =>
                PlaceWorkerRules.TryGetValue(w, out string? rule) ? w + " -> " + rule : w)).AppendLine();
        }
    }

    private static void AppendShipPart(StringBuilder sb, BuildingInfo b)
    {
        if (b.ShipPart) sb.AppendLine("Ship part: counts toward the starship (must touch the others edge to edge; check_ship_layout verifies).");
    }

    private static void AppendPower(StringBuilder sb, BuildingInfo b)
    {
        if (b.PowerWatts > 0) sb.Append("Power: uses ").Append(ToolText.Num(b.PowerWatts)).AppendLine(" W.");
        else if (b.PowerWatts < 0) sb.Append("Power: produces ").Append(ToolText.Num(-b.PowerWatts)).AppendLine(" W.");
    }

    private static void AppendInteractionCell(StringBuilder sb, BuildingInfo b)
    {
        if (b.InteractionOffsets.Count > 0)
        {
            sb.Append("Interaction cell: offset ").AppendJoin(", ", b.InteractionOffsets.Select(o => ToolText.Cell(o.X, o.Z))).AppendLine(" from the center when facing north (turns with rotation); keep it free.");
        }
    }
}
