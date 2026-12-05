using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

public sealed class ZoneTools
{
    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;

    public ZoneTools(IGameWorld world, ConfirmationGate? gate = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
    }

    [AgentTool("list_zones", ToolCategory.Zone, ToolRisk.Query)]
    [Description("Lists stockpile zones, growing zones and assignable allowed areas. Check it before delete_zone, set_zone_filter or set_allowed_area.")]
    public string ListZones()
    {
        List<ZoneInfo> zones = [.. _world.GetZones()];
        IReadOnlyList<AllowedAreaInfo> areas = _world.AllowedAreas;
        if (zones.Count == 0 && areas.Count == 0) return "There are no zones on the map.";

        var sb = new StringBuilder();
        if (zones.Count == 0)
        {
            sb.AppendLine("There are no stockpile or growing zones on the map.");
        }
        else
        {
            sb.Append(zones.Count == 1 ? "1 zone:" : zones.Count.ToString(CultureInfo.InvariantCulture) + " zones:").AppendLine();
            foreach (ZoneInfo z in zones)
            {
                sb.Append('[').Append(z.Id).Append("] ").Append(z.Label);
                sb.Append(" (").Append(z.Kind).Append(", ").Append(z.CellCount).Append(z.CellCount == 1 ? " cell)" : " cells)").AppendLine();
            }
        }
        if (areas.Count > 0)
        {
            sb.Append("Allowed areas: ").AppendJoin(", ", areas.Select(FormatAllowedArea)).Append('.');
        }
        return sb.ToString().Trim();
    }

    private static string FormatAllowedArea(AllowedAreaInfo area)
    {
        if (area.CellCount <= 0) return $"{area.Label} (0 cells)";
        string unit = area.CellCount == 1 ? "cell" : "cells";
        return string.Create(CultureInfo.InvariantCulture, $"{area.Label} ({area.CellCount} {unit}, {area.Extents})");
    }

    [AgentTool("add_zone", ToolCategory.Zone, ToolRisk.Safe)]
    [Description("Creates a stockpile or growing zone, or creates/expands an allowed_area over a rectangle. Like dragging in the game, cells that cannot hold a stockpile/growing zone are skipped and reported; for allowed_area, pass name (existing name expands it).")]
    public string AddZone(
        [Description("Zone kind: \"stockpile\", \"growing\" or \"allowed_area\".")] string kind,
        [Description("Rectangle corner x.")] int x1,
        [Description("Rectangle corner z.")] int z1,
        [Description("Opposite corner x.")] int x2,
        [Description("Opposite corner z.")] int z2,
        [Description("Plant to grow (growing zones only), e.g. \"rice\" or \"Plant_Rice\".")] string plant = "",
        [Description("Allowed area name (allowed_area only), e.g. \"SafeIndoors\"; expands if it already exists.")] string name = "")
    {
        string? canonical = CanonicalKind(kind);
        if (canonical == null) return ToolText.Error($"unknown zone kind \"{kind}\". Use stockpile, growing or allowed_area.");
        if (!string.IsNullOrWhiteSpace(plant) && canonical != "Growing")
        {
            return ToolText.Error("only growing zones take a plant.");
        }

        Result<CellRectSpec> rect = TargetResolver.ResolveRect(x1, z1, x2, z2, _world.GetMapBounds());
        if (!rect.Success) return rect.Error;

        if (canonical == "AllowedArea") return AddAllowedArea(name, rect.Value);
        return AddStockpileOrGrowing(canonical, plant, rect.Value);
    }

    private string AddAllowedArea(string name, CellRectSpec rect)
    {
        string areaLabel = (name ?? string.Empty).Trim();
        string labelNote = areaLabel.Length > 0 ? $" \"{areaLabel}\"" : string.Empty;
        string? blockedArea = ToolText.Blocked(_gate, $"would create or expand allowed area{labelNote} over {rect}.");
        if (blockedArea != null) return blockedArea;
        CommandResult areaResult = _world.AddAllowedArea(areaLabel, rect);
        return areaResult.Success ? areaResult.Message : ToolText.Error(areaResult.Message);
    }

    private string AddStockpileOrGrowing(string canonical, string plant, CellRectSpec rect)
    {
        string plantDef = string.Empty;
        if (!string.IsNullOrWhiteSpace(plant))
        {
            Result<DefInfo> match = DefResolver.Resolve(plant, _world.GrowablePlants, "growable plant", defPrefix: "Plant_");
            if (!match.Success) return match.Error;
            plantDef = match.Value.DefName;
        }

        string growing = plantDef.Length > 0 ? $" growing {plantDef}" : string.Empty;
        string? blocked = ToolText.Blocked(_gate, $"would add a {canonical.ToLowerInvariant()} zone over {rect}{growing}.");
        if (blocked != null) return blocked;

        CommandResult result = _world.AddZone(canonical, rect, plantDef);
        return result.Success ? result.Message : ToolText.Error(result.Message);
    }

