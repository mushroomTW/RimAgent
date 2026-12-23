using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

public sealed class TimeTools
{
    private const int TicksPerHour = 2500;
    private const int MaxWaitHours = 24;
    /// <summary>等待分段的長度（0.1 遊戲小時）：段與段之間檢查敵人。</summary>
    private const int WaitChunkTicks = 250;

    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;
    private readonly PlayerInterjections? _interjections;
    private readonly AgentTranscript? _transcript;

    public TimeTools(IGameWorld world, ConfirmationGate? gate = null, PlayerInterjections? interjections = null, AgentTranscript? transcript = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
        _interjections = interjections;
        _transcript = transcript;
    }

    private bool IsMainAgent => _transcript == null || _transcript.CurrentAgent.Length == 0;

    /// <summary>
    /// 有插話等著送給「這次呼叫的」Agent。插話只附在主 Agent 的工具結果（見 LoggingAIFunction），
    /// 子代理的等待若也提早結束，話送不到它，只會讓它每次等 0.1 小時就被打斷。
    /// </summary>
    private bool PlayerMessageWaiting => _interjections?.HasPending == true && IsMainAgent;

    [AgentTool("set_time_speed", ToolCategory.Time, ToolRisk.Safe, RequiresMap = false)]
    [Description("Pauses or changes the game speed. Pause before a batch of orders that needs a still game; speed up before wait_for_time when safe, then restore. Reports old and new speed.")]
    public string SetTimeSpeed(
        [Description("Paused, Normal, Fast, Superfast, or Ultrafast (Dev Mode or Smart Speed only).")] string speed)
    {
        string want = NormalizeSpeed(speed);
        TimeSpeedInfo before = _world.GetTimeSpeed();
        string previous = SpeedLabel(before.Current, _world.TimeSpeeds);

        if (string.Equals(want, "Ultrafast", StringComparison.OrdinalIgnoreCase)
            && !_world.TimeSpeeds.Any(s => string.Equals(s.DefName, "Ultrafast", StringComparison.OrdinalIgnoreCase)))
        {
            return ToolText.Error(TimeSpeedDirectory.UltrafastUnavailableMessage);
        }

        Result<DefInfo> match = DefResolver.Resolve(want, _world.TimeSpeeds, "time speed");
        if (!match.Success) return match.Error;

        string? blocked = ToolText.Blocked(_gate, $"would set time speed {previous} -> {match.Value.Label} ({match.Value.DefName}).");
        if (blocked != null) return blocked;

        CommandResult result = _world.SetTimeSpeed(match.Value.DefName);
        if (!result.Success) return ToolText.Error(result.Message);

        // 世界層已保證冪等（重選目前速度直接成功），這裡讀最新狀態回報。
        TimeSpeedInfo after = _world.GetTimeSpeed();
        string current = SpeedLabel(after.Current, _world.TimeSpeeds);
        string suffix = string.IsNullOrEmpty(result.Message) ? string.Empty : " " + result.Message;
        return $"Time speed {previous} -> {current}.{suffix}";
    }

    [AgentTool("wait_for_time", ToolCategory.Time, ToolRisk.Safe, RequiresMap = false)]
    [Description("Lets in-game time pass, then returns the colony overview and any player buildings destroyed meanwhile. Needs an unpaused game. Stops early when ordered jobs finish, or on pause, map change, hostiles, downed/bleeding (non-surgery), fire, important letters, or player message.")]
    public async Task<string> WaitForTime(
        [Description("In-game hours to wait, 1-24.")] int hours,
        CancellationToken cancellationToken)
    {
        if (hours < 1 || hours > MaxWaitHours) return ToolText.Error($"hours must be 1-{MaxWaitHours}.");

        string? blocked = ToolText.Blocked(_gate, string.Create(CultureInfo.InvariantCulture, $"would let {hours} in-game hour(s) pass."));
        if (blocked != null) return blocked;

        bool isMainAgent = IsMainAgent;
        // 分段等：等待佔著整句指令，期間排程器也不會起急診或火災任務，只能靠這裡把模型叫回來處理。
        // 急診比對的是人而不是人數：有人恢復的同時另一人倒下，人數不變也要叫回來。
        var state = WaitBaseline.Capture(_world, isMainAgent);
        if (state.AlreadyFinishedOrders is { } finished)
        {
            _world.ClearTrackedOrderedJobs();
            _world.TakeNewGameErrors();
            return FormatFinishedEarly(hours, 0, finished) + "\n" + ObserveTools.FormatOverview(_world);
        }

        using IBuildingLossWatch losses = _world.WatchBuildingLosses();
        int total = hours * TicksPerHour;
        int waited = 0;
        string? stopReason = null;
        try
        {
            while (waited < total)
            {
                int chunk = Math.Min(WaitChunkTicks, total - waited);
                CommandResult result = await _world.WaitTicksAsync(chunk, cancellationToken);
                if (!result.Success)
                {
                    stopReason = result.Message;
                    break;
                }
                waited += chunk;
                stopReason = InterruptionReason(state);
                if (stopReason != null) break;
            }
        }
        finally
        {
            if (isMainAgent) _world.ClearTrackedOrderedJobs();
        }
        // 等待期間遊戲（或其他模組）記下的錯誤不是這次呼叫造成的，丟掉，免得包裝層把它們附在結果後面誤導模型。
        _world.TakeNewGameErrors();

        if (stopReason != null && waited == 0)
        {
            return ToolText.Error($"cannot wait: {stopReason}. Unpause with set_time_speed first, or tell the player.") + FormatLosses(losses.Lost);
        }
        string head = stopReason == null
            ? string.Create(CultureInfo.InvariantCulture, $"Waited {hours} in-game hour(s).")
            : FormatFinishedEarly(hours, waited, stopReason);
        return head + FormatLosses(losses.Lost) + "\n" + ObserveTools.FormatOverview(_world);
    }

