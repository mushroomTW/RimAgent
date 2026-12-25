using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

public sealed class ObserveTools
{
    private const int MaxResearchListed = 30;
    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;

    public ObserveTools(IGameWorld world, ConfirmationGate? gate = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
    }

    [AgentTool("get_colony_overview", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Colony summary: population, date and time, time speed, weather, outdoor temperature, wealth, hostiles on the map, colonists close to a mental break, power (net watts, stored battery energy, and each network when there are several or one has idle generators or unpowered devices) and the game's active alerts (food, rescue, bedroom, power and so on). Start here for any general question and on every routine inspection.")]
    public string GetColonyOverview()
    {
        return FormatOverview(_world);
    }

    /// <summary>殖民地概況的文字；wait_for_time 等完也回這一份，模型不必再查一次。</summary>
    internal static string FormatOverview(IGameWorld world)
    {
        ColonyOverview o = world.GetOverview();
        string speed = TimeTools.SpeedLabel(world.GetTimeSpeed().Current, world.TimeSpeeds);
        PowerInfo power = world.GetPower();
        IReadOnlyList<AlertInfo> alerts = world.GetAlerts();
        return string.Create(CultureInfo.InvariantCulture, $"Colony: {o.ColonyName} | Colonists: {o.ColonistCount} | Date: year {o.Year}, {o.Season} day {o.DayOfSeason}, {o.Hour:00}:00") +
               $" | Time speed: {speed} | Weather: {o.Weather} | Outdoor temp: {ToolText.Num(o.OutdoorTemperatureC)}°C | Wealth: {ToolText.Num(o.Wealth)}" +
               string.Create(CultureInfo.InvariantCulture, $" | Hostiles on map: {o.HostileCount} | Colonists near mental break: {o.ColonistsNearMentalBreak}\n") +
               string.Create(CultureInfo.InvariantCulture, $"Power: {power.NetworkCount} network(s), net watts {ToolText.Num(power.NetWatts)}, stored battery energy {ToolText.Num(power.StoredEnergy)}\n") +
               FormatNetworks(power) +
               (o.Factions.Count == 0 ? string.Empty : "Factions: " + string.Join("; ", o.Factions) + "\n") +
               "Alerts: " + (alerts.Count == 0 ? "none" : string.Join("; ", alerts.Select(a => "[" + a.Priority + "] " + a.Label)));
    }

    [AgentTool("list_colonists", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Lists every colonist: id, name, age, cell, health, mood, current activity, draft status, equipment and skills (* minor passion, ** major passion). Other tools take the id or name.")]
    public string ListColonists()
    {
        IReadOnlyList<ColonistInfo> colonists = _world.GetColonists();
        if (colonists.Count == 0) return "There are no colonists.";

        var sb = new StringBuilder();
        foreach (ColonistInfo c in colonists)
        {
            AppendColonistSummary(sb, c);
        }
        return sb.ToString().Trim();
    }

    private static void AppendColonistSummary(StringBuilder sb, ColonistInfo c)
    {
        sb.Append(ToolText.Colonist(c)).Append(" (").Append(c.FullName).Append("), age ").Append(c.Age)
          .Append(", at ").Append(ToolText.Cell(c.X, c.Z))
          .Append(", health ").Append(ToolText.Pct(c.HealthPercent));
        if (c.Downed) sb.Append(" DOWNED");
        if (!string.IsNullOrEmpty(c.RoyalStatus)) sb.Append(", ").Append(c.RoyalStatus);
        sb.Append(", mood ").Append(ToolText.Pct(c.MoodPercent))
          .Append(" (break below ").Append(ToolText.Pct(c.MinorBreakThreshold)).Append(')');
        if (c.InMentalState) sb.Append(", MENTAL STATE: ").Append(c.MentalStateLabel);
        sb.Append(", doing: ").Append(string.IsNullOrEmpty(c.CurrentActivity) ? "nothing" : c.CurrentActivity)
          .Append(", drafted: ").Append(c.Drafted ? "yes" : "no");
        if (!string.IsNullOrEmpty(c.Area)) sb.Append(", area: ").Append(c.Area);
        if (!string.IsNullOrEmpty(c.Equipment)) sb.Append(", equipped: ").Append(c.Equipment);
        sb.Append(ToolText.Unreadable(c)).AppendLine();
        sb.Append("  skills: ").AppendJoin(", ", c.Skills.Select(ToolText.Skill)).AppendLine();
    }

    private const int MaxHealthyNetsListed = 5;

    private static string FormatNetworks(PowerInfo power)
    {
        var sb = new StringBuilder();
        foreach (PowerNetInfo net in power.Networks.Where(HasProblem)) AppendNetwork(sb, net);
        List<PowerNetInfo> healthy = [.. power.Networks.Where(n => !HasProblem(n))];
        if (power.Networks.Count > 1)
        {
            foreach (PowerNetInfo net in healthy.Take(MaxHealthyNetsListed)) AppendNetwork(sb, net);
            if (healthy.Count > MaxHealthyNetsListed)
                sb.Append(CultureInfo.InvariantCulture, $"  +{healthy.Count - MaxHealthyNetsListed} more network(s) without problems\n");
        }
        if (power.Disconnected.Count > 0) sb.Append("  Not connected to any network: ").Append(ToolText.Buildings(power.Disconnected)).Append('\n');
        return sb.ToString();
    }

    private static bool HasProblem(PowerNetInfo net) => IsIdleGeneration(net) || net.Unpowered.Count > 0;

    private static bool IsIdleGeneration(PowerNetInfo net) => net.Generators.Count > 0 && net.ConsumerCount == 0;

    private static void AppendNetwork(StringBuilder sb, PowerNetInfo net)
    {
        sb.Append("  Network: makes ").Append(ToolText.Num(net.ProducedWatts)).Append(" W, needs ").Append(ToolText.Num(net.NeededWatts))
          .Append(" W, stored ").Append(ToolText.Num(net.StoredEnergy));
        if (IsIdleGeneration(net)) sb.Append("; NOTHING TO POWER, not wired to any device: ").Append(ToolText.Buildings(net.Generators));
        if (net.Unpowered.Count > 0)
            sb.Append(CultureInfo.InvariantCulture, $"; {net.Unpowered.Count} of {net.ConsumerCount} devices WITHOUT POWER: ").Append(ToolText.Buildings(net.Unpowered));
        sb.Append('\n');
    }

    [AgentTool("get_colonist_wellbeing", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Shows one colonist's needs, equipment and active mood thoughts. Reach for it when a colonist's mood, hunger, rest or recreation is low and you need the cause. Does not cover injuries or diseases; those are in get_health (medical tools).")]
    public string GetColonistWellbeing([Description("Colonist name, nickname or id.")] string colonist)
    {
        Result<ColonistInfo> pawn = TargetResolver.ResolveColonist(colonist, _world.GetColonists());
        if (!pawn.Success) return pawn.Error;
        ColonistInfo c = pawn.Value;
        string needs = c.Needs.Count == 0 ? "none available" : string.Join(", ", c.Needs.Select(n => n.Label + " " + ToolText.Pct(n.Percent)));
        string thoughts = c.Thoughts.Count == 0 ? "none reported" : string.Join("; ", c.Thoughts);
        return ToolText.Colonist(c) + " | needs: " + needs +
               " | equipment: " + (string.IsNullOrEmpty(c.Equipment) ? "none" : c.Equipment) +
               " | thoughts: " + thoughts + ToolText.Unreadable(c);
    }

    [AgentTool("get_resources", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Lists resources on the map grouped by category, plus total human-edible nutrition. Answers questions about food, materials, medicine and components. Only items lying in storage (stockpile zones, shelves) are counted, and not spoiled or fogged ones; loose items on the ground are not, find those with find_things kind=item.")]
    public string GetResources()
    {
        ResourceSnapshot snapshot = _world.GetResources();
        var sb = new StringBuilder();
        sb.Append("Total human-edible nutrition: ").Append(ToolText.Num(snapshot.TotalHumanEdibleNutrition))
          .Append(" (one colonist eats about 1.6 per day)").AppendLine();
        if (snapshot.Items.Count == 0)
        {
            sb.Append("Nothing is in storage yet: no stockpile or shelf holds any counted items. Loose items on the ground are not counted here; find them with find_things kind=item.");
            return sb.ToString();
        }

        foreach (IGrouping<string, ResourceInfo> group in snapshot.Items
                     .GroupBy(r => string.IsNullOrEmpty(r.Category) ? "Other" : r.Category, StringComparer.Ordinal)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(group.Key).Append(": ")
              .AppendJoin(", ", group.OrderByDescending(r => r.Count).Select(r => $"{r.Label} ({r.DefName}) x{r.Count}")).AppendLine();
        }
        return sb.ToString().Trim();
    }

    [AgentTool("list_recent_letters", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Lists the most recent in-game event letters. Explains what happened before the colony's state changed.")]
    public string ListRecentLetters()
    {
        IReadOnlyList<LetterInfo> letters = _world.GetRecentLetters();
        if (letters.Count == 0) return "No recent event letters.";
        return string.Join('\n', letters.Select(l => l.Label));
    }

    [AgentTool("list_threats", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Lists active threats on the map: hostile pawns, manhunting animals, predators and fires, each with id, faction and cell. order_attack takes these ids.")]
    public string ListThreats()
    {
        IReadOnlyList<ThreatInfo> threats = _world.GetThreats();
        if (threats.Count == 0) return "No threats on the map.";

        var sb = new StringBuilder();
        sb.Append(threats.Count).Append(" threat(s):").AppendLine();
        foreach (ThreatInfo t in threats)
        {
            sb.Append('[').Append(t.Id).Append("] ").Append(t.Label).Append(" (").Append(t.Kind);
            if (!string.IsNullOrEmpty(t.Faction)) sb.Append(", ").Append(t.Faction);
            sb.Append(") at ").Append(ToolText.Cell(t.X, t.Z));
            if (t.Downed) sb.Append(" downed");
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    [AgentTool("get_research_status", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Shows the current research project with its progress and the projects available to start now.")]
    public string GetResearchStatus()
    {
        ResearchInfo r = _world.GetResearch();
        var sb = new StringBuilder();
        if (r.Current == null)
        {
            sb.Append("Current research: none.").AppendLine();
        }
        else
        {
            sb.Append("Current research: ").Append(r.Current.Label).Append(" (").Append(r.Current.DefName).Append(") ")
              .Append(ToolText.Pct(r.Current.ProgressPercent)).Append(" of ").Append(ToolText.Num(r.Current.Cost)).AppendLine();
        }

        if (r.Available.Count == 0)
        {
            sb.Append("Available to start: none.");
        }
        else
        {
            sb.Append("Available to start (").Append(r.Available.Count).Append("): ")
              .AppendJoin(", ", r.Available.Take(MaxResearchListed).Select(p => $"{p.Label} ({p.DefName}, cost {ToolText.Num(p.Cost)})"));
            if (r.Available.Count > MaxResearchListed) sb.Append(", ...");
        }
        return sb.ToString().Trim();
    }

    [AgentTool("set_research", ToolCategory.Observe, ToolRisk.Safe)]
    [Description("Switches the active research project; progress on the previous project is kept. Reports the previous and new project.")]
    public string SetResearch(
        [Description("Research name or defName, e.g. \"Electricity\"; \"none\" stops research.")] string project)
    {
        string want = (project ?? string.Empty).Trim();
        if (want.Length == 0) return ToolText.Error("project is required; use \"none\" or \"stop\" to stop research.");
        ResearchInfo before = _world.GetResearch();
        string previous = before.Current == null ? "none" : $"{before.Current.Label} ({before.Current.DefName})";

        string defName = want;
        if (!IsStopWord(want))
        {
            Result<DefInfo> match = DefResolver.Resolve(want, _world.ResearchProjects, "research project");
            if (!match.Success) return (DefResolver.IsNoMatch(match) ? FinishedResearchError(want) : null) ?? match.Error;
            defName = match.Value.DefName;
        }

        string? blocked = ToolText.Blocked(_gate, $"would switch research {previous} -> {(IsStopWord(want) ? "none" : defName)}.");
        if (blocked != null) return blocked;

        CommandResult result = _world.SetResearch(defName);
        if (!result.Success) return ToolText.Error(result.Message);

        // 世界層已保證冪等（重選目前專案直接成功），這裡讀最新狀態回報。
        ResearchInfo after = _world.GetResearch();
        string current = after.Current == null ? "none" : $"{after.Current.Label} ({after.Current.DefName})";
        string suffix = string.IsNullOrEmpty(result.Message) ? string.Empty : " " + result.Message;
        return $"Research {previous} -> {current}.{suffix}";
    }

    /// <summary>未完成目錄對不到時，若是已研究完的專案就明講，免得模型以為名稱寫錯而一直換著猜。</summary>
    private string? FinishedResearchError(string want)
    {
        Result<DefInfo> finished = DefResolver.Resolve(want, _world.FinishedResearchProjects, "research project");
        if (!finished.Success) return null;
        return ToolText.Error($"research {finished.Value.Label} ({finished.Value.DefName}) is already finished. " +
            "Pick an unfinished project from get_research_status.");
    }

    [AgentTool("get_maps", ToolCategory.Observe, ToolRisk.Query, RequiresMap = false)]
    [Description("Lists every map in the save: id, name, tile, colonist count and which one is current. All other tools work on the current map; switch with set_current_map.")]
    public string GetMaps()
    {
        IReadOnlyList<MapInfo> maps = _world.GetMaps();
        if (maps.Count == 0) return "There are no maps.";

        var sb = new StringBuilder();
        foreach (MapInfo m in maps)
        {
            sb.Append('[').Append(m.Id).Append("] ").Append(m.Label)
              .Append(", tile ").Append(m.Tile)
              .Append(", colonists ").Append(m.ColonistCount);
            if (m.IsCurrent) sb.Append(" (current)");
            sb.AppendLine();
        }
        return sb.ToString().Trim();
    }

    [AgentTool("set_current_map", ToolCategory.Observe, ToolRisk.Safe, RequiresMap = false)]
    [Description("Makes another map the current one for later tool calls, like the player switching maps. Pawns and items stay where they are.")]
    public string SetCurrentMap(
        [Description("Map id from get_maps, or part of its name.")] string map)
    {
        Result<MapInfo> match = ResolveMap(map, _world.GetMaps());
        if (!match.Success) return match.Error;

        string? blocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would switch current map to [{match.Value.Id}] {match.Value.Label}."));
        if (blocked != null) return blocked;

        CommandResult result = _world.SetCurrentMap(match.Value.Id);
        if (!result.Success) return ToolText.Error(result.Message);
        return result.Message;
    }

    /// <summary>停下研發的關鍵字（大小寫不敏感）；世界層認得同樣的字。</summary>
    internal static bool IsStopWord(string input)
    {
        return string.Equals(input, "none", StringComparison.OrdinalIgnoreCase)
            || string.Equals(input, "stop", StringComparison.OrdinalIgnoreCase);
    }

    internal static Result<MapInfo> ResolveMap(string input, IReadOnlyList<MapInfo> maps)
    {
        string needle = (input ?? string.Empty).Trim();
        if (needle.Length == 0) return Result<MapInfo>.Fail("Error: map name is empty.");
        if (int.TryParse(needle, CultureInfo.InvariantCulture, out int id))
        {
            MapInfo? byId = maps.FirstOrDefault(m => m.Id == id);
            if (byId != null) return Result<MapInfo>.Ok(byId);
            return Result<MapInfo>.Fail(string.Create(CultureInfo.InvariantCulture, $"Error: no map has id {id}."));
        }
        MapInfo? exact = maps.FirstOrDefault(m => string.Equals(m.Label, needle, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return Result<MapInfo>.Ok(exact);
        List<MapInfo> contains = [.. maps.Where(m => m.Label.Contains(needle, StringComparison.OrdinalIgnoreCase))];
        if (contains.Count == 1) return Result<MapInfo>.Ok(contains[0]);
        if (contains.Count > 1)
        {
            return Result<MapInfo>.Fail($"Error: \"{needle}\" matches several maps: " +
                string.Join(", ", contains.Select(m => string.Create(CultureInfo.InvariantCulture, $"[{m.Id}] {m.Label}"))) + ". Use the map id.");
        }
        return Result<MapInfo>.Fail($"Error: no map matches \"{needle}\".");
    }

    [AgentTool("find_things", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Finds map objects by kind, optional name and optional rectangle. Returns id, defName, label, cell and existing marks; designate_area, place_blueprint and order_attack take these ids and cells. When there are more matches than the limit, results are ordered allowed (not forbidden) before forbidden, then nearest to the colonists first, and the reply says how many matched in total.")]
    public string FindThings(
        [Description("What to look for: any, mineable, plant, building, item or pawn.")] string kind,
        [Description("defName or part of the label to match, e.g. \"steel\" or \"tree\". Empty string matches everything.")] string name = "",
        [Description("Rectangle corner x; pass -1 for all four corners to search the whole map.")] int x1 = -1,
        [Description("Rectangle corner z.")] int z1 = -1,
        [Description("Opposite corner x.")] int x2 = -1,
        [Description("Opposite corner z.")] int z2 = -1,
        [Description("Maximum results, 1-200; 0 means 20.")] int limit = 0)
    {
        if (!TryParseKind(kind, out ThingKind parsedKind))
        {
            return ToolText.Error($"unknown kind \"{kind}\". Use any, mineable, plant, building, item or pawn. Terrain is not an object: inspect_area lists it.");
        }

        var query = new ThingQuery
        {
            Kind = parsedKind,
            LabelContains = name ?? string.Empty,
            Limit = Math.Clamp(limit <= 0 ? 20 : limit, 1, 200)
        };

        Result<CellRectSpec?> area = TryResolveSearchArea(x1, z1, x2, z2);
        if (!area.Success) return area.Error;
        query.Area = area.Value;

        ThingSearchResult things = _world.FindThings(query);
        if (things.Count == 0)
        {
            string where = query.Area.HasValue ? $" in {query.Area.Value}" : " on the map";
            string what = string.IsNullOrEmpty(query.LabelContains) ? kind : $"{kind} matching \"{query.LabelContains}\"";
            return $"No {what} found{where}." + " Terrain is not an object: inspect_area lists it.";
        }

        var sb = new StringBuilder();
        if (things.TotalMatches > things.Count)
        {
            sb.Append("Found ").Append(things.TotalMatches).Append(", showing the ").Append(things.Count)
              .Append(" nearest the colonists (allowed first, then forbidden). Narrow the name or rectangle to see the rest:").AppendLine();
        }
        else
        {
            sb.Append("Found ").Append(things.Count).Append(':').AppendLine();
        }
        foreach (ThingInfo t in things) sb.Append(ToolText.Thing(t)).AppendLine();
        return sb.ToString().Trim();
    }

    internal static bool TryParseKind(string kind, out ThingKind parsed)
    {
        return Enum.TryParse((kind ?? string.Empty).Trim(), ignoreCase: true, out parsed) && Enum.IsDefined<ThingKind>(parsed);
    }

    private Result<CellRectSpec?> TryResolveSearchArea(int x1, int z1, int x2, int z2)
    {
        if (x1 == -1 && z1 == -1 && x2 == -1 && z2 == -1) return Result<CellRectSpec?>.Ok(value: null);
        if (x1 < 0 || z1 < 0 || x2 < 0 || z2 < 0)
            return Result<CellRectSpec?>.Fail(ToolText.Error("provide all four non-negative coordinates (x1, z1, x2, z2) or omit all of them."));
        Result<CellRectSpec> rect = TargetResolver.ResolveRect(x1, z1, x2, z2, _world.GetMapBounds());
        return rect.Success ? Result<CellRectSpec?>.Ok(rect.Value) : Result<CellRectSpec?>.Fail(rect.Error);
    }

    /// <summary>inspect_area 一次最多看的格數（50x50）；再大就是在掃全圖，該改用 find_things。</summary>
    internal const int MaxInspectedCells = 2500;

    /// <summary>矩形上限的錯誤說明：角落含頭尾，51 格寬就超過了，要明講並給可直接照抄的例子。</summary>
    internal const string RectLimitHint = "at most 50 cells per side; corners are inclusive, so (0,0)-(49,49) is the largest square";

    private const int MaxSide = 50;

    /// <summary>
    /// 純看的工具遇到超額矩形時，從西南角裁成每邊最多 <see cref="MaxSide"/> 格並附註，
    /// 不直接報錯：模型最常犯的是角落含頭尾的差一格（51x51），整次失敗只會浪費一輪。
    /// </summary>
    internal static CellRectSpec CropOversized(CellRectSpec rect, int maxCells, out string? note)
    {
        note = null;
        if (rect.CellCount <= maxCells) return rect;
        var cropped = new CellRectSpec(
            rect.MinX,
            rect.MinZ,
            Math.Min(rect.MaxX, rect.MinX + MaxSide - 1),
            Math.Min(rect.MaxZ, rect.MinZ + MaxSide - 1));
        note = string.Create(CultureInfo.InvariantCulture, $"Note: {rect} has {rect.CellCount} cells, over the {maxCells}-cell limit ({RectLimitHint}); showing {cropped} only. Request the rest separately.");
        return cropped;
    }

    private const int MaxObstaclesListed = 10;
    private const int MinRun = 3;
    private const float FertileThreshold = 0.7f;

    /// <summary>相連成直線的相同建築或礦石併成一段、不帶 id，牆圈才列得完；有標記、被禁止或佔多格的照樣逐個列。最多列 <see cref="MaxObstaclesListed"/> 筆。</summary>
    private static List<(string Text, int Count)> MergeRuns(List<ThingInfo> things)
    {
        var left = new Dictionary<(string Label, string DefName, bool PlayerOwned, int X, int Z), ThingInfo>();
        foreach (ThingInfo t in things.Where(IsMergeable)) left[RunKey(t, dx: 0, dz: 0)] = t;
        var merged = new HashSet<ThingInfo>();
        var entries = new List<(string Text, int Count)>();
        foreach (ThingInfo t in things.OrderBy(t => t.Z).ThenBy(t => t.X))
        {
            if (merged.Contains(t)) continue;
            if (entries.Count == MaxObstaclesListed) break;
            entries.Add(ConsumeRunOrSingle(t, left, merged));
        }
        return entries;
    }

    private static bool IsMergeable(ThingInfo t) =>
        t.Kind is ThingKind.Building or ThingKind.Mineable && !t.MultiCell && !t.Forbidden && t.Designations.Count == 0;

    private static (string Text, int Count) ConsumeRunOrSingle(
        ThingInfo t,
        Dictionary<(string Label, string DefName, bool PlayerOwned, int X, int Z), ThingInfo> left,
        HashSet<ThingInfo> merged)
    {
        List<ThingInfo> across = CollectRun(t, dx: 1, dz: 0, left);
        List<ThingInfo> up = CollectRun(t, dx: 0, dz: 1, left);
        List<ThingInfo> run = across.Count >= up.Count ? across : up;
        if (run.Count < MinRun || run[0] != t)
        {
            if (run.Count > 0 && run[0] == t) left.Remove(RunKey(t, dx: 0, dz: 0));
            return (ToolText.Thing(t), 1);
        }
        foreach (ThingInfo member in run) left.Remove(RunKey(member, dx: 0, dz: 0));
        merged.UnionWith(run);
        return (FormatMergedRun(t, run), run.Count);
    }

    private static List<ThingInfo> CollectRun(
        ThingInfo start,
        int dx,
        int dz,
        Dictionary<(string Label, string DefName, bool PlayerOwned, int X, int Z), ThingInfo> left)
    {
        var run = new List<ThingInfo>();
        while (left.TryGetValue(RunKey(start, dx * run.Count, dz * run.Count), out ThingInfo? next)) run.Add(next);
        return run;
    }

    private static (string Label, string DefName, bool PlayerOwned, int X, int Z) RunKey(ThingInfo t, int dx, int dz) =>
        (t.Label, t.DefName, t.PlayerOwned, t.X + dx, t.Z + dz);

    private static string FormatMergedRun(ThingInfo start, List<ThingInfo> run)
    {
        ThingInfo end = run[^1];
        string owner = string.Empty;
        if (start.Kind == ThingKind.Building) owner = start.PlayerOwned ? " player-owned" : " not player-owned";
        return string.Create(CultureInfo.InvariantCulture, $"{start.Label} ({start.DefName}) x{run.Count} at {ToolText.Cell(start.X, start.Z)}-{ToolText.Cell(end.X, end.Z)}{owner}");
    }

    private string DescribeCell(int x, int z)
    {
        string? outside = TargetResolver.CheckCell(x, z, _world.GetMapBounds());
        if (outside != null) return outside;

        CellInfo? c = _world.GetCell(x, z);
        if (c == null) return ToolText.Error(string.Create(CultureInfo.InvariantCulture, $"cell ({x},{z}) is unavailable."));
        var sb = new StringBuilder();
        sb.Append("Cell ").Append(ToolText.Cell(c.X, c.Z)).Append(": ").Append(c.Terrain).Append(" (").Append(c.TerrainDefName).Append(')')
          .Append(", fertility ").Append(ToolText.Pct(c.Fertility))
          .Append(", roof: ").Append(string.IsNullOrEmpty(c.Roof) ? "none" : c.Roof)
          .Append(c.Walkable ? ", walkable" : ", NOT walkable")
          .Append(", ground holds ").Append(SupportText(c.Support));
        if (c.Fogged) sb.Append(", unexplored (fogged)");
        sb.AppendLine();
        sb.Append("Zone: ").Append(c.Zone == null ? "none" : string.Create(CultureInfo.InvariantCulture, $"[{c.Zone.Id}] {c.Zone.Label} ({c.Zone.Kind}, {c.Zone.CellCount} cells)")).AppendLine();
        sb.Append("Room: ").Append(c.Room == null ? "none (cell is filled by a wall or rock)" : Room(c.Room)).AppendLine();
        sb.Append("Objects on cell: ");
        if (c.Things.Count == 0) sb.Append("none");
        else sb.AppendJoin("; ", c.Things.Select(ToolText.Thing));
        return sb.ToString().Trim();
    }

    private static string Room(RoomInfo r)
    {
        return string.Create(CultureInfo.InvariantCulture, $"#{r.Id} {r.Role}, {r.CellCount} cells, extents {r.Extents}, {ToolText.Num(r.TemperatureC)}°C, ") +
               (r.Outdoors ? "outdoors" : "indoors");
    }

    /// <summary>散布整塊區域的外框沒有用處，只列得出位置的；少了位置，模型會一小塊一小塊反覆查。</summary>
    private static string PatchText(List<CellInfo> all, int total)
    {
        List<CellInfo> patch = [.. all.Where(c => !c.Fogged)];
        if (patch.Count == 0) return string.Empty;
        var box = new CellRectSpec(patch.Min(c => c.X), patch.Min(c => c.Z), patch.Max(c => c.X), patch.Max(c => c.Z));
        if (box.CellCount == all.Count) return " filling " + box;
        return box.CellCount * 2 <= total ? " within " + box : string.Empty;
    }

    [AgentTool("inspect_area", ToolCategory.Observe, ToolRisk.Query)]
    [Description("Inspects map cells before placing blueprints or a zone. One cell (both corners equal): terrain, fertility, roof, walkability, ground support (heavy/medium/light), zone, the room around it (id, role, size, extents, temperature, indoors) and the objects on it. A rectangle (corners inclusive, up to 50x50; larger is cropped to its south-west 50x50): terrain patches, fertile, roofed and unwalkable cell counts, cells by ground support (ship parts and most large buildings need heavy), obstacles (3+ identical one-cell buildings or rocks in a line merge into one range without ids), the largest rectangle free to build on with the heaviest buildings it holds, the largest one for heavy buildings (plants and items inside are fine; picks a site in one call), and overlapping zones and rooms.")]
    public string InspectArea(
        [Description("Rectangle corner x.")] int x1,
        [Description("Rectangle corner z.")] int z1,
        [Description("Opposite corner x.")] int x2,
        [Description("Opposite corner z.")] int z2)
    {
        if (x1 == x2 && z1 == z2) return DescribeCell(x1, z1);
        Result<CellRectSpec> rect = TargetResolver.ResolveRect(x1, z1, x2, z2, _world.GetMapBounds());
        if (!rect.Success) return rect.Error;
        CellRectSpec area = CropOversized(rect.Value, MaxInspectedCells, out string? cropNote);

        IReadOnlyList<CellInfo> cells = _world.GetCells(area);
        var sb = new StringBuilder();
        if (cropNote != null) sb.Append(cropNote).AppendLine();
        AppendAreaSummary(sb, area, cells);
        AppendAreaObstacles(sb, cells);
        AppendLargestBuildable(sb, area, cells);

        sb.Append("Zones: ");
        List<IGrouping<int, ZoneInfo>> zones = [.. cells.Select(c => c.Zone).OfType<ZoneInfo>().GroupBy(z => z.Id)];
        sb.Append(zones.Count == 0
            ? "none"
            : string.Join("; ", zones.Select(g => string.Create(CultureInfo.InvariantCulture, $"[{g.Key}] {g.First().Label} ({g.First().Kind}, {g.Count()} cells inside)"))));
        sb.AppendLine();

        sb.Append("Rooms: ");
        List<IGrouping<int, RoomInfo>> rooms = [.. cells.Select(c => c.Room).OfType<RoomInfo>().GroupBy(r => r.Id)];
        sb.Append(rooms.Count == 0
            ? "none"
            : string.Join("; ", rooms.Select(g => Room(g.First()) + $" ({g.Count()} cells inside)")));
        return sb.ToString().Trim();
    }

    private static void AppendAreaSummary(StringBuilder sb, CellRectSpec area, IReadOnlyList<CellInfo> cells)
    {
        sb.Append("Area ").Append(area).Append(": ").Append(cells.Count).Append(" cells");
        sb.Append(" | terrain: ").AppendJoin(", ", cells
            .GroupBy(c => c.Terrain, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .Select((g, i) => $"{g.Key} {g.Count()}" + (i == 0 ? string.Empty : PatchText([.. g], cells.Count))));
        sb.Append(" | fertile (>=").Append(ToolText.Pct(FertileThreshold)).Append("): ").Append(cells.Count(c => c.Fertility >= FertileThreshold));
        int roofed = cells.Count(c => !string.IsNullOrEmpty(c.Roof));
        sb.Append(" | roofed: ").Append(roofed);
        int mountain = cells.Count(c => c.Roof == "overhead mountain");
        if (mountain > 0) sb.Append(" (overhead mountain ").Append(mountain).Append(')');
        sb.Append(" | not walkable: ").Append(cells.Count(c => !c.Walkable));
        sb.Append(" | ground holds heavy: ").Append(cells.Count(c => c.Support == GroundSupport.Heavy))
          .Append(", medium at most: ").Append(cells.Count(c => c.Support == GroundSupport.Medium))
          .Append(", light at most: ").Append(cells.Count(c => c.Support == GroundSupport.Light))
          .Append(", nothing: ").Append(cells.Count(c => c.Support == GroundSupport.None && !c.Fogged));
        int fogged = cells.Count(c => c.Fogged);
        if (fogged > 0) sb.Append(" | unexplored: ").Append(fogged);
        sb.AppendLine();
    }

    private static void AppendAreaObstacles(StringBuilder sb, IReadOnlyList<CellInfo> cells)
    {
        // 擋路的東西：建築、岩石、植物、物品；殖民者與動物會走開，不算障礙。
        List<ThingInfo> obstacles = [.. cells.SelectMany(c => c.Things)
            .Where(t => t.Kind != ThingKind.Pawn)
            .GroupBy(t => t.Id).Select(g => g.First())];
        sb.Append("Obstacles: ");
        if (obstacles.Count == 0)
        {
            sb.Append("none");
        }
        else
        {
            List<(string Text, int Count)> entries = MergeRuns(obstacles);
            sb.Append(obstacles.Count).Append(" — ")
              .AppendJoin("; ", entries.Select(e => e.Text));
            int listed = entries.Sum(e => e.Count);
            if (obstacles.Count > listed) sb.Append("; and ").Append(obstacles.Count - listed).Append(" more");
        }
        sb.AppendLine();
    }

    private static void AppendLargestBuildable(StringBuilder sb, CellRectSpec area, IReadOnlyList<CellInfo> cells)
    {
        sb.Append("Largest buildable rectangle: ");
        if (LargestBuildable(area, cells, GroundSupport.Light) is CellRectSpec site)
        {
            GroundSupport weakest = cells.Where(c => c.X >= site.MinX && c.X <= site.MaxX && c.Z >= site.MinZ && c.Z <= site.MaxZ).Min(c => c.Support);
            sb.Append(SiteText(site)).Append(" (east-west x north-south), holds ").Append(SupportText(weakest));
            if (weakest != GroundSupport.Heavy)
                sb.Append("; for heavy buildings: ").Append(LargestBuildable(area, cells, GroundSupport.Heavy) is CellRectSpec heavy ? SiteText(heavy) : "none");
        }
        else
        {
            sb.Append("none");
        }
        sb.AppendLine();
    }

    internal static string SiteText(CellRectSpec site) =>
        string.Create(CultureInfo.InvariantCulture, $"{site}, {site.MaxX - site.MinX + 1}x{site.MaxZ - site.MinZ + 1}");

    internal static CellRectSpec? LargestBuildable(CellRectSpec area, IReadOnlyList<CellInfo> cells, GroundSupport support, int width = 1, int height = 1)
    {
        HashSet<(int X, int Z)> free = [.. cells
            .Where(c => !c.Fogged && !c.NoBuildEdge && c.Support >= support && !c.Things.Any(t => t.Kind is ThingKind.Building or ThingKind.Mineable))
            .Select(c => (c.X, c.Z))];
        CellRectSpec? best = null;
        var heights = new int[area.MaxX - area.MinX + 1];
        for (int z = area.MinZ; z <= area.MaxZ; z++)
        {
            for (int i = 0; i < heights.Length; i++) heights[i] = free.Contains((area.MinX + i, z)) ? heights[i] + 1 : 0;
            best = BestRectangleInRow(heights, area.MinX, z, width, height, best);
        }
        return best;
    }

    private static CellRectSpec? BestRectangleInRow(int[] heights, int minX, int z, int width, int height, CellRectSpec? best)
    {
        for (int left = 0; left < heights.Length; left++)
        {
            int tall = heights[left];
            for (int right = left; right < heights.Length && (tall = Math.Min(tall, heights[right])) > 0; right++)
            {
                int wide = right - left + 1;
                if (FitsDimensions(wide, tall, width, height) && IsBetterSite(best, wide * tall))
                    best = new CellRectSpec(minX + left, z - tall + 1, minX + right, z);
            }
        }
        return best;
    }

    private static bool FitsDimensions(int wide, int tall, int width, int height) =>
        (wide >= width && tall >= height) || (wide >= height && tall >= width);

    private static bool IsBetterSite(CellRectSpec? best, int area) =>
        best is not CellRectSpec b || area > b.CellCount;

    private static string SupportText(GroundSupport support) => support switch
    {
        GroundSupport.Heavy => "heavy buildings",
        GroundSupport.Medium => "medium buildings at most",
        GroundSupport.Light => "light buildings only",
        _ => "no buildings"
    };

    [AgentTool("take_screenshot", ToolCategory.Observe, ToolRisk.Safe)]
    [Description("Saves a screenshot and returns its path; if your model accepts images you see it right after this result. No rectangle: the player's screen as is, windows included. With a rectangle: a top-down render of that part of the current map without moving the camera (north up, yellow coordinate lines, x labels along the top and bottom, z on the left and right, fog black). A cell read off the image is often 1-2 cells off, so confirm exact cells with a text tool before placing. The whole map fits one image (layout, terrain); zoom to about 50x50 cells to see walls, doors and furniture, and to 20x20 or less to read coordinates. Corners are clamped, so 0,0,999,999 is the whole map.")]
    public string TakeScreenshot(
        [Description("File name without directory or .png; empty uses a timestamped name.")] string? name = null,
        [Description("Rectangle corner x; leave all four corners at -1 to capture the player's screen instead.")] int x1 = -1,
        [Description("Rectangle corner z.")] int z1 = -1,
        [Description("Opposite corner x.")] int x2 = -1,
        [Description("Opposite corner z.")] int z2 = -1)
    {
        int given = (x1 != -1 ? 1 : 0) + (z1 != -1 ? 1 : 0) + (x2 != -1 ? 1 : 0) + (z2 != -1 ? 1 : 0);
        if (given is > 0 and < 4)
        {
            return ToolText.Error("give all four corners x1, z1, x2, z2 for a map area, or leave all four at -1 for the player's screen.");
        }
        bool area = given == 4;
        CellRectSpec rect = default;
        if (area)
        {
            Result<CellRectSpec> clamped = TargetResolver.ClampRect(x1, z1, x2, z2, _world.GetMapBounds());
            if (!clamped.Success) return clamped.Error;
            rect = clamped.Value;
        }

        string safeName = ResolveScreenshotName(name);
        string? blocked = ToolText.Blocked(_gate, $"would take screenshot to disk as \"{safeName}.png\".");
        if (blocked != null) return blocked;

        ScreenshotInfo info = area ? _world.RenderMapArea(rect, safeName) : _world.TakeScreenshot(safeName);
        return FormatScreenshotResult(info);
    }

    private static string FormatScreenshotResult(ScreenshotInfo info)
    {
        if (!info.Success)
        {
            return ToolText.Error(string.IsNullOrEmpty(info.Error) ? "failed to take screenshot." : info.Error);
        }
        string saved = string.Create(CultureInfo.InvariantCulture, $"Screenshot saved: {info.FilePath} ({info.Width}x{info.Height})");
        MapShotLayout? layout = info.Layout;
        if (layout == null) return saved;

        string view = string.Create(CultureInfo.InvariantCulture, $"Map view of {layout.Rect}, north up, {layout.PixelsPerCell} px per cell. Terrain colors blend about a third of a cell across their edges. ");
        if (layout.LabelStep == 1)
        {
            return saved + Environment.NewLine + view
                + string.Create(CultureInfo.InvariantCulture, $"Every cell is boxed by yellow lines, stronger every {layout.GridStep}; the number above and below a column is its x and the number left and right of a row is its z.");
        }

        return saved + Environment.NewLine + view
            + string.Create(CultureInfo.InvariantCulture, $"Yellow lines run through the middle of every column whose x is a multiple of {layout.GridStep} ")
            + string.Create(CultureInfo.InvariantCulture, $"and every row whose z is a multiple of {layout.GridStep}; the number at both ends of a line is that x (top and bottom) or z (left and right).");
    }

    internal static string ResolveScreenshotName(string? input)
    {
        string name = (input ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
        {
            return "RimAgent_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        }

        int lastSep = name.LastIndexOfAny(['/', '\\']);
        if (lastSep >= 0)
        {
            name = name.Substring(lastSep + 1);
        }

        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring(0, name.Length - 4);
        }

        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
        {
            name = name.Replace(c, '_');
        }

        name = name.Trim();
        return name.Replace("_", string.Empty, StringComparison.Ordinal).Length == 0 || name is "." or ".." || IsReservedDeviceName(name)
            ? "RimAgent_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
            : name;
    }

    /// <summary>Windows 保留的裝置名稱（CON、PRN、AUX、NUL、COM1-9、LPT1-9），不分大小寫，有無副檔名都算。</summary>
    private static bool IsReservedDeviceName(string name)
    {
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        string stem = (dot >= 0 ? name.Substring(0, dot) : name).TrimEnd();
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is >= '1' and <= '9';
    }
}
