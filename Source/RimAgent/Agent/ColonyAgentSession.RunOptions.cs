using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Mcp;
using RimAgent.Tools;
using RimLLM;

namespace RimAgent.Agent;

public sealed partial class ColonyAgentSession
{
    internal async Task<RimLLMChatOptions> BuildRunOptionsAsync(
        string? text,
        ReasoningLevel? reasoningOverride = null,
        CancellationToken cancellationToken = default)
    {
        ReasoningLevel? effectiveReasoning = reasoningOverride;
        _tokenUsage.ResetModel();

        DecisionRoute? route = null;
        if (ReasoningRouting && !reasoningOverride.HasValue)
        {
            route = await _router.ResolveAsync(text, cancellationToken).ConfigureAwait(false);
            if (route.Reasoning != ReasoningLevel.Auto)
            {
                effectiveReasoning = route.Reasoning;
            }
        }

        WriteRunLog(log => log.AddReasoning(effectiveReasoning ?? Reasoning, route));
        return CreateRunOptions(effectiveReasoning, PreferredModel);
    }

    internal RimLLMChatOptions CreateRunOptions(ReasoningLevel? reasoningOverride = null)
    {
        return CreateRunOptions(reasoningOverride, PreferredModel);
    }

    internal RimLLMChatOptions CreateRunOptions(ReasoningLevel? reasoningOverride, string? modelToUse)
    {
        ToolPermissions permissions = _permissions();
        var toolsList = new List<AITool>(_registry.Select(permissions));
        if (toolsList.Count > 0 && !_mainMenu) toolsList.Add(_scriptRunner);
        IReadOnlyList<AgentSubagent> subagents = permissions.Allows(ToolCategory.Agents)
            ? _subagents.Available(permissions)
            : [];
        if (subagents.Count > 0) toolsList.Add(_subagents.Function);
        _background = permissions.Allows(ToolCategory.Agents) ? _subagents.CreateBackgroundProvider(permissions) : null;
        int outputBudget = MaxOutputFor(modelToUse);
        var options = new RimLLMChatOptions
        {
            Tools = toolsList,
            ToolMode = ChatToolMode.Auto,
            Temperature = Temperature,
            MaxOutputTokens = outputBudget
        };
        ModelSlots.ApplyReasoning(options, reasoningOverride ?? Reasoning);
        // 思考下限不能蓋過模型上限或視窗預留量，超過會被拒絕或擠爆視窗。
        options.MaxOutputTokens = Math.Min(options.MaxOutputTokens ?? outputBudget, outputBudget);
        ModelSlots.ApplyModel(options, modelToUse);
        options.Instructions = ComposeRunInstructions(permissions, subagents);
        return options;
    }

    private string ComposeRunInstructions(ToolPermissions permissions, IReadOnlyList<AgentSubagent> subagents)
    {
        // 提示詞每句現組（agent 層不放 Instructions）：擴充包內容變更後下一句立即生效，不必重建會話。
        string? composed = _instructions?.Invoke();
        // 檔遺失時以一行保底代替，不拿空提示詞燒 API。
        string instructions = AppendRecapRule(string.IsNullOrWhiteSpace(composed) ? AgentPromptComposer.FallbackPreamble : composed);
        if (subagents.Count > 0)
        {
            // 子代理清單只在擴充包變更時改變，放在易變的記憶索引之前，保住前綴快取。
            instructions += "\n\n" + SubagentTools.Instructions(subagents);
        }
        string? lessons = ToolUsage?.LessonsPrompt();
        if (lessons != null)
        {
            // 經驗只在確認或撤下時改變，放在易變的記憶索引之前。
            instructions += "\n\n" + lessons;
        }
        if (permissions.Allows(ToolCategory.Memory))
        {
            // 索引只在寫入或刪除記憶時改變，放在系統提示尾端不會讓每句都失去前綴快取。
            instructions += "\n\n"
                + MemoryTools.FormatPrompt(_memory.Index);
        }
        return instructions;
    }

