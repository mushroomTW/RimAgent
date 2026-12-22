using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

public sealed class CombatTools
{
    private static readonly string[] Jobs = ["rescue", "capture", "tend", "strip", "equip", "wear", "enter_casket"];

    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;
    private readonly CombatAutopilot? _autopilot;

    public CombatTools(IGameWorld world, ConfirmationGate? gate = null, CombatAutopilot? autopilot = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
        _autopilot = autopilot;
    }

    [AgentTool("draft", ToolCategory.Combat, ToolRisk.Safe)]
    [Description("Drafts or undrafts colonists. Drafted colonists stop working and take direct orders; undraft them afterwards so they go back to work. Downed colonists are skipped.")]
    public string Draft(
        [Description("Colonist names or ids separated by commas, or \"all\".")] string colonists,
        [Description("true to draft, false to undraft.")] bool drafted)
    {
        Result<List<ColonistInfo>> pawns = TargetResolver.ResolveColonists(colonists, _world.GetColonists());
        if (!pawns.Success) return pawns.Error;

        string verbPreview = drafted ? "draft" : "undraft";
        string? blocked = ToolText.Blocked(_gate, $"would {verbPreview} {ToolText.Names(pawns.Value)} (downed members will be skipped).");
        if (blocked != null) return blocked;

        var done = new List<ColonistInfo>();
        var failures = new List<string>();
        foreach (ColonistInfo c in pawns.Value)
        {
            if (c.Downed)
            {
                failures.Add($"{c.Name} is downed");
                continue;
            }
            CommandResult r = _world.SetDrafted(c.Id, drafted);
            if (r.Success) done.Add(c);
            else failures.Add($"{c.Name}: {r.Message}");
        }
        if (!drafted) _autopilot?.Release(done.Select(c => c.Id));

        string verb = drafted ? "Drafted" : "Undrafted";
        if (done.Count == 0) return ToolText.Error($"nobody could be {verb.ToLowerInvariant()}. " + string.Join("; ", failures));
        string summary = $"{verb} {done.Count}: {ToolText.Names(done)}.";
        return WithSkipped(summary, failures);
    }

    [AgentTool("order_move", ToolCategory.Combat, ToolRisk.Safe)]
    [Description("Orders colonists to walk to a cell, drafting them first if needed. Set queue=true to append after current job (Shift+right-click).")]
    public string OrderMove(
        [Description("Colonist names or ids separated by commas, or \"all\".")] string colonists,
        [Description("Destination x.")] int x,
        [Description("Destination z.")] int z,
        [Description("true to queue after the current job (Shift+right-click).")] bool queue = false)
    {
        string? outOfBounds = TargetResolver.CheckCell(x, z, _world.GetMapBounds());
        if (outOfBounds != null) return outOfBounds;

        Result<List<ColonistInfo>> pawns = TargetResolver.ResolveColonists(colonists, _world.GetColonists());
        if (!pawns.Success) return pawns.Error;

        string? blocked = ToolText.Blocked(_gate, $"would {PreviewVerb(queue)} {ToolText.Names(pawns.Value)} to move to {ToolText.Cell(x, z)} (drafted first if needed).");
        if (blocked != null) return blocked;

        var moved = new List<ColonistInfo>();
        var draftedNow = new List<ColonistInfo>();
        var failures = new List<string>();
        foreach (ColonistInfo c in pawns.Value)
        {
            if (!TryPrepareColonistForCombat(c, failures, out bool newlyDrafted)) continue;
            if (newlyDrafted) draftedNow.Add(c);

            CommandResult r = _world.OrderMoveTo(c.Id, x, z, queue);
            if (r.Success) moved.Add(c);
            else failures.Add($"{c.Name}: {r.Message}");
        }
        _autopilot?.Release(moved.Select(c => c.Id));

        if (moved.Count == 0) return ToolText.Error($"nobody could move to {ToolText.Cell(x, z)}. " + string.Join("; ", failures));
        string summary = $"{DoneVerb(queue)} {ToolText.Names(moved)} to move to {ToolText.Cell(x, z)}.";
        if (draftedNow.Count > 0) summary += $" Drafted first: {ToolText.Names(draftedNow)}.";
        return WithSkipped(summary, failures);
    }

