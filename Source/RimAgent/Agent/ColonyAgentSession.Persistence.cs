using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Mcp;
using RimAgent.Tools;
using RimLLM_Framework;
using RimLLM_Framework.Api;

namespace RimAgent.Agent;

public sealed partial class ColonyAgentSession
{
    /// <summary>讀檔後還沒送過指令時 AF session 尚未重建，原樣帶回讀進來的內容；其餘情況用上一句指令結束時備妥的快照（忙碌中存檔也拿得到上一句為止的歷史）。</summary>
    public string? SerializeForSave()
    {
        AgentSession? session = Volatile.Read(ref _session);
        if (session == null) return Volatile.Read(ref _serializedSession) ?? Volatile.Read(ref _saveSnapshot);
        string? snapshot = Volatile.Read(ref _saveSnapshot);
        if (snapshot != null || IsBusy) return snapshot;
        // 快照失敗過（見 PrepareSaveSnapshot）才走到這裡：存檔當下同步序列化一次。
        try
        {
            return SerializeSession(session);
        }
        catch (Exception ex)
        {
            // 存檔不能因框架升級或供應商資料不相容而失敗；保留 transcript 作為兜底。
            Verse.Log.Warning("RimAgent: failed to serialize agent session for save: " + ex.Message);
            return null;
        }
    }

    public void RestoreSerializedSession(string? serialized)
    {
        if (IsBusy) throw new InvalidOperationException("Cannot restore while RimAgent is working.");
        string? normalized = string.IsNullOrWhiteSpace(serialized) ? null : serialized;
        Volatile.Write(ref _serializedSession, normalized);
        // 讀進來的內容先當快照：讀檔後第一句還在跑時存檔，也不會漏掉舊歷史。
        Volatile.Write(ref _saveSnapshot, normalized);
        Volatile.Write(ref _session, null);
        _registry.Outputs.Clear();
        UnloadToolPacks();
        Volatile.Write(ref _todoSnapshot, ReadSavedTodos(normalized));
    }

