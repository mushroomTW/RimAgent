using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

public sealed class MedicalTools
{
    internal const int MaxConditionsListed = 30;

    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;

    public MedicalTools(IGameWorld world, ConfirmationGate? gate = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
    }

    [AgentTool("set_medical_care", ToolCategory.Medical, ToolRisk.Safe)]
    [Description("Sets a colonist's medical care level and/or self-tend toggle. Pass level, selfTend, or both.")]
    public string SetMedicalCare(
        [Description("Colonist name, nickname or id.")] string colonist,
        [Description("Optional care level: NoCare, NoMeds, HerbalOrWorse, NormalOrWorse or Best; empty keeps current.")] string level = "",
        [Description("Optional: true to allow self-tending, false to disable; omit to leave unchanged.")] bool? selfTend = null)
    {
        Result<ColonistInfo> pawn = TargetResolver.ResolveColonist(colonist, _world.GetColonists());
        if (!pawn.Success) return pawn.Error;

        bool changeLevel = !string.IsNullOrWhiteSpace(level);
        if (!changeLevel && !selfTend.HasValue)
            return ToolText.Error("specify level, selfTend, or both.");

        DefInfo? care = null;
        if (changeLevel)
        {
            Result<DefInfo> resolved = DefResolver.Resolve(level, _world.MedicalCareLevels, "medical care level");
            if (!resolved.Success) return resolved.Error;
            care = resolved.Value;
        }

        // 舊值要在命令之前抓：轉接層回傳的物件可能就是之後被改動的那一個。
        string previous = CareLabel(pawn.Value.MedicalCare);
        var changes = new List<string>();
        if (care != null) changes.Add($"medical care {previous} -> {care.Label}");
        if (selfTend.HasValue) changes.Add($"self-tend -> {(selfTend.Value ? "on" : "off")}");
        string summary = string.Join(" and ", changes);
        string? blocked = ToolText.Blocked(_gate, $"would set {pawn.Value.Name}'s {summary}.");
        if (blocked != null) return blocked;

        string? error = ApplyMedicalCare(pawn.Value.Id, care, selfTend);
        if (error != null) return error;

        return $"Set {pawn.Value.Name}'s {summary}.";
    }

    private string? ApplyMedicalCare(int pawnId, DefInfo? care, bool? selfTend)
    {
        if (care != null)
        {
            CommandResult result = _world.SetMedicalCare(pawnId, care.DefName);
            if (!result.Success) return ToolText.Error(result.Message);
        }
        if (selfTend.HasValue)
        {
            CommandResult tendResult = _world.SetSelfTend(pawnId, selfTend.Value);
            if (!tendResult.Success) return ToolText.Error(tendResult.Message);
        }
        return null;
    }

    [AgentTool("get_health", ToolCategory.Medical, ToolRisk.Query)]
    [Description("Shows injuries, diseases, bleeding, missing body parts and pending operations for the given colonists, each with tending status. Check it before schedule_surgery.")]
    public string GetHealth(
        [Description("Colonist names or ids separated by commas, or \"all\" for everyone.")] string colonists = "all")
    {
        Result<List<ColonistInfo>> pawns = TargetResolver.ResolveColonists(colonists, _world.GetColonists());
        if (!pawns.Success) return pawns.Error;

        Dictionary<int, ColonistHealthInfo> health = _world.GetHealth().ToDictionary(h => h.PawnId);
        if (pawns.Value.TrueForAll(c => !HasProblems(c, health)))
        {
            return pawns.Value.Count == 1
                ? $"{pawns.Value[0].Name} is healthy, nothing needs attention."
                : $"All {pawns.Value.Count} colonists are healthy, nothing needs attention.";
        }

        var sb = new StringBuilder();
        foreach (ColonistInfo c in pawns.Value)
        {
            AppendColonistHealth(sb, c, health);
        }
        return sb.ToString().Trim();
    }

