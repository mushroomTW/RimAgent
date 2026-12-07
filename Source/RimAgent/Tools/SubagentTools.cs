using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Agent;
using RimLLM_Framework;
using RimLLM_Framework.Api;

namespace RimAgent.Tools;

/// <summary>
/// 子代理的工具就是主 Agent 用的同一批 <see cref="LoggingAIFunction"/>：權限、模式、閘門、分類器、
/// 自主額度、復原堆疊與行動紀錄都照走，委派不是後門。子代理拿不到委派工具（只委派一層）。
/// 會改動殖民地的子代理走 delegate_task、依序執行；唯讀子代理交給 AF 的 BackgroundAgentsProvider 在背景並行，
/// 主 Agent 不必等（遊戲存取仍由框架排到主線程）。
/// </summary>
public sealed class SubagentTools
{
    public const string ToolName = "delegate_task";
    public const string BackgroundStartToolName = "background_agents_start_task";
    private const string SubagentPrefix = "subagent ";
    private static readonly TimeSpan BackgroundWaitTimeout = TimeSpan.FromMinutes(2);

    private const string BackgroundInstructions =
        "## Background subagents\n" +
        "Read-only subagents run tasks in the background through the `background_agents_*` tools while you keep working. " +
        "Each task runs in a fresh context: the subagent cannot see this conversation, so write every task as a complete brief " +
        "(goal, relevant names and places, what to report back). Start the tasks, continue with other work, then wait for them " +
        "and read their results before you finish; tasks still running when this instruction ends are cancelled. " +
        "Clear a task after reading its result unless you will continue it.\n\n{background_agents}";
    /// <summary>單一任務的工具迴圈上限：子代理是做一件事，不是接管整句指令。</summary>
    public const int MaxSteps = 15;
    public const int MaxTasks = 4;

    private readonly IChatClient _client;
    private readonly Action<string, ChatResponse>? _responseObserved;
    private readonly AgentToolRegistry _registry;
    private readonly AgentTranscript _transcript;
    private readonly Func<IReadOnlyList<AgentSubagent>> _subagents;
    private readonly Func<ToolPermissions> _permissions;
    private readonly Func<string, string?>? _model;
    private readonly Func<string?, int>? _maxOutputFor;
    private readonly Func<ReasoningLevel>? _reasoning;
    private readonly Func<int?>? _remainingBudget;

#pragma warning disable S107 // Subagent execution context requires dependencies injected for agent dispatching
    public SubagentTools(IChatClient client, AgentToolRegistry registry, AgentTranscript transcript,
        Func<IReadOnlyList<AgentSubagent>>? subagents, Func<ToolPermissions> permissions,
        Func<string, string?>? model = null, Func<ReasoningLevel>? reasoning = null,
        Func<int?>? remainingBudget = null, Action<string, ChatResponse>? responseObserved = null, Func<string?, int>? maxOutputFor = null)
#pragma warning restore S107
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        ArgumentNullException.ThrowIfNull(transcript);
        _transcript = transcript;
        _subagents = subagents ?? (() => []);
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _model = model;
        _reasoning = reasoning;
        _remainingBudget = remainingBudget;
        _maxOutputFor = maxOutputFor;
        _client = client;
        _responseObserved = responseObserved;
        Function = AIFunctionFactory.Create(DelegateTask, ToolName);
    }

    public string? Expansions { get; set; }

    public AgentMemoryStore? Memory { get; set; }

    public AIFunction Function { get; }

    public IReadOnlyList<AgentSubagent> Subagents => _subagents() ?? [];

    /// <summary>delegate_task 可派的子代理：不含唯讀的（它們走背景工具），也不含在目前權限下拿不到工具的，免得白白委派一次。</summary>
    public IReadOnlyList<AgentSubagent> Available(ToolPermissions permissions)
    {
        if (permissions.Hidden.Contains(ToolName)) return [];
        return [.. Subagents.Where(s => s != null && !s.ReadOnly && HasTools(permissions, s))];
    }

    private bool HasTools(ToolPermissions permissions, AgentSubagent subagent) =>
        _registry.SelectForSubagent(permissions, subagent.Categories, subagent.ReadOnly).Count > 0;

    private CancellationTokenSource _backgroundStop = new();

#pragma warning disable MAAI001 // AF 1.28 將背景代理標記為評估中；已鎖定相依版本並以回歸測試保護。
    /// <summary>依當下權限建子代理；任務狀態存在 session 裡，每句換新的 provider 不影響進行中的任務。</summary>
    public BackgroundAgentsProvider? CreateBackgroundProvider(ToolPermissions permissions)
    {
        if (!permissions.Allows(ToolCategory.Agents, BackgroundStartToolName)) return null;
        List<AIAgent> agents = [];
        foreach (AgentSubagent subagent in Subagents)
        {
            if (subagent == null || !subagent.ReadOnly) continue;
            IList<AITool> tools = _registry.SelectForSubagent(permissions, subagent.Categories, readOnly: true);
            if (tools.Count > 0) agents.Add(CreateBackgroundAgent(subagent, tools));
        }
        if (agents.Count == 0) return null;
        return new BackgroundAgentsProvider(
            agents,
            new BackgroundAgentsProviderOptions { Instructions = BackgroundInstructions, WaitTimeout = BackgroundWaitTimeout });
    }
