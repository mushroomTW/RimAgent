using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace RimAgent.Agent;

/// <summary>
/// AF 提供者把工具直接交給 agent，不經本模組的行動紀錄與插話；這層把它交出的工具換成包裝過的版本。
/// 目前的提供者每句依權限重建，取不到（null）就整個不提供。
/// </summary>
internal sealed class ToolWrappingContextProvider : AIContextProvider
{
    private readonly Func<AIContextProvider?> _current;
    private readonly Func<AIFunction, AITool> _wrap;
    private readonly IReadOnlyList<string> _stateKeys;

    public ToolWrappingContextProvider(Func<AIContextProvider?> current, Func<AIFunction, AITool> wrap, IReadOnlyList<string> stateKeys)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _wrap = wrap ?? throw new ArgumentNullException(nameof(wrap));
        _stateKeys = stateKeys ?? throw new ArgumentNullException(nameof(stateKeys));
    }

    public override IReadOnlyList<string> StateKeys => _stateKeys;

    protected override async ValueTask<AIContext> InvokingCoreAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        AIContextProvider? current = _current();
        if (current == null) return context.AIContext;
        HashSet<AITool> existing = [.. context.AIContext.Tools ?? []];
        AIContext provided = await current.InvokingAsync(context, cancellationToken).ConfigureAwait(false);
        provided.Tools = [.. (provided.Tools ?? []).Select(t => existing.Contains(t) || t is not AIFunction function ? t : _wrap(function))];
        return provided;
    }

    protected override ValueTask InvokedCoreAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        AIContextProvider? current = _current();
        return current == null ? default : current.InvokedAsync(context, cancellationToken);
    }

    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        return base.GetService(serviceType, serviceKey) ?? _current()?.GetService(serviceType, serviceKey);
    }
}