    [AgentTool("order_attack", ToolCategory.Combat, ToolRisk.Confirm)]
    [Description("Orders colonists to attack one target by id, drafting them first if needed. Hostiles come from list_threats, wild animals from find_things; colony members, prisoners and friendly-faction pawns are refused. Set queue=true to append after current job.")]
    public string OrderAttack(
        [Description("Colonist names or ids separated by commas, or \"all\".")] string colonists,
        [Description("Target id from list_threats or find_things.")] int targetId,
        [Description("true to queue after the current job (Shift+right-click).")] bool queue = false)
    {
        string? targetLabel = ResolveTargetLabel(targetId);
        if (targetLabel == null)
        {
            return ToolText.Error(string.Create(CultureInfo.InvariantCulture, $"no target with id {targetId} on the map. Use list_threats or find_things to get a valid id."));
        }

        Result<List<ColonistInfo>> pawns = TargetResolver.ResolveColonists(colonists, _world.GetColonists());
        if (!pawns.Success) return pawns.Error;

        string? attackBlocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would {PreviewVerb(queue)} {ToolText.Names(pawns.Value)} to attack {targetLabel} [{targetId}] (drafted first if needed)."));
        if (attackBlocked != null) return attackBlocked;

        var attacking = new List<ColonistInfo>();
        var failures = new List<string>();
        foreach (ColonistInfo c in pawns.Value)
        {
            if (!TryPrepareColonistForCombat(c, failures, out _)) continue;

            CommandResult r = _world.OrderAttack(c.Id, targetId, queue);
            if (r.Success) attacking.Add(c);
            else failures.Add($"{c.Name}: {r.Message}");
        }
        _autopilot?.Release(attacking.Select(c => c.Id));

        if (attacking.Count == 0) return ToolText.Error(string.Create(CultureInfo.InvariantCulture, $"nobody could attack {targetLabel} [{targetId}]. ") + string.Join("; ", failures));
        string summary = string.Create(CultureInfo.InvariantCulture, $"{DoneVerb(queue)} {ToolText.Names(attacking)} to attack {targetLabel} [{targetId}].");
        return WithSkipped(summary, failures);
    }

    [AgentTool("order_job", ToolCategory.Combat, ToolRisk.Safe)]
    [Description("Orders one colonist to do one job now, like the in-game right-click menu: rescue, capture, tend, strip, equip (weapons), wear (apparel/armor) or enter_casket. Works drafted or not. Set queue=true to append after the current job (Shift+right-click), useful with run_script to chain equip/wear/move. Targets come from list_threats, find_things or list_colonists.")]
    public string OrderJob(
        [Description("Colonist name, nickname or id.")] string colonist,
        [Description("rescue, capture, tend, strip, equip, wear or enter_casket.")] string job,
        [Description("Target id from list_threats, find_things or list_colonists.")] int targetId,
        [Description("true to queue after the current job (Shift+right-click).")] bool queue = false)
    {
        string kind = job?.Trim().ToLowerInvariant() ?? string.Empty;
        if (Array.IndexOf(Jobs, kind) < 0) return ToolText.Error($"unknown job \"{job}\". Use rescue, capture, tend, strip, equip, wear or enter_casket.");
        Result<ColonistInfo> pawn = TargetResolver.ResolveColonist(colonist, _world.GetColonists());
        if (!pawn.Success) return pawn.Error;

        string? blocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would {PreviewVerb(queue)} {pawn.Value.Name} to {kind} [{targetId}]."));
        if (blocked != null) return blocked;

        CommandResult r = _world.OrderJob(pawn.Value.Id, kind, targetId, queue);
        if (r.Success) _autopilot?.Release([pawn.Value.Id]);
        if (!r.Success) return ToolText.Error(string.Create(CultureInfo.InvariantCulture, $"{pawn.Value.Name} cannot {kind} [{targetId}]: {r.Message}"));
        return string.Create(CultureInfo.InvariantCulture, $"{DoneVerb(queue)} {pawn.Value.Name} to {kind} [{targetId}]: {r.Message}.");
    }

    [AgentTool("combat_autopilot", ToolCategory.Combat, ToolRisk.Confirm)]
    [Description("Hands drafted colonists to a fast tactical reflex for the rest of the fight: every few game seconds the decision model picks, for each colonist, to stay, move to a nearby cover cell, fall back, or (melee only) charge the nearest enemy, from options the game computes (cover, line of sight, range). Drafted colonists fire on their own. You set who, the area to hold and the intent; the reflex never leaves that area. It ends by itself when no hostiles remain; a colonist who is downed, undrafted, or given order_move/order_attack/order_job leaves it. Needs the decision model.")]
    public string SetCombatAutopilot(
        [Description("Colonist names or ids separated by commas, or \"all\".")] string colonists,
        [Description("true to hand them to the reflex, false to take them back.")] bool enabled,
        [Description("Optional: x of the area to hold; with z. Omit (-1) to hold around each colonist's current cell.")] int x = -1,
        [Description("Optional: z of the area to hold.")] int z = -1,
        [Description("How far from the area center the reflex may move them, in cells.")] int radius = CombatAutopilot.DefaultRadius,
        [Description("Optional: the plan in a sentence, e.g. \"hold the north gate, fall back to the hospital if hurt\". Shown to the decision model every beat.")] string intent = "")
    {
        Result<List<ColonistInfo>> pawns = TargetResolver.ResolveColonists(colonists, _world.GetColonists());
        if (!pawns.Success) return pawns.Error;

        if (!enabled) return DisableCombatAutopilot(pawns.Value);

        bool fixedArea = x >= 0 && z >= 0;
        if (fixedArea)
        {
            string? outOfBounds = TargetResolver.CheckCell(x, z, _world.GetMapBounds());
            if (outOfBounds != null) return outOfBounds;
        }
        if (radius < 1) return ToolText.Error("radius must be at least 1 cell.");
        // 決策模型在閘門之前查：別讓玩家先按了確認才知道用不了。
        if (_autopilot?.CanDecide != true) return NeedsDecisionModel;

        return EnrollCombatAutopilot(pawns.Value, fixedArea, x, z, radius, intent);
    }

