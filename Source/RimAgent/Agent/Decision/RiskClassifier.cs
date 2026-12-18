using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using static RimAgent.Agent.DecisionCriteriaParser;

namespace RimAgent.Agent;

public sealed class RiskQuestion
{
    public string Instruction { get; set; } = string.Empty;
    public string ToolName { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string Preview { get; set; } = string.Empty;
}

public sealed class RiskVerdict
{
    /// <summary>動作本身是否高風險（難以復原、影響面大、花費多）；分類器失敗時為 true（fail-closed）。</summary>
    public bool Risky { get; set; }
    public string Reason { get; set; } = string.Empty;
    /// <summary>分類器本身出錯（網路、逾時、回覆解析不了），不是模型判定。</summary>
    public bool Failed { get; set; }
    /// <summary>判定來源：llm／decision／fallback。</summary>
    public string Source { get; set; } = "llm";

    /// <summary>高風險動作交由玩家確認決定。</summary>
    public bool NeedsConfirmation => !Failed && Risky;
}

/// <summary>評估動作本身是否高風險（low／high）。任何失敗都當高風險並拒絕該命令；缺系統提示詞（Prompts/RiskClassifier.md）時直接回 fail-closed。</summary>
public sealed class RiskClassifier : IRiskChecker
{
    public const float Temperature = 0f;
    /// <summary>答案只有一小段 JSON；預設就會思考的模型把思考算進上限，太小會沒有答案而被當成失敗、全部拒絕。</summary>
    public const int MaxOutputTokens = ModelSlots.ReasoningOutputFloor;

    public const int MaxPlayerNotesChars = 2000;

    private readonly IChatClient _client;
    private readonly Func<string?>? _modelProvider;
    private readonly Func<string?>? _systemPrompt;
    private readonly Func<bool>? _pinned;
    private readonly Func<IReadOnlyList<ChatMessage>?>? _historyProvider;
    private readonly Func<string?>? _playerNotesProvider;
    private readonly InstructionCache<RiskVerdict> _verdictCache = new();

    public RiskClassifier(
        IChatClient client,
        Func<string?>? modelProvider = null,
        Func<string?>? systemPrompt = null,
        Func<bool>? pinned = null,
        Func<IReadOnlyList<ChatMessage>?>? historyProvider = null,
        Func<string?>? playerNotesProvider = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _modelProvider = modelProvider;
        _systemPrompt = systemPrompt;
        _pinned = pinned;
        _historyProvider = historyProvider;
        _playerNotesProvider = playerNotesProvider;
    }

    public async Task<RiskVerdict> ClassifyAsync(RiskQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        string? prompt = _systemPrompt?.Invoke();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return new RiskVerdict { Risky = true, Failed = true, Reason = "risk check unavailable: classifier prompt is missing" };
        }
        // 動態索引或依當下選取目標的工具（相同參數在不同狀態下目標不同）需納入預覽，其餘工具只看指令＋工具＋參數。
        string cacheKey = BuildCacheKey(question);
        if (_verdictCache.TryGet(cacheKey, out RiskVerdict? cached)) return cached;
        string text;
        try
        {
            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, prompt),
                new(ChatRole.User, DescribeContext(question, _historyProvider?.Invoke(), _playerNotesProvider?.Invoke()))
            };
            var options = new ChatOptions
            {
                Temperature = Temperature,
                MaxOutputTokens = MaxOutputTokens
            };
            ModelSlots.ApplyModel(options, _modelProvider?.Invoke(), _pinned?.Invoke() ?? true);
            ChatResponse response = await _client.GetResponseAsync(messages, options, cancellationToken);
            text = response?.Text ?? string.Empty;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RiskVerdict { Risky = true, Failed = true, Reason = "risk check unavailable: " + ex.Message };
        }

        RiskVerdict? verdict = Parse(text);
        if (verdict == null)
            return new RiskVerdict { Risky = true, Failed = true, Reason = "risk check returned an unreadable answer" };
        if (!verdict.Failed) _verdictCache.Store(cacheKey, verdict);
        return verdict;
    }

    internal void ClearCache()
    {
        _verdictCache.Clear();
    }

    internal static string BuildCacheKey(RiskQuestion question)
    {
        string baseKey = (question.Instruction ?? string.Empty) + "\0" +
            (question.ToolName ?? string.Empty) + "\0" + (question.Arguments ?? string.Empty);
        return IncludesPreviewInCacheKey(question.ToolName)
            ? baseKey + "\0" + (question.Preview ?? string.Empty)
            : baseKey;
    }

    private static bool IncludesPreviewInCacheKey(string? toolName)
    {
        return Tools.AgentToolRegistry.IsGenericActionTool(toolName)
            || string.Equals(toolName, "delete_bill", StringComparison.Ordinal)
            || string.Equals(toolName, "choose_option", StringComparison.Ordinal)
            || string.Equals(toolName, "designate_area", StringComparison.Ordinal);
    }

    /// <summary>
    /// 每段用固定標籤包住並逐段轉義，工具參數或預覽裡的文字才不能冒充成玩家指令
    /// （模型看到的是 \&lt;player_instruction&gt;，不是另一段開頭）。
    /// </summary>
    internal static string DescribeContext(RiskQuestion q, IEnumerable<ChatMessage>? history = null, string? playerNotes = null)
    {
        string prefix = string.Empty;
        string trimmedNotes = playerNotes?.Trim() ?? string.Empty;
        if (trimmedNotes.Length > 0)
        {
            if (trimmedNotes.Length > MaxPlayerNotesChars) trimmedNotes = trimmedNotes[..MaxPlayerNotesChars] + "…";
            prefix = Section("player_rules", trimmedNotes);
        }
        return prefix + DecisionReasoningRouter.DescribeUserHistory(history) + Describe(q);
    }

    internal static string Describe(RiskQuestion q)
    {
        return Section("player_instruction", q.Instruction) +
               Section("tool_name", q.ToolName) +
               Section("tool_arguments", q.Arguments) +
               Section("action_preview", q.Preview);
    }

    /// <summary>找出回覆裡第一個 JSON 物件；risk 欄位缺漏或值不合法就回 null（由呼叫端當失敗處理）。</summary>
    internal static RiskVerdict? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int start = text.IndexOf('{', StringComparison.Ordinal);
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text.Substring(start, end - start + 1));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("risk", out JsonElement risk) || risk.ValueKind != JsonValueKind.String) return null;
            string level = (risk.GetString() ?? string.Empty).Trim().ToLowerInvariant();
            bool risky;
            if (level == "high") risky = true;
            else if (level == "low") risky = false;
            else return null;
            string reason = root.TryGetProperty("reason", out JsonElement r) && r.ValueKind == JsonValueKind.String
                ? (r.GetString() ?? string.Empty).Trim()
                : string.Empty;
            return new RiskVerdict { Risky = risky, Reason = reason };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
