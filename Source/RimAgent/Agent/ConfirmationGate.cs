using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Tools;

namespace RimAgent.Agent;

public enum ConfirmationDecision
{
    Approve,
    ApproveAndRemember,
    Reject
}

public sealed record InteractiveConfirmationRequest(
    string ToolName,
    string Preview,
    bool HighRisk,
    bool CanRemember);

/// <summary>命令閘門，擁有者是 <see cref="ColonyAgentSession"/>：確認模式擋 Confirm 級工具；自動模式由 <see cref="LoggingAIFunction"/> 先強制預覽、問過分類器再決定執行或要求確認。互動模式下於工具呼叫當下暫停等待玩家決定；非互動路徑則退回延後確認。同一輪的多個查詢可並行，每條非同步流程各有一份呼叫狀態（AsyncLocal），共用狀態各自上鎖。</summary>
public sealed class ConfirmationGate
{
    private sealed class PendingApproval
    {
        public required string ToolName;
        public required string CallKey;
        public required bool Rememberable;
        public required Func<CancellationToken, Task<object?>> ExecuteAsync;
    }

    private sealed class InvocationState
    {
        public string? ToolName;
        public string? CallKey;
        public ToolRisk Risk;
        public bool ClassifyInAuto;
        public bool IsGlobalMemoryWrite;
        // 自動模式兩段式：false＝強制預覽（不記入 blocked）、true＝強制執行、null＝照模式判斷。
        public bool? Forced;
    }

    private readonly Func<AgentMode> _mode;
    private readonly Lock _gate = new();
    private readonly List<string> _blocked = [];
    private readonly List<PendingApproval> _pending = [];
    // 玩家按下「不再問」的工具；只活在這場遊戲的記憶體裡，不進存檔。
    private readonly HashSet<string> _sessionApproved = new(StringComparer.Ordinal);
    // 只記名稱太寬的 MCP 呼叫，改記「工具＋完全相同引數」；同樣不進存檔。
    private readonly HashSet<string> _sessionApprovedCalls = new(StringComparer.Ordinal);
    // 不在工具呼叫期間（例如直接建構工具的測試）時只有完整權限模式放行命令（見 AllowCommands）。
    private readonly AsyncLocal<InvocationState?> _invocation = new();
    private int _lastApprovalExecutedCount;
    // -1 代表本輪不限制；自主排程器會在送出前設成當日剩餘工具額度。
    private int _remainingToolCalls = -1;
    private bool _toolBudgetExceeded;
    private bool _autonomousRun;
    private bool _interactiveConfirmation;
    private int _consecutiveAutoBlocks;
    private int _totalAutoBlocks;
    private bool _autoPaused;
    internal const int MaxConsecutiveAutoBlocks = 3;
    internal const int MaxTotalAutoBlocks = 20;

    internal bool IsAutoPaused
    {
        get { lock (_gate) return _autoPaused; }
    }
    private readonly InstructionCache<FailedCall> _failedCalls = new();
    private readonly SemaphoreSlim _interactiveLock = new(1, 1);
    private InteractiveConfirmationRequest? _activeInteractive;
    private TaskCompletionSource<ConfirmationDecision>? _activeInteractiveTcs;

    internal bool IsInteractiveNow => _interactiveConfirmation && !_autonomousRun;

    public InteractiveConfirmationRequest? ActiveInteractiveRequest
    {
        get
        {
            lock (_gate) return _activeInteractive;
        }
    }

    /// <param name="mode">未提供時採最保守的確認模式。</param>
    public ConfirmationGate(Func<AgentMode>? mode)
    {
        _mode = mode ?? (() => AgentMode.Confirm);
    }

    public AgentMode Mode => _mode();

    public bool HasPendingApprovals
    {
        get
        {
            lock (_gate) return _pending.Count > 0;
        }
    }

    internal int PendingApprovalCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    internal int LastApprovalExecutedCount
    {
        get { lock (_gate) return _lastApprovalExecutedCount; }
    }

    public bool AllowCommands()
    {
        InvocationState? invocation = _invocation.Value;
        if (invocation?.Forced is bool forced) return forced;
        if (invocation == null) return _mode() == AgentMode.Autonomous;
        return Decide(invocation, hasClassifier: false) == GateAction.Run;
    }