    [AgentTool("delete_zone", ToolCategory.Zone, ToolRisk.Confirm)]
    [Description("Deletes a zone or custom allowed area by id or label. Items in a deleted stockpile stay on the ground.")]
    public string DeleteZone(
        [Description("Zone id in square brackets from list_zones, or its label (or custom allowed area name).")] string zone)
    {
        Result<ZoneInfo> target = ResolveZone(zone, _world.GetZones());
        if (!target.Success)
        {
            string trimmed = (zone ?? string.Empty).Trim();
            AllowedAreaInfo? area = _world.AllowedAreas.FirstOrDefault(a => string.Equals(a.Label, trimmed, StringComparison.OrdinalIgnoreCase));
            if (area == null) return target.Error;
            string? blockedArea = ToolText.Blocked(_gate, $"would delete allowed area \"{area.Label}\".");
            if (blockedArea != null) return blockedArea;
            CommandResult areaResult = _world.DeleteAllowedArea(area.Label);
            return areaResult.Success ? areaResult.Message : ToolText.Error(areaResult.Message);
        }

        string? blocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would delete zone [{target.Value.Id}] {target.Value.Label} ({target.Value.CellCount} cells)."));
        if (blocked != null) return blocked;

        CommandResult result = _world.DeleteZone(target.Value.Id);
        if (!result.Success) return ToolText.Error(result.Message);
        return result.Message;
    }

    [AgentTool("set_zone_filter", ToolCategory.Zone, ToolRisk.Safe)]
    [Description("Allows and/or disallows items in a stockpile's storage filter, e.g. allow \"corn, rice\", disallow \"steel\". An item category such as \"meals\" or \"raw resources\" sets every item in it. Name at least one item on either side.")]
    public string SetZoneFilter(
        [Description("Zone id in square brackets from list_zones, or its label.")] string zone,
        [Description("Items to allow, comma-separated; empty allows nothing new.")] string allow = "",
        [Description("Items to disallow, comma-separated; empty disallows nothing.")] string disallow = "")
    {
        Result<ZoneInfo> target = ResolveZone(zone, _world.GetZones());
        if (!target.Success) return target.Error;

        Result<List<DefInfo>> allows = ResolveItems(allow);
        if (!allows.Success) return allows.Error;
        Result<List<DefInfo>> disallows = ResolveItems(disallow);
        if (!disallows.Success) return disallows.Error;
        if (allows.Value.Count == 0 && disallows.Value.Count == 0)
        {
            return ToolText.Error("nothing to allow or disallow. Name at least one item, e.g. allow \"corn\".");
        }

        var parts = new List<string>();
        if (allows.Value.Count > 0) parts.Add("allow " + string.Join(", ", allows.Value.Select(FilterLabel)));
        if (disallows.Value.Count > 0) parts.Add("disallow " + string.Join(", ", disallows.Value.Select(FilterLabel)));
        string? blocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would change zone [{target.Value.Id}] {target.Value.Label}'s filter: {string.Join("; ", parts)}."));
        if (blocked != null) return blocked;

        CommandResult result = _world.SetZoneFilter(
            target.Value.Id,
            [.. allows.Value.Where(d => d.Note != CategoryNote).Select(d => d.DefName)],
            [.. disallows.Value.Where(d => d.Note != CategoryNote).Select(d => d.DefName)],
            [.. allows.Value.Where(d => d.Note == CategoryNote).Select(d => d.DefName)],
            [.. disallows.Value.Where(d => d.Note == CategoryNote).Select(d => d.DefName)]);
        if (!result.Success) return ToolText.Error(result.Message);
        if (disallows.Value.Count == 0) return result.Message + " Other items keep their setting (a new stockpile allows almost everything); name them in disallow to keep them out.";
        return result.Message;
    }

    private const string CategoryNote = "category";

    private static string FilterLabel(DefInfo def) => def.Note == CategoryNote ? def.Label + " (category)" : def.Label;

    private static string? CanonicalKind(string? kind)
    {
        string needle = (kind ?? string.Empty).Trim();
        if (string.Equals(needle, "stockpile", StringComparison.OrdinalIgnoreCase)) return "Stockpile";
        if (string.Equals(needle, "growing", StringComparison.OrdinalIgnoreCase)) return "Growing";
        if (string.Equals(needle, "allowed_area", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "area", StringComparison.OrdinalIgnoreCase))
        {
            return "AllowedArea";
        }
        return null;
    }

    private Result<List<DefInfo>> ResolveItems(string input)
    {
        var defs = new List<DefInfo>();
        foreach (string part in (input ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string name = part.Trim();
            if (name.Length == 0) continue;
            Result<DefInfo> item = DefResolver.Resolve(name, _world.StorageFilterables, "stored item");
            DefInfo def;
            if (item.Success)
            {
                def = item.Value;
            }
            else
            {
                // 物品優先，免得「肉」這類名稱從單一物品變成整個類別；物品對不上或不唯一時才試類別。
                Result<DefInfo> category = DefResolver.Resolve(name, _world.StorageCategories, "item category");
                if (!category.Success) return Result<List<DefInfo>>.Fail(item.Error);
                def = new DefInfo(category.Value.DefName, category.Value.Label) { Note = CategoryNote };
            }
            if (!defs.Exists(d => d.Note == def.Note && string.Equals(d.DefName, def.DefName, StringComparison.OrdinalIgnoreCase)))
            {
                defs.Add(def);
            }
        }
        return Result<List<DefInfo>>.Ok(defs);
    }

    internal static Result<ZoneInfo> ResolveZone(string input, IReadOnlyList<ZoneInfo> zones)
    {
        return TargetResolver.ResolveEntity(
            input,
            zones,
            z => z.Id,
            z => [z.Label],
            z => string.Create(CultureInfo.InvariantCulture, $"[{z.Id}] {z.Label}"),
            "zone");
    }
}