#pragma warning restore MAAI001

    /// <summary>
    /// 背景任務不跨指令：指令結束（含玩家停止）時取消還在跑的，免得它們在指令之間繼續呼叫模型。
    /// 不用 AF 的 ReleaseSessionAsync：它會讓這個 session 之後再也開不了背景任務，而主 session 跨指令沿用。
    /// </summary>
    public void CancelBackground()
    {
        // 不 Dispose：已開跑的任務可能還在讀舊來源的 Token。
        Interlocked.Exchange(ref _backgroundStop, new CancellationTokenSource()).Cancel();
    }

    internal AIAgent CreateBackgroundAgent(AgentSubagent subagent, IList<AITool> tools)
    {
        string? model = _model?.Invoke(subagent.Name);
        ReasoningLevel reasoning = subagent.Reasoning ?? _reasoning?.Invoke() ?? ReasoningLevel.Auto;
        RimLLMChatOptions options = CreateOptions(subagent, tools, model, reasoning);
        options.Instructions = BuildPrompt(subagent, Expansions, MemoryPromptFor(tools));
        IChatClient client = _responseObserved == null ? _client : new ObservingChatClient(_client, r => _responseObserved(subagent.Name, r));
        var agent = new ChatClientAgent(client.AsMainThreadFunctionInvokingClient(MaxSteps), new ChatClientAgentOptions
        {
            Name = subagent.Name,
            Description = subagent.Description,
            ChatOptions = options,
            UseProvidedChatClientAsIs = true
        });
        // 建立時就取這句的權杖：AF 以 Task.Run 開跑（Microsoft.Agents.AI 1.28 BackgroundAgentsProvider.StartTrackedRun），
        // 開跑前指令可能已結束並換上下一句的權杖。provider 每句在 BuildRunOptionsAsync 重建，所以拿到的一定是當句的。
        CancellationToken stop = Volatile.Read(ref _backgroundStop).Token;
        return new BackgroundSubagent(agent, subagent.Name, _transcript, stop);
    }

    private RimLLMChatOptions CreateOptions(AgentSubagent subagent, IList<AITool> tools, string? model, ReasoningLevel reasoning)
    {
        // 每份工具一份輸出儲存：平行任務的 out_N 不會互相覆蓋，也看不到主 Agent 的輸出。
        var outputStore = new ToolOutputStore();
        List<AITool> scoped = [.. tools.Select(t => (AITool)new SubagentScopedFunction((AIFunction)t, _transcript, subagent.Name, outputStore))];
        int outputBudget = _maxOutputFor?.Invoke(model) ?? ColonyAgentSession.DefaultMaxOutputTokens;
        var options = new RimLLMChatOptions
        {
            Tools = scoped,
            ToolMode = ChatToolMode.Auto,
            Temperature = ColonyAgentSession.Temperature,
            MaxOutputTokens = outputBudget
        };
        ModelSlots.Apply(options, model, reasoning);
        // 思考下限不能蓋過模型上限或視窗預留量，超過會被拒絕或擠爆視窗。
        options.MaxOutputTokens = Math.Min(options.MaxOutputTokens ?? outputBudget, outputBudget);
        return options;
    }

    public static string Instructions(IReadOnlyList<AgentSubagent>? subagents)
    {
        if (subagents == null || subagents.Count == 0) return string.Empty;
        var sb = new StringBuilder("Subagents (hand self-contained work to them with " + ToolName +
            "; each task runs in a fresh context with the subagent's own tools and model, and only its report comes back):");
        foreach (AgentSubagent subagent in subagents)
        {
            if (subagent == null) continue;
            sb.Append("\n- ").Append(subagent.Name);
            if (!string.IsNullOrWhiteSpace(subagent.Description)) sb.Append(": ").Append(subagent.Description.Trim());
        }
        return sb.ToString();
    }

    [Description("Delegates one or more self-contained tasks to a subagent listed in your instructions. " +
        "Each task runs in a fresh context: the subagent cannot see this conversation, so write every task as a complete brief " +
        "(goal, relevant names and places, what to report back). Only the subagent's final report returns to you. " +
        "Tasks run one after another. At most 4 tasks per call.")]
    public async Task<string> DelegateTask(
        [Description("Subagent name exactly as listed in your instructions.")] string agent,
        [Description("Task briefs, one per independent piece of work.")] string[] tasks,
        CancellationToken cancellationToken = default)
    {
        string wanted = (agent ?? string.Empty).Trim();
        AgentSubagent? subagent = Subagents.FirstOrDefault(s =>
            s != null && string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
        List<string> briefs = [.. (tasks ?? [])
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim())];

        var entry = new TranscriptEntry
        {
            Kind = TranscriptKind.Tool,
            ToolName = ToolName,
            ToolCategory = ToolCategory.Agents,
            ToolRisk = subagent != null && subagent.ReadOnly ? ToolRisk.Query : ToolRisk.Safe,
            Arguments = "agent=" + wanted + ", tasks=" + briefs.Count.ToString(CultureInfo.InvariantCulture),
            InstructionId = _transcript.CurrentInstructionId,
            Result = "running…"
        };
        if (subagent == null)
        {
            string names = string.Join(", ", Subagents.Where(s => s != null && !s.ReadOnly).Select(s => s.Name));
            return RecordFailure(entry, ToolText.Error("unknown subagent '" + wanted + "'. Available: " + (names.Length == 0 ? "none" : names) + "."));
        }
        if (subagent.ReadOnly)
        {
            return RecordFailure(entry, ToolText.Error(SubagentPrefix + subagent.Name + " is read-only and runs in the background: use " + BackgroundStartToolName + " instead."));
        }
        string? error = Validate(briefs);
        if (error != null) return RecordFailure(entry, error);

        IList<AITool> tools = _registry.SelectForSubagent(_permissions(), subagent.Categories, subagent.ReadOnly);
        if (tools.Count == 0)
        {
            return RecordFailure(entry, ToolText.Error(SubagentPrefix + subagent.Name + " has no tools allowed under the player's current permissions."));
        }
        // 自主模式的額度用完就不起子代理：它們只會拿到「額度用完」的錯誤，白燒模型呼叫。
        int? remaining = _remainingBudget?.Invoke();
        if (remaining == 0) return RecordFailure(entry, ToolText.Error("autonomous tool budget exhausted."));
        // 先寫一筆「進行中」，子代理的工具紀錄才會排在它後面，玩家看得出是這次委派做的。
        _transcript.Add(entry);

        string? model = _model?.Invoke(subagent.Name);
        ReasoningLevel reasoning = subagent.Reasoning ?? _reasoning?.Invoke() ?? ReasoningLevel.Auto;
        // 每個任務的迴圈不超過剩餘額度：額度共用，超過的迭代只會拿到錯誤。
        int steps = remaining.HasValue ? Math.Clamp(remaining.Value, 1, MaxSteps) : MaxSteps;

        string[] reports;
        try
        {
            reports = await RunAllAsync(subagent, tools, briefs, model, reasoning, steps, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _transcript.UpdateToolResult(entry, "cancelled", failed: true);
            throw;
        }

        string result = ToolOutputLimit.Apply(LoggingAIFunction.NeutralizeTrustedTags(Combine(subagent.Name, reports)), store: _registry.Outputs);
        _transcript.UpdateToolResult(entry, result, reports.All(r => r.StartsWith(ToolText.ErrorPrefix, StringComparison.Ordinal)));
        return result;
    }

    private string RecordFailure(TranscriptEntry entry, string error)
    {
        entry.Result = error;
        entry.Failed = true;
        _transcript.Add(entry);
        return error;
    }

    private async Task<string[]> RunAllAsync(
        AgentSubagent subagent, IList<AITool> tools, List<string> briefs, string? model, ReasoningLevel reasoning,
        int steps, CancellationToken cancellationToken)
    {
        var reports = new string[briefs.Count];
        for (int i = 0; i < briefs.Count; i++)
        {
            reports[i] = await RunOneAsync(subagent, tools, briefs[i], model, reasoning, steps, cancellationToken).ConfigureAwait(false);
        }
        return reports;
    }

    private static string? Validate(List<string> briefs)
    {
        if (briefs.Count == 0) return ToolText.Error("give at least one task brief.");
        if (briefs.Count > MaxTasks) return ToolText.Error("at most " + MaxTasks.ToString(CultureInfo.InvariantCulture) + " tasks per call; split the work into several calls.");
        return null;
    }

    private async Task<string> RunOneAsync(AgentSubagent subagent, IList<AITool> tools, string brief,
        string? model, ReasoningLevel reasoning, int steps, CancellationToken cancellationToken)
    {
        RimLLMChatOptions options = CreateOptions(subagent, tools, model, reasoning);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, BuildPrompt(subagent, Expansions, MemoryPromptFor(tools))),
            new(ChatRole.User, brief)
        };
        try
        {
            string? previousAgent = _transcript.SwapCurrentAgent(subagent.Name);
            ChatResponse response;
            try
            {
                IChatClient client = _responseObserved == null ? _client : new ObservingChatClient(_client, r => _responseObserved(subagent.Name, r));
                response = await client.AsMainThreadFunctionInvokingClient(steps)
                    .GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _transcript.SwapCurrentAgent(previousAgent);
            }
            if (response.WereToolsStripped())
                return ToolText.Error(SubagentPrefix + subagent.Name + " could not use tools because the selected provider does not support tool calling; its report was discarded.");
            string report = ColonyAgentSession.FinalAssistantText(response.Messages, response.Text);
            bool hitStepLimit = ColonyAgentSession.HitStepLimit(response.Messages, steps);
            if (hitStepLimit) report = ColonyAgentSession.StripToolCallMarkup(report);
            if (report.Length == 0) report = "(no report)";
            if (hitStepLimit) report += "\n[stopped at the subagent step limit before finishing]";
            return report;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 一個任務失敗不拖垮同批的其他任務；主 Agent 看得到哪個失敗、為什麼。
            return ToolText.Error(SubagentPrefix + subagent.Name + " failed: " + ex.Message);
        }
    }

    private string? MemoryPromptFor(IList<AITool> tools)
    {
        if (Memory == null || !MemoryTools.HasMemoryTool(tools)) return null;
        return MemoryTools.FormatPrompt(Memory.Index);
    }

    internal static string BuildPrompt(AgentSubagent subagent, string? expansions = null, string? memoryPrompt = null)
    {
        return "You are \"" + subagent.Name + "\", a RimAgent subagent in the player's RimWorld colony. " +
            "Complete the delegated brief using your tools and report back to the main agent, matching depth to the task and noting any held, rejected, or blocked steps. " +
            "The main agent's requirements are the sole objective.\n\n" +
            (string.IsNullOrWhiteSpace(expansions) ? string.Empty : expansions.Trim() + "\n\n") +
            subagent.Body +
            (string.IsNullOrWhiteSpace(memoryPrompt) ? string.Empty : "\n\n" + memoryPrompt.Trim());
    }

    private static string Combine(string name, string[] reports)
    {
        if (reports.Length == 1) return "[" + name + "] " + reports[0];
        var sb = new StringBuilder();
        for (int i = 0; i < reports.Length; i++)
        {
            if (i > 0) { sb.Append('\n'); sb.Append('\n'); }
            sb.Append('[').Append(name).Append(" task ").Append(i + 1).Append("] ").Append(reports[i]);
        }
        return sb.ToString();
    }

    private sealed class ObservingChatClient : DelegatingChatClient
    {
        private readonly Action<ChatResponse> _observed;

        public ObservingChatClient(IChatClient inner, Action<ChatResponse> observed) : base(inner)
        {
            _observed = observed;
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            try { _observed(response); }
            catch { /* 選用紀錄失敗不影響模型回覆。 */ }
            return response;
        }
    }

    /// <summary>把玩家停止接進背景任務（AF 只在 ReleaseSessionAsync 時取消），並在它的非同步流程上標記名稱，思考紀錄才分得出是誰的。</summary>
    private sealed class BackgroundSubagent(AIAgent inner, string name, AgentTranscript transcript, CancellationToken stop)
        : DelegatingAIAgent(inner)
    {
        public override string? Name => name;

        protected override async Task<AgentResponse> RunCoreAsync(
            IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop);
            string? previous = transcript.SwapCurrentAgent(name);
            try
            {
                return await base.RunCoreAsync(messages, session, options, linked.Token).ConfigureAwait(false);
            }
            finally
            {
                transcript.SwapCurrentAgent(previous);
            }
        }
    }

    /// <summary>
    /// 在子代理的呼叫流程上標記名稱再交給原工具，行動紀錄才分得出是誰呼叫的。
    /// 標記設在這層的非同步流程裡，由框架派到主線程的每次呼叫各自一份，並行的子代理不會互相覆蓋。
    /// </summary>
    private sealed class SubagentScopedFunction : DelegatingAIFunction
    {
        private readonly AgentTranscript _transcript;
        private readonly string _name;
        private readonly ToolOutputStore _outputs;

        public SubagentScopedFunction(AIFunction inner, AgentTranscript transcript, string name, ToolOutputStore outputs)
            : base(inner)
        {
            _transcript = transcript;
            _name = name;
            _outputs = outputs;
        }

        protected override async ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            string? previous = _transcript.SwapCurrentAgent(_name);
            using IDisposable scope = ToolOutputStore.EnterScope(_outputs);
            try
            {
                // 不加 ConfigureAwait(false)：內層工具的續行要留在主線程。
                return await base.InvokeCoreAsync(arguments, cancellationToken);
            }
            finally
            {
                _transcript.SwapCurrentAgent(previous);
            }
        }
    }
}