    internal GateAction Decide(
        ToolRisk risk,
        string? toolName,
        string? callKey = null,
        IDictionary<string, object?>? arguments = null,
        bool hasClassifier = false)
    {
        return DecideCore(
            risk,
            toolName,
            callKey,
            AgentToolRegistry.RequiresAutoClassification(risk, toolName, arguments),
            MemoryTools.IsGlobalMemoryWrite(toolName, arguments),
            hasClassifier);
    }

    private GateAction Decide(InvocationState invocation, bool hasClassifier)
    {
        return DecideCore(
            invocation.Risk,
            invocation.ToolName,
            invocation.CallKey,
            invocation.ClassifyInAuto,
            invocation.IsGlobalMemoryWrite,
            hasClassifier);
    }

    private GateAction DecideCore(
        ToolRisk risk,
        string? toolName,
        string? callKey,
        bool classifyInAuto,
        bool globalMemoryWrite,
        bool hasClassifier)
    {
        return GatePolicy.Decide(new GateInput(
            Mode: _mode(),
            Risk: risk,
            ClassifyInAuto: classifyInAuto,
            GlobalMemoryWrite: globalMemoryWrite,
            Approved: IsApproved(toolName, callKey, globalMemoryWrite),
            AutoPaused: IsAutoPaused,
            Interactive: IsInteractiveNow,
            HasClassifier: hasClassifier));
    }

    public void NoteBlocked(string? preview)
    {
        // 強制預覽那一段只是為了拿預覽文字給分類器看；互動確認會在當下直接處理，兩者都不記入延後清單。
        if (_invocation.Value?.Forced == false || IsInteractiveNow) return;
        lock (_gate)
        {
            _blocked.Add(preview ?? string.Empty);
        }
    }

    internal async Task<ConfirmationDecision> WaitForInteractiveDecisionAsync(
        string toolName,
        string preview,
        bool highRisk,
        CancellationToken cancellationToken)
    {
        string cleanPreview = ToolText.StripConfirmationPrefix(preview);
        await _interactiveLock.WaitAsync(cancellationToken);
        try
        {
            var tcs = new TaskCompletionSource<ConfirmationDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            var request = new InteractiveConfirmationRequest(toolName, cleanPreview, highRisk, CanRemember(toolName, IsCurrentGlobalMemoryWrite));
            lock (_gate)
            {
                _activeInteractive = request;
                _activeInteractiveTcs = tcs;
            }
            await using CancellationTokenRegistration reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task;
        }
        finally
        {
            lock (_gate)
            {
                _activeInteractive = null;
                _activeInteractiveTcs = null;
            }
            _interactiveLock.Release();
        }
    }

    public bool ResolveInteractiveDecision(ConfirmationDecision decision)
    {
        TaskCompletionSource<ConfirmationDecision>? tcs;
        lock (_gate) tcs = _activeInteractiveTcs;
        return tcs != null && tcs.TrySetResult(decision);
    }

    internal void RememberApproved(string toolName, string? callKey)
    {
        if (!CanRemember(toolName, IsCurrentGlobalMemoryWrite)) return;
        lock (_gate)
        {
            if (IsMcpCall(toolName)) _sessionApprovedCalls.Add(ExactCall(toolName, callKey));
            else _sessionApproved.Add(toolName);
        }
    }

    internal void RegisterPendingApproval(string toolName, string callKey, Func<CancellationToken, Task<object?>>? executeAsync)
    {
        if (executeAsync == null) return;
        bool rememberable = CanRemember(toolName, IsCurrentGlobalMemoryWrite);
        lock (_gate)
        {
            _pending.Add(new PendingApproval { ToolName = toolName, CallKey = callKey ?? string.Empty, Rememberable = rememberable, ExecuteAsync = executeAsync });
        }
    }