    private static void AppendColonistHealth(StringBuilder sb, ColonistInfo c, Dictionary<int, ColonistHealthInfo> health)
    {
        sb.Append(ToolText.Colonist(c)).Append(" (health ").Append(ToolText.Pct(c.HealthPercent)).Append(')');
        if (c.Downed) sb.Append(" DOWNED");
        sb.AppendLine();
        if (!HasProblems(c, health))
        {
            sb.Append("  healthy.").AppendLine();
            return;
        }
        ColonistHealthInfo h = health[c.Id];
        AppendConditions(sb, h);
        AppendPendingSurgeries(sb, h);
    }

    private static void AppendConditions(StringBuilder sb, ColonistHealthInfo h)
    {
        foreach (HealthConditionInfo cond in h.Conditions.Take(MaxConditionsListed))
        {
            sb.Append("  - ").Append(cond.Label);
            if (!string.IsNullOrEmpty(cond.Part)) sb.Append(" (").Append(cond.Part).Append(')');
            if (!string.Equals(cond.Kind, HealthConditionInfo.MissingKind, StringComparison.Ordinal))
            {
                sb.Append(", severity ").Append(ToolText.Num(cond.Severity));
            }
            if (cond.Bleeding) sb.Append(", bleeding");
            if (cond.Tended) sb.Append(", tended");
            else if (cond.NeedsTending) sb.Append(", needs tending");
            sb.AppendLine();
        }
        if (h.Conditions.Count > MaxConditionsListed)
        {
            sb.Append("  ... and ").Append(h.Conditions.Count - MaxConditionsListed).Append(" more.").AppendLine();
        }
    }

    private static void AppendPendingSurgeries(StringBuilder sb, ColonistHealthInfo h)
    {
        foreach (SurgeryBillInfo bill in h.PendingSurgeries)
        {
            sb.Append("  - pending operation: ").Append(bill.Label);
            if (!string.IsNullOrEmpty(bill.Part)) sb.Append(" (").Append(bill.Part).Append(')');
            if (bill.Suspended) sb.Append(" [suspended]");
            sb.AppendLine();
        }
    }

    [AgentTool("schedule_surgery", ToolCategory.Medical, ToolRisk.Confirm)]
    [Description("Adds an operation to a colonist's bill stack for a doctor to perform. Reports the scheduled operation and body part, or why it cannot be scheduled (unknown surgery, missing research, unsuitable part, already scheduled).")]
    public string ScheduleSurgery(
        [Description("Colonist name, nickname or id.")] string colonist,
        [Description("Surgery name, e.g. \"remove body part\".")] string surgery,
        [Description("Body part, e.g. \"left lung\". Required for surgeries that target a part; leave it empty to have the tool list the candidate parts. Ignored by surgeries that need no part.")] string part = "")
    {
        Result<ColonistInfo> pawn = TargetResolver.ResolveColonist(colonist, _world.GetColonists());
        if (!pawn.Success) return pawn.Error;

        Result<DefInfo> recipe = DefResolver.Resolve(surgery, _world.SurgeryRecipes, "surgery");
        if (!recipe.Success) return recipe.Error;

        var request = new SurgeryRequest
        {
            PawnId = pawn.Value.Id,
            RecipeDefName = recipe.Value.DefName,
            BodyPartLabel = (part ?? string.Empty).Trim()
        };
        string where = request.BodyPartLabel.Length > 0 ? $" ({request.BodyPartLabel})" : string.Empty;
        string? blocked = ToolText.Blocked(_gate, $"would schedule {recipe.Value.Label} on {pawn.Value.Name}{where}.");
        if (blocked != null) return blocked;

        CommandResult result = _world.ScheduleSurgery(request);
        if (!result.Success) return ToolText.Error(result.Message);
        return result.Message;
    }

    /// <summary>沒有健康資料（世界沒回傳）視為健康，不炸。</summary>
    private static bool HasProblems(ColonistInfo c, Dictionary<int, ColonistHealthInfo> health)
    {
        return health.TryGetValue(c.Id, out ColonistHealthInfo? h)
            && (h.Conditions.Count > 0 || h.PendingSurgeries.Count > 0);
    }

    private string CareLabel(string defName)
    {
        DefInfo? match = _world.MedicalCareLevels.FirstOrDefault(d => string.Equals(d.DefName, defName, StringComparison.OrdinalIgnoreCase));
        return match != null ? match.Label : defName;
    }
}