    /// <remarks>AF session 要等讀檔後第一句才重建，側邊欄不能等到那時才顯示存檔裡的待辦；同步等待的前提同 <see cref="SerializeSession"/>。</remarks>
    private IReadOnlyList<TodoSnapshot> ReadSavedTodos(string? serialized)
    {
        if (serialized == null) return [];
        try
        {
            using JsonDocument document = JsonDocument.Parse(serialized);
            #pragma warning disable VSTHRD002 // 呼叫端是同步的讀檔流程，只能同步等待；前提見 SerializeSession 的 remarks
            AgentSession restored = _agent.DeserializeSessionAsync(document.RootElement, jsonSerializerOptions: null, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();
            return [.. _todos.GetAllTodosAsync(restored, CancellationToken.None).GetAwaiter().GetResult()
                .Select(t => new TodoSnapshot(t.Title, t.IsComplete))];
            #pragma warning restore VSTHRD002
        }
        catch (Exception)
        {
            // 還原不了時 RestoreOrCreateSession 會記警告並開新會話，這裡維持空清單即可。
            return [];
        }
    }

    /// <remarks>
    /// 呼叫端是同步的（背景續行上的快照，或快照失敗時主執行緒上的存檔），只能同步等待。前提是 SDK 的序列化不會 await 需要回到
    /// 主執行緒的工作，否則會卡死；升級 Microsoft.Agents.AI 時要重新確認這點。
    /// </remarks>
    private string SerializeSession(AgentSession session)
    {
        #pragma warning disable VSTHRD002 // 呼叫端是同步的，只能同步等待；前提見上方 remarks
        JsonElement document = _agent.SerializeSessionAsync(session, jsonSerializerOptions: null, CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        #pragma warning restore VSTHRD002
        return document.GetRawText();
    }

    /// <summary>分組快取裡是另一份完整歷史，存進檔案只會讓存檔翻倍，所以序列化前裁掉超量的舊歷史並丟掉它；下次請求時壓縮器會從歷史重建。通常在背景續行上呼叫，不佔主線程。</summary>
    private void PrepareSaveSnapshot()
    {
        AgentSession? session = _session;
        if (session == null) return;
        try
        {
            TrimStoredHistory(session);
#pragma warning disable MAAI001 // 同建構式：AF 1.21 壓縮 API 評估中，鎖定版本並以回歸測試保護。
            foreach (string key in _compaction.StateKeys) session.StateBag.TryRemoveValue(key);
#pragma warning restore MAAI001
            Volatile.Write(ref _saveSnapshot, SerializeSession(session));
        }
        catch (Exception ex)
        {
            // 快照失敗不影響這句指令；清掉舊快照，存檔時改走同步序列化。
            // 裁歷史失敗時同步序列化可能照樣成功，所以這裡自己記一次，免得存量上限失效卻沒人知道。
            Volatile.Write(ref _saveSnapshot, null);
            if (_snapshotWarningShown) return;
            _snapshotWarningShown = true;
            Verse.Log.Warning("RimAgent: failed to prepare agent session save snapshot: " + ex.Message);
        }
    }

    private static readonly TimeSpan StoredHistorySummarizeTimeout = TimeSpan.FromSeconds(30);

    private async Task CompactOrTrimStoredHistoryAsync(CancellationToken cancellationToken)
    {
        if (!AutoCompactEnabled || cancellationToken.IsCancellationRequested) return;
        AgentSession? session = _session;
        if (session == null || _agent.ChatHistoryProvider is not InMemoryChatHistoryProvider provider) return;
        List<ChatMessage> messages = provider.GetMessages(session);
        int start = FindUserBoundaryTrimStart(messages, StoredHistoryMessageLimit);
        if (start <= 0) return;

        List<ChatMessage> prefix = messages.GetRange(0, start);
        List<ChatMessage> suffix = messages.GetRange(start, messages.Count - start);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(StoredHistorySummarizeTimeout);
            List<ChatMessage> summary = await SummarizeAsync(prefix, preserveRecentCount: 0, timeoutCts.Token).ConfigureAwait(false);
            if (summary.Count > 0 && summary.Count < prefix.Count)
            {
                provider.SetMessages(session, [.. summary, .. suffix]);
                _tokenUsage.Reset();
                return;
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Verse.Log.Warning("RimAgent: stored-history summarization failed, falling back to trim: " + ex.Message);
        }
        provider.SetMessages(session, suffix);
    }

    /// <summary>自動壓縮開啟時的存量上限：請求端的折疊只縮送出的內容，session 內存的歷史會隨遊戲無限成長並拖慢存讀檔。超過門檻兩倍時從最舊的完整一輪往後裁到門檻以內；只在玩家訊息處下刀，工具呼叫與結果不被拆開，也不留下開頭不是玩家訊息的歷史（部分供應商會拒收）。不用 <c>InMemoryChatHistoryProviderOptions.ChatReducer</c>：MEAI 現成的 <c>MessageCountingChatReducer</c> 會丟掉函式呼叫與結果、也不保證從玩家訊息開頭，且 reducer 建構時固定，無法隨「自動壓縮」設定即時開關。</summary>
    private void TrimStoredHistory(AgentSession session)
    {
        if (!AutoCompactEnabled) return;
        if (_agent.ChatHistoryProvider is not InMemoryChatHistoryProvider provider) return;
        List<ChatMessage> messages = provider.GetMessages(session);
        int start = FindUserBoundaryTrimStart(messages, StoredHistoryMessageLimit);
        if (start <= 0) return;
        provider.SetMessages(session, messages.GetRange(start, messages.Count - start));
    }

    private static int FindUserBoundaryTrimStart(List<ChatMessage> messages, int threshold)
    {
        if (messages.Count <= threshold * 2) return -1;
        int start = -1;
        for (int i = 1; i < messages.Count; i++)
        {
            if (messages[i].Role != ChatRole.User) continue;
            start = i;
            if (messages.Count - i <= threshold) break;
        }
        return start;
    }

    private async Task<AgentSession> RestoreOrCreateSession(CancellationToken cancellationToken)
    {
        string? serialized = Volatile.Read(ref _serializedSession);
        if (!string.IsNullOrWhiteSpace(serialized))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(serialized);
                AgentSession restored = await _agent.DeserializeSessionAsync(document.RootElement, jsonSerializerOptions: null, cancellationToken);
                Volatile.Write(ref _serializedSession, null);
                return restored;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 舊版存檔或 Agent Framework 升級後無法還原時，安全地退回新會話。
                Volatile.Write(ref _serializedSession, null);
                Verse.Log.Warning("RimAgent: failed to restore agent session, starting fresh: " + ex.Message);
            }
        }
        return await _agent.CreateSessionAsync(cancellationToken);
    }
}