    private static string FormatLosses(IReadOnlyList<PlacedBuilding> lost) =>
        lost.Count == 0 ? string.Empty : "\nBuildings destroyed while waiting: " + ToolText.Buildings(lost);

    private sealed record WaitBaseline(
        int HostilesBefore,
        HashSet<int> KnownEmergencies,
        int FiresBefore,
        HashSet<int> KnownLetters,
        bool TrackingOrders,
        string? AlreadyFinishedOrders)
    {
        public static WaitBaseline Capture(IGameWorld world, bool trackOrders)
        {
            OrderedJobWaitStatus? orderStatus = trackOrders ? world.GetOrderedJobWaitStatus() : null;
            bool hasActiveOrders = orderStatus is { HasTracked: true, ActiveCount: > 0 };
            string? alreadyDone = orderStatus is { HasTracked: true, ActiveCount: 0 }
                ? FormatOrdersFinished(orderStatus)
                : null;
            return new WaitBaseline(
                world.GetHostileCount(),
                new HashSet<int>(world.GetColonistsInMedicalEmergency()),
                world.GetFireCount(),
                new HashSet<int>(world.GetImportantLetters().Select(l => l.Id)),
                hasActiveOrders,
                alreadyDone);
        }
    }

    private static string FormatFinishedEarly(int hours, int waitedTicks, string reason) =>
        waitedTicks == 0
            ? string.Create(CultureInfo.InvariantCulture, $"No need to wait (0 of {hours} in-game hour(s)): {reason}.")
            : string.Create(CultureInfo.InvariantCulture, $"Stopped waiting after about {ToolText.Num(waitedTicks / (float)TicksPerHour)} of {hours} in-game hour(s): {reason}.");

    private static string FormatOrdersFinished(OrderedJobWaitStatus status) =>
        status.FinishedSummary.Count == 0
            ? "all ordered jobs finished"
            : "all ordered jobs finished (" + string.Join("; ", status.FinishedSummary) + ")";

    private string? InterruptionReason(WaitBaseline state)
    {
        if (_world.GetHostileCount() > state.HostilesBefore) return "new hostiles appeared";
        IReadOnlyList<int> emergencies = _world.GetColonistsInMedicalEmergency();
        if (emergencies.Any(id => !state.KnownEmergencies.Contains(id))) return "a colonist went down or started bleeding badly";
        state.KnownEmergencies.IntersectWith(emergencies);
        if (_world.GetFireCount() > state.FiresBefore) return "a fire started";
        string? newLetter = CheckNewImportantLetters(state.KnownLetters);
        if (newLetter != null) return newLetter;
        if (state.TrackingOrders)
        {
            OrderedJobWaitStatus status = _world.GetOrderedJobWaitStatus();
            if (status.ActiveCount == 0) return FormatOrdersFinished(status);
        }
        // 插話要等工具結束才會附在結果送給模型：長等待不先回來，玩家要等好幾個遊戲小時才有反應。
        return PlayerMessageWaiting ? "the player sent a message" : null;
    }

    private string? CheckNewImportantLetters(HashSet<int> knownLetters)
    {
        List<string> added = [.. _world.GetImportantLetters()
            .Where(l => !knownLetters.Contains(l.Id))
            .Select(l => l.Label)];
        return added.Count == 0 ? null : "new letter: " + string.Join(", ", added);
    }

    internal static string NormalizeSpeed(string input)
    {
        string needle = (input ?? string.Empty).Trim();
        if (string.Equals(needle, "暫停", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "暂停", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "pause", StringComparison.OrdinalIgnoreCase))
        {
            return "Paused";
        }
        if (string.Equals(needle, "正常", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "普通", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "1x", StringComparison.OrdinalIgnoreCase))
        {
            return "Normal";
        }
        if (string.Equals(needle, "加速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "快速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "快", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "2x", StringComparison.OrdinalIgnoreCase))
        {
            return "Fast";
        }
        if (string.Equals(needle, "超加速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "超快", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "超級加速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "超级加速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "3x", StringComparison.OrdinalIgnoreCase))
        {
            return "Superfast";
        }
        if (string.Equals(needle, "極速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "极速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "四速", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "ultra", StringComparison.OrdinalIgnoreCase)
            || string.Equals(needle, "4x", StringComparison.OrdinalIgnoreCase))
        {
            return "Ultrafast";
        }
        return needle;
    }

    internal static string SpeedLabel(string defName, System.Collections.Generic.IReadOnlyList<DefInfo> speeds)
    {
        DefInfo? match = speeds.FirstOrDefault(s => string.Equals(s.DefName, defName, StringComparison.OrdinalIgnoreCase));
        return match != null ? $"{match.Label} ({match.DefName})" : defName;
    }
}