    /// <param name="rememberForSession">把這批工具記成「本局不再問」；MCP 只記完全相同的呼叫、通用按鈕不記（見 <see cref="CanRemember"/>）。</param>
    /// <remarks>
    /// 中途失敗或取消時：已移出待確認的項目（已執行的與出事的那一個）不會重試，
    /// 它們對應的預覽也從 blocked 前段移除（假設預覽與待確認同序登記）；
    /// 尚未執行的項目留在待確認，其預覽保留，玩家可再核准或捨棄。
    /// </remarks>
    internal async Task<int> ApprovePendingAsync(CancellationToken cancellationToken, bool rememberForSession = false)
    {
        lock (_gate) _lastApprovalExecutedCount = 0;
        int removedFromPending = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PendingApproval approval;
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _blocked.Clear();
                    return _lastApprovalExecutedCount;
                }
                // 開始執行前移除目前項目；失敗時無法保證它沒有部分生效，因此不可自動重試。
                approval = _pending[0];
                _pending.RemoveAt(0);
                removedFromPending++;
            }
            try
            {
                // 核准後會直接執行工具；續行必須留在呼叫端的主線程，否則第二批命令會落到執行緒池碰遊戲狀態。
                object? result = await approval.ExecuteAsync(cancellationToken);
                // 工具通常以錯誤文字回報失敗而非拋出例外；失敗不可記成永久放行。
                string resultText = result?.ToString() ?? string.Empty;
                if (resultText.StartsWith("Error: ", StringComparison.Ordinal))
                    throw new InvalidOperationException(resultText);
            }
            catch
            {
                lock (_gate) _blocked.RemoveRange(0, Math.Min(removedFromPending, _blocked.Count));
                throw;
            }
            lock (_gate)
            {
                _lastApprovalExecutedCount++;
            }
            RecordAutoAllowed();
            // 執行成功才記：中途失敗或取消時，沒真的跑過的工具不該被永久放行。
            if (rememberForSession && approval.Rememberable)
            {
                RememberApproved(approval.ToolName, approval.CallKey);
            }
        }
    }

    public bool CanRememberPending
    {
        get
        {
            lock (_gate) return _pending.Exists(p => p.Rememberable);
        }
    }

    /// <summary>
    /// MCP 以使用者權限執行本機程式，每次的 server／tool／args 都可能不同，記住「工具名稱」等於對之後所有外部呼叫放行，所以只記完全相同的呼叫。
    /// 通用按鈕通道用清單編號指按鈕，清單一變同樣引數就是別的動作，連相同呼叫也不記；跨存檔的全域記憶寫入亦不提供本局記住。
    /// </summary>
    private static bool CanRemember(string? toolName, bool globalMemoryWrite = false)
    {
        return !globalMemoryWrite && !string.IsNullOrEmpty(toolName) && !AgentToolRegistry.IsGenericActionTool(toolName);
    }

    private static bool IsMcpCall(string toolName) => string.Equals(toolName, "mcp_call_tool", StringComparison.Ordinal);

    private static string ExactCall(string toolName, string? callKey) => toolName + "\n" + (callKey ?? string.Empty);

    private bool IsCurrentGlobalMemoryWrite => _invocation.Value?.IsGlobalMemoryWrite == true;

    internal bool IsApprovedForSession(string? toolName, string? callKey = null)
    {
        return IsApproved(toolName, callKey, IsCurrentGlobalMemoryWrite);
    }

    private bool IsApproved(string? toolName, string? callKey, bool globalMemoryWrite)
    {
        if (globalMemoryWrite || string.IsNullOrEmpty(toolName)) return false;
        lock (_gate)
        {
            return _sessionApproved.Contains(toolName)
                || (callKey != null && _sessionApprovedCalls.Contains(ExactCall(toolName, callKey)));
        }
    }

    public void ClearSessionApprovals()
    {
        lock (_gate)
        {
            _sessionApproved.Clear();
            _sessionApprovedCalls.Clear();
        }
    }

    internal void DiscardPendingApprovals()
    {
        lock (_gate)
        {
            _pending.Clear();
            _blocked.Clear();
        }
    }

    internal void BeginToolBudget(int? maximumCalls, bool autonomousRun = false, bool interactiveConfirmation = false)
    {
        lock (_gate)
        {
            _remainingToolCalls = maximumCalls.HasValue ? Math.Max(0, maximumCalls.Value) : -1;
            _toolBudgetExceeded = false;
            _autonomousRun = autonomousRun;
            _interactiveConfirmation = interactiveConfirmation && !autonomousRun;
            // 新的一句指令：失敗紀錄與分類器快取（由呼叫端另行清空）都不跨指令。
            _failedCalls.Clear();
        }
    }

    internal void EndToolBudget()
    {
        lock (_gate)
        {
            _remainingToolCalls = -1;
            _autonomousRun = false;
            _interactiveConfirmation = false;
        }
    }

    /// <summary>本輪剩餘的工具額度；null 表示不限制。委派用它把子代理的迴圈夾在額度內。</summary>
    internal int? RemainingToolBudget
    {
        get
        {
            lock (_gate)
            {
                return _remainingToolCalls < 0 ? (int?)null : _remainingToolCalls;
            }
        }
    }

    /// <summary>這句指令是否有工具呼叫因額度用完而被擋下。</summary>
    internal bool ToolBudgetExceeded
    {
        get
        {
            lock (_gate) return _toolBudgetExceeded;
        }
    }

    /// <summary>在工具碰觸世界前原子扣除一次額度；無預算限制的玩家指令不計入自主配額。</summary>
    internal bool TryConsumeToolBudget(out bool consumed)
    {
        lock (_gate)
        {
            if (_remainingToolCalls < 0)
            {
                // 無上限的背景任務仍要計入使用統計，但不限制呼叫次數。
                consumed = _autonomousRun;
                return true;
            }
            if (_remainingToolCalls == 0)
            {
                _toolBudgetExceeded = true;
                consumed = false;
                return false;
            }
            _remainingToolCalls--;
            consumed = true;
            return true;
        }
    }

    public IReadOnlyList<string> TakeBlocked()
    {
        lock (_gate)
        {
            if (_blocked.Count == 0) return [];
            var taken = _blocked.ToArray();
            _blocked.Clear();
            return taken;
        }
    }

    /// <summary>同一句內一模一樣的呼叫是否已失敗到不該再跑；模型常把同一組失敗參數重送十幾次直到額度用完。允許原樣重試一次（涵蓋格子被小人暫時擋住這類很快會好的失敗），第三次起才擋。</summary>
    internal bool TryGetFailedCall(string? toolName, string? arguments, [NotNullWhen(true)] out string? error)
    {
        if (_failedCalls.TryGet(QueryCacheKey(toolName, arguments), out FailedCall? failed) && failed.Count >= MaxIdenticalFailures)
        {
            error = failed.Error;
            return true;
        }
        error = null;
        return false;
    }

    internal void StoreFailedCall(string? toolName, string? arguments, string? error)
    {
        if (string.IsNullOrEmpty(error)) return;
        string key = QueryCacheKey(toolName, arguments);
        _failedCalls.AddOrUpdate(key, (exists, previous) =>
            new FailedCall { Count = (exists && previous != null ? previous.Count : 0) + 1, Error = error });
    }

    private const int MaxIdenticalFailures = 2;

    private sealed class FailedCall
    {
        public int Count;
        public required string Error;
    }

    /// <summary>命令成功改動了世界（或遊戲時間推進）：先前失敗的呼叫可能已能成功，紀錄作廢。</summary>
    internal void ClearFailedCalls()
    {
        _failedCalls.Clear();
    }

    private static string QueryCacheKey(string? toolName, string? arguments)
    {
        return (toolName ?? string.Empty) + "\n" + (arguments ?? string.Empty);
    }


    internal bool TryTripAutoBlockLimit()
    {
        lock (_gate)
        {
            _consecutiveAutoBlocks++;
            _totalAutoBlocks++;
            bool consecutiveHit = _consecutiveAutoBlocks >= MaxConsecutiveAutoBlocks;
            bool totalHit = _totalAutoBlocks >= MaxTotalAutoBlocks;
            if (totalHit) _totalAutoBlocks = 0;
            if (consecutiveHit || totalHit)
            {
                _consecutiveAutoBlocks = 0;
                _autoPaused = true;
                return true;
            }
            return false;
        }
    }

    internal void RecordAutoAllowed()
    {
        lock (_gate)
        {
            _consecutiveAutoBlocks = 0;
            _autoPaused = false;
        }
    }

    internal void ResetAutoBlockState()
    {
        lock (_gate)
        {
            _consecutiveAutoBlocks = 0;
            _totalAutoBlocks = 0;
            _autoPaused = false;
        }
    }


    internal void BeginInvocation(string? toolName, ToolRisk risk, string? callKey = null, IDictionary<string, object?>? arguments = null)
    {
        _invocation.Value = new InvocationState
        {
            ToolName = toolName,
            Risk = risk,
            CallKey = callKey,
            ClassifyInAuto = AgentToolRegistry.RequiresAutoClassification(risk, toolName, arguments),
            IsGlobalMemoryWrite = MemoryTools.IsGlobalMemoryWrite(toolName, arguments)
        };
    }

    internal void EndInvocation()
    {
        _invocation.Value = null;
    }

    internal void ForcePreview()
    {
        _invocation.Value?.Forced = false;
    }

    internal void ForceExecute()
    {
        _invocation.Value?.Forced = true;
    }

    internal void ClearForce()
    {
        _invocation.Value?.Forced = null;
    }
}
