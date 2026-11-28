using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace RimAgent.Tools;

/// <summary>
/// 只取 AF 提供者交出的工具與說明，不把 provider 掛在 agent 上：工具要經過本模組的權限、閘門與行動紀錄。
/// </summary>
internal static class ProviderToolHost
{
    /// <summary>InvokingContext 與技能來源都必須有 agent；這個 agent 只用來取工具，不會送出任何請求。</summary>
    public static AIAgent Agent { get; } = new ChatClientAgent(new NoOpChatClient());

#pragma warning disable MAAI001, VSTHRD002 // VSTHRD002：同步等待的前提見各方法註解
    /// <summary>同步等待：前提是 provider 只回傳工具清單、不 await 需要回到主執行緒的工作；升級 SDK 時要重新確認。</summary>
    public static AIContext Provide(AIContextProvider provider)
    {
        var context = new AIContextProvider.InvokingContext(Agent, session: null, new AIContext());
        return provider.InvokingAsync(context).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>同步等待：AF 1.28 的 AgentFileSkillsSource 只讀檔，回傳的是已完成的 Task。</summary>
    public static IList<AgentSkill> GetSkills(AgentSkillsSource source)
    {
        return source.GetSkillsAsync(new AgentSkillsSourceContext(Agent, session: null)).GetAwaiter().GetResult();
    }
#pragma warning restore MAAI001, VSTHRD002

    /// <summary>極小 stub：只為建立 InvokingContext；任何實際呼叫都代表誤用。</summary>
    private sealed class NoOpChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This client only hosts provider tool creation.");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("This client only hosts provider tool creation.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