    private string DisableCombatAutopilot(List<ColonistInfo> pawns)
    {
        string? stopBlocked = ToolText.Blocked(_gate, $"would take {ToolText.Names(pawns)} back from the combat reflex; they keep their current orders.");
        if (stopBlocked != null) return stopBlocked;
        _autopilot?.Release(pawns.Select(c => c.Id));
        return $"Combat autopilot off for {ToolText.Names(pawns)}; they keep their current orders.";
    }

    private string EnrollCombatAutopilot(List<ColonistInfo> pawns, bool fixedArea, int x, int z, int radius, string intent)
    {
        string radiusText = radius.ToString(CultureInfo.InvariantCulture);
        string area = fixedArea
            ? $"within {radiusText} cells of {ToolText.Cell(x, z)}"
            : $"within {radiusText} cells of where each one stands";
        string? blocked = ToolText.Blocked(_gate, $"would hand {ToolText.Names(pawns)} to the combat reflex {area} (drafted first if needed).");
        if (blocked != null) return blocked;

        var posts = new List<CombatPost>();
        var enrolled = new List<ColonistInfo>();
        var failures = new List<string>();
        foreach (ColonistInfo c in pawns)
        {
            if (!TryPrepareColonistForCombat(c, failures, out _)) continue;
            posts.Add(new CombatPost { PawnId = c.Id, AnchorX = fixedArea ? x : c.X, AnchorZ = fixedArea ? z : c.Z, Radius = radius });
            enrolled.Add(c);
        }
        if (enrolled.Count == 0) return ToolText.Error("nobody could join the combat reflex. " + string.Join("; ", failures));
        _autopilot!.Engage(posts, intent);

        string summary = $"Combat autopilot on for {ToolText.Names(enrolled)}, {area}. It repositions them every few game seconds and ends when no hostiles remain.";
        return WithSkipped(summary, failures);
    }

    private static string PreviewVerb(bool queue) => queue ? "queue" : "order";

    private static string DoneVerb(bool queue) => queue ? "Queued" : "Ordered";

    private static string WithSkipped(string summary, List<string> failures) =>
        failures.Count == 0 ? summary : summary + " Skipped: " + string.Join("; ", failures);

    private static readonly string NeedsDecisionModel = ToolText.Error("combat autopilot needs the decision model, which is not set up. Position colonists with order_move instead.");

    private string? ResolveTargetLabel(int targetId)
    {
        ThreatInfo? threat = _world.GetThreats().FirstOrDefault(t => t.Id == targetId);
        if (threat != null) return threat.Label;
        AnimalInfo? animal = _world.GetAnimals().FirstOrDefault(a => a.Id == targetId);
        if (animal != null) return animal.Name;
        // IGameWorld 沒有依 id 查物件的入口，也沒有 id 篩選：不設上限（Take(int.MaxValue)），免得最近 N 隻之外的有效目標被誤拒。
        ThingInfo? thing = _world.FindThings(new ThingQuery { Kind = ThingKind.Pawn, Limit = int.MaxValue }).FirstOrDefault(t => t.Id == targetId);
        return thing?.Label;
    }

    private bool TryPrepareColonistForCombat(ColonistInfo c, List<string> failures, out bool draftedNow)
    {
        draftedNow = false;
        if (c.Downed)
        {
            failures.Add($"{c.Name} is downed");
            return false;
        }
        if (!c.Drafted)
        {
            CommandResult draft = _world.SetDrafted(c.Id, drafted: true);
            if (!draft.Success)
            {
                failures.Add($"{c.Name}: {draft.Message}");
                return false;
            }
            draftedNow = true;
        }
        return true;
    }
}