    /// <summary>迴圈中間的 assistant 訊息可能夾雜「讓我看看…」之類的文字；玩家要的是最後那則。</summary>
    private static string FinalAssistantText(AgentResponse response)
    {
        return FinalAssistantText(response.Messages, response.Text);
    }

    internal static string FinalAssistantText(IEnumerable<ChatMessage>? messages, string? fallback)
    {
        ChatMessage? last = messages?.LastOrDefault(m => m.Role == ChatRole.Assistant && !string.IsNullOrWhiteSpace(m.Text));
        return last != null ? last.Text.Trim() : (fallback ?? string.Empty).Trim();
    }

    /// <summary>回應是否停在工具迴圈的步數上限（最後一輪被 MEAI 拿掉工具強制作答）；不能用 WereToolsStripped，那代表「供應商不支援工具」，和步數無關。</summary>
    internal static bool HitStepLimit(IEnumerable<ChatMessage>? messages, int limit)
    {
        if (limit <= 0 || messages == null) return false;
        int rounds = messages.Count(m => m.Role == ChatRole.Assistant && m.Contents.OfType<FunctionCallContent>().Any());
        return rounds >= limit;
    }

    /// <summary>各家模型把工具呼叫寫成純文字時的開頭標記（Hermes／Qwen、Mistral、Llama）。</summary>
    private static readonly string[] ToolCallMarkers = ["<tool_call", "<function=", "[TOOL_CALLS]", "<|tool_call", "<|python_tag|>"];

    /// <summary>步數用完的最後一輪沒有工具定義，有些模型會把想呼叫的工具寫成純文字；從最早出現的工具呼叫標記起截掉，保留前面的正文（可能是空字串）。</summary>
    internal static string StripToolCallMarkup(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        int cut = text.Length;
        foreach (string marker in ToolCallMarkers)
        {
            int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && index < cut) cut = index;
        }
        Match json = JsonToolCall.Match(text);
        if (json.Success && json.Index < cut) cut = json.Index;
        return cut == text.Length ? text : text.Substring(0, cut).Trim();
    }

    private static bool IsToolsStripped(AgentResponse response)
    {
        return (response.RawRepresentation as ChatResponse)?.WereToolsStripped() == true;
    }

    // 框架包裝例外時只複製狀態碼，旗標留在內層，所以整條鏈都要看。
    private static bool IsBalanceExhausted(Exception? ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is RimLLMException { IsBalanceExhausted: true }) return true;
        }
        return false;
    }

    internal static AgentErrorKind Classify(Exception? ex)
    {
        if (ex is OperationCanceledException) return AgentErrorKind.Cancelled;

        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is not RimLLMException rim) continue;
            switch (rim.Error)
            {
                // 供應商的 429 限流等一下就恢復；餘額用完、402 與框架自己的每日預算（沒有狀態碼）仍要玩家處理。
                case LLMError.QuotaExceeded when rim.HttpStatusCode == 429 && !IsBalanceExhausted(ex):
                    return AgentErrorKind.RateLimited;
                case LLMError.InvalidKey:
                case LLMError.QuotaExceeded:
                case LLMError.ProviderOffline:
                case LLMError.ModelNotFound:
                    return AgentErrorKind.Configuration;
                case LLMError.Timeout:
                case LLMError.RateLimit:
                case LLMError.NetworkError:
                    return AgentErrorKind.Transient;
                case LLMError.ContextWindowExceeded:
                    return AgentErrorKind.ContextTooLong;
                case LLMError.Cancelled:
                    return AgentErrorKind.Cancelled;
                default:
                    // 框架的備援鏈全失敗時外層是 Unknown，真正原因（例如 402 餘額用完）包在內層：往內找。
                    continue;
            }
        }
        return AgentErrorKind.Unknown;
    }

    [GeneratedRegex("\\{\\s*\"name\"\\s*:\\s*\"[^\"]+\"\\s*,\\s*\"(arguments|parameters)\"\\s*:", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex JsonToolCall { get; }
}
