using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace RimAgent.Agent;

public sealed partial class ColonyAgentSession
{
    private static readonly string RecapPrompt = AgentPackLoader.ReadPrompt("Recap.md");
    private static readonly string SuggestionPrompt = AgentPackLoader.ReadPrompt("PromptSuggestion.md");
    private const int MaxSuggestionChars = 120;

    public Func<bool>? RecapEnabled { get; set; }
    public Func<bool>? PromptSuggestionsEnabled { get; set; }

    // 只在建立會話時讀開關：對話中途改系統提示詞會讓前綴快取失效。
    private volatile bool _recapActive;
    private volatile string? _promptSuggestion;

    /// <summary>上一句玩家指令後預測的下一句；新指令開始或清除對話時清空。</summary>
    public string? PromptSuggestion { get => _promptSuggestion; internal set => _promptSuggestion = value; }

    public void DismissPromptSuggestion() => _promptSuggestion = null;

    private string AppendRecapRule(string instructions)
    {
        return _recapActive && RecapPrompt.Length > 0 ? instructions + "\n\n" + RecapPrompt : instructions;
    }

    private string SplitRecap(string reply, out string? recap)
    {
        recap = null;
        return _recapActive ? RunRecap.Split(reply, out recap) : reply;
    }

    private void StartPromptSuggestion(string? reply, bool autonomous, bool goalRun, CancellationToken cancellationToken)
    {
        if (reply == null || autonomous || goalRun || cancellationToken.IsCancellationRequested) return;
        if (PromptSuggestionsEnabled?.Invoke() != true || SuggestionPrompt.Length == 0 || HasPendingConfirmation) return;
        int instructionId = Transcript.CurrentInstructionId;
        bool recapShown = Transcript.Snapshot().Any(e => e.Kind == TranscriptKind.Assistant && e.InstructionId == instructionId && e.Recap != null);
        if (recapShown) return;
        _ = SuggestNextPromptAsync(instructionId);
    }

    private async Task SuggestNextPromptAsync(int instructionId)
    {
        ModelExchange? exchange = _tokenUsage.LastExchange;
        if (exchange == null) return;
        // 照抄主模型最後一次請求（系統提示、工具、歷史）再接一句，前綴快取才命中；工具定義留著，回了工具呼叫就當沒有建議。
        List<ChatMessage> messages = [.. exchange.Sent, .. exchange.Response.Messages, new ChatMessage(ChatRole.User, SuggestionPrompt)];
        try
        {
            ChatResponse response = await _suggester.GetResponseAsync(messages, exchange.Options?.Clone()).ConfigureAwait(false);
            string? suggestion = CleanSuggestion(response.Text);
            if (suggestion != null && Transcript.CurrentInstructionId == instructionId && !IsBusy) _promptSuggestion = suggestion;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 建議可有可無，失敗不打擾玩家。
        }
    }

    internal static string? CleanSuggestion(string? text)
    {
        string line = (text ?? string.Empty).Trim().Split('\n')[0].Trim().Trim('"', '「', '」', '“', '”', '\'', '`').Trim();
        if (line.Length == 0 || line.Length > MaxSuggestionChars || string.Equals(line, "NONE", StringComparison.OrdinalIgnoreCase)) return null;
        return line;
    }
}
