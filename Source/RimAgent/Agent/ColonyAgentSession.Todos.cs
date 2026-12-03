using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Tools;

namespace RimAgent.Agent;

public readonly record struct TodoSnapshot(string Title, bool IsComplete);

public sealed partial class ColonyAgentSession
{
    // AF 1.28 預設每句把待辦摘要當成 user 訊息注入，這則會存進歷史、每句累積一則；模型需要時改用 todos_get_* 查。
    private readonly TodoProvider _todos = new(new TodoProviderOptions { SuppressTodoListMessage = true });
    private IReadOnlyList<TodoSnapshot> _todoSnapshot = [];

    /// <summary>介面每幀讀取；待辦工具執行後與指令結束時更新。</summary>
    public IReadOnlyList<TodoSnapshot> Todos
    {
        get => Volatile.Read(ref _todoSnapshot);
        internal set => Volatile.Write(ref _todoSnapshot, value);
    }

    private ToolWrappingContextProvider CreateTodoContext() => new(() => _todos, WrapTodoTool, _todos.StateKeys);

    private TodoRefreshingFunction WrapTodoTool(AIFunction function)
    {
        var logged = new LoggingAIFunction(function, Transcript, _world, ToolCategory.Observe, ToolRisk.Query, ConfirmGate, classifier: null,
            _registry.Outputs, _interjections, consumesBudget: false, activity: Activity, requiresMap: false);
        return new TodoRefreshingFunction(logged, RefreshTodosAsync);
    }

    private async Task RefreshTodosAsync(CancellationToken cancellationToken)
    {
        AgentSession? session = Volatile.Read(ref _session);
        IReadOnlyList<TodoSnapshot> items = session == null
            ? []
            : [.. (await _todos.GetAllTodosAsync(session, cancellationToken).ConfigureAwait(false)).Select(t => new TodoSnapshot(t.Title, t.IsComplete))];
        Volatile.Write(ref _todoSnapshot, items);
    }

    internal sealed class TodoRefreshingFunction(AIFunction inner, Func<CancellationToken, Task> refresh) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            object? result = await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
            // 待辦已經改了；這時按停止不能把成功的結果換成取消，快照只是讀記憶體裡的狀態。
            await refresh(CancellationToken.None).ConfigureAwait(false);
            return result;
        }
    }
}
