using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

/// <summary>
/// 上下文壓縮測試：自動折疊的觸發條件（純邏輯）與手動 /compact（假 client + 真 AF 策略）。
/// </summary>
[TestFixture]
public class CompactionTests
{
    private FakeGameWorld _world;
    private ScriptedChatClient _client;
    private ToolPermissions _permissions;
    private static readonly string[] _modelNames = ["p:preferred", "p:backup", "p:unknown"];

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
        _client = new ScriptedChatClient();
        _permissions = ToolPermissions.For(ToolCategory.Observe, ToolCategory.Work);
    }

#pragma warning disable MAAI001 // AF 1.21 壓縮 API 評估中；測試直接覆蓋觸發條件。
    [Test]
    public void AutoCompactDefaultsToEnabledAtDefaultPercent()
    {
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        Assert.That(session.AutoCompactEnabled, Is.True);
        Assert.That(session.AutoCompactThreshold, Is.EqualTo(RimAgentSettings.DefaultAutoCompactThreshold));
    }

    [Test]
    public void SyncAutoCompactUpdatesBothAndStatusReflectsHistory()
    {
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8,
            contextWindowLookup: _ => 10000) { PreferredModel = "Test:model" };
        session.SyncAutoCompact(enabled: false, 20);

        Assert.That(session.AutoCompactEnabled, Is.False);
        Assert.That(session.AutoCompactThreshold, Is.EqualTo(20));
        ColonyAgentSession.ContextStatus empty = session.GetContextStatus();
        Assert.That(empty.Messages, Is.EqualTo(0));
        Assert.That(empty.Threshold, Is.EqualTo(20));
        Assert.That(empty.ContextWindow, Is.EqualTo(10000));
        Assert.That(empty.UsageFraction, Is.Null);
    }

    [Test]
    public void ContextWindowUsesSmallestKnownCandidate()
    {
        var windows = new Dictionary<string, int?> { ["p:preferred"] = 128000, ["p:backup"] = 16000, ["p:unknown"] = null };
        int? result = ColonyAgentSession.MinimumKnownContextWindow(
            _modelNames, model => windows[model]);
        Assert.That(result, Is.EqualTo(16000));
    }

    [Test]
    public async Task ContextStatusCountsHistory()
    {
        _client.Reply("ok");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        await session.SendAsync("hello");

        ColonyAgentSession.ContextStatus status = session.GetContextStatus();
        Assert.That(status.Messages, Is.EqualTo(session.History.Count).And.GreaterThan(0));
        Assert.That(status.UsageFraction, Is.Null);
        Assert.That(status.LastInputTokens, Is.Null, "供應商未回報時不得把訊息數當 token");
    }

    [Test]
    public async Task ContextStatusUsesProviderInputTokensAndClearsWithSession()
    {
        _client.ReplyWithUsage("ok", 12345).Reply("usage omitted");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8,
            contextWindowLookup: _ => 20000) { PreferredModel = "Test:model" };

        await session.SendAsync("hello");

        Assert.That(session.GetContextStatus().LastInputTokens, Is.EqualTo(12345));
        Assert.That(session.GetContextStatus().UsageFraction, Is.EqualTo(12345.0 / 20000));
        await session.SendAsync("again");
        Assert.That(session.GetContextStatus().LastInputTokens, Is.Null, "下一次未回報用量時不可沿用舊數字");
        session.Clear();
        Assert.That(session.GetContextStatus().LastInputTokens, Is.Null);
    }

    /// <summary>
    /// 行為測試：同樣的長對話，開關開啟時送給模型的歷史含折疊標記且舊工具結果被收起；
    /// 關閉時舊工具結果全文仍在。直接覆蓋 trigger 接線與開關語意。
    /// </summary>
    [Test]
    public async Task AutoFoldAppliesOnlyWhenEnabled([Values(true, false)] bool enabled)
    {
        _client.CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" }).Reply("done 1")
               .CallTool("set_work_priorities", new { assignments = "Ali:doctor=2" }).Reply("done 2")
               .CallTool("set_work_priorities", new { assignments = "Ali:doctor=3" }).Reply("done 3")
               .CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" }).Reply("done 4")
               .Reply("hello back");
        // 視窗夠大、門檻壓到 1%：只觸發折疊，不碰到截斷防線。
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8,
            contextWindowLookup: _ => 2000) { PreferredModel = "Test:model" };
        session.SyncAutoCompact(enabled, 1);
        await session.SendAsync("set doctor 1");
        await session.SendAsync("set doctor 2");
        await session.SendAsync("set doctor 3");
        await session.SendAsync("set doctor 1");
        await session.SendAsync("hello");

        IList<ChatMessage> lastRequest = _client.ReceivedMessages[^1];
        string forwarded = string.Join('\n', lastRequest.Select(m => m.Text ?? string.Empty));
        // 工具結果住在 FunctionResultContent 裡（.Text 看不到），用數量判斷是否被折疊；
        // 折疊後的摘要是 assistant 文字，內含 "[Tool Calls]" 標記。
        int resultCount = lastRequest.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();
        if (enabled)
        {
            Assert.That(forwarded, Does.Contain("[Tool Calls]"), "舊工具輸出應被折成摘要");
            Assert.That(resultCount, Is.LessThan(4), "較舊的工具結果不應再以全文出現");
        }
        else
        {
            Assert.That(forwarded, Does.Not.Contain("[Tool Calls]"), "關閉時不應折疊");
            Assert.That(resultCount, Is.EqualTo(4), "關閉時歷史應全文保留");
        }
    }

    /// <summary>折疊只收工具結果；長篇文字回覆把請求撐到視窗上限時，要從最舊的訊息組截掉，否則供應商會拒收。</summary>
    [Test]
    public async Task OldestMessagesAreTruncatedWhenFoldingCannotFitTheWindow([Values(true, false)] bool enabled)
    {
        string essay = new('x', 400);
        string[] instructions = ["alpha", "bravo", "charlie", "delta", "echo", "foxtrot"];
        foreach (string _ in instructions) _client.Reply(essay);
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8,
            contextWindowLookup: _ => 200) { PreferredModel = "Test:model" };
        session.AutoCompactEnabled = enabled;
        foreach (string text in instructions) await session.SendAsync(text);

        string forwarded = string.Join('\n', _client.ReceivedMessages[^1].Select(m => m.Text ?? string.Empty));
        Assert.That(forwarded, Does.Contain("foxtrot"));
        if (enabled) Assert.That(forwarded, Does.Not.Contain("alpha"), "最舊的訊息組應被截掉");
        else Assert.That(forwarded, Does.Contain("alpha"), "關閉自動壓縮時不截");
    }
#pragma warning restore MAAI001

    /// <summary>
    /// 存量上限超過 120 則時先以摘要模型壓縮前段，保留尾端 ≤60 則（從玩家訊息開始）；摘要失敗時安全退回硬裁。
    /// </summary>
    [Test]
    public async Task StoredHistoryIsTrimmedOnUserBoundaryPastTwiceTheLimit()
    {
        for (int i = 0; i < 31; i++)
        {
            _client.CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" }).Reply("done " + i.ToString(CultureInfo.InvariantCulture));
        }
        // 第 31 句觸發存量壓縮時讓摘要失敗，驗證退回使用者邊界硬裁。
        _client.Throw(new InvalidOperationException("summarizer down"));
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        // 每句 4 則；30 句 120 則還不裁。
        for (int i = 0; i < 30; i++) await session.SendAsync("set doctor " + i.ToString(CultureInfo.InvariantCulture));
        Assert.That(session.History.Count, Is.EqualTo(120));

        await session.SendAsync("set doctor 30");

        IReadOnlyList<ChatMessage> history = session.History;
        Assert.That(history.Count, Is.LessThanOrEqualTo(60));
        Assert.That(history[0].Role, Is.EqualTo(ChatRole.User), "裁切只能落在玩家訊息上");
        Assert.That(history[0].Text, Is.EqualTo("set doctor 16"));
        Assert.That(history[^1].Text, Is.EqualTo("done 30"));
    }

    [Test]
    public async Task StoredHistorySummarizesPrefixBeforeTrimmingPastTwiceTheLimit()
    {
        for (int i = 0; i < 31; i++)
        {
            _client.CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" }).Reply("done " + i.ToString(CultureInfo.InvariantCulture));
        }
        _client.Reply("Earlier turns summary: Ali doctor priority tuned.");
        ColonyAgentSession session = new(_client, _world, () => _permissions, new ColonyAgentSessionOptions
        {
            MaxSteps = 8,
            CompactionPrompt = () => "RIMWORLD_ANCHOR_SUMMARY_PROMPT"
        });
        for (int i = 0; i < 30; i++) await session.SendAsync("set doctor " + i.ToString(CultureInfo.InvariantCulture));

        await session.SendAsync("set doctor 30");

        IReadOnlyList<ChatMessage> history = session.History;
        Assert.That(history.Count, Is.LessThanOrEqualTo(62));
        Assert.That(history[0].Text, Does.Contain("Earlier turns summary: Ali doctor priority tuned."));
        Assert.That(history.Any(m => m.Role == ChatRole.User && m.Text == "set doctor 16"), Is.True);
        Assert.That(history[^1].Text, Is.EqualTo("done 30"));
    }

    [Test]
    public void SliceNewMessagesIgnoresLeadingSystemMessages()
    {
        var oldUser = new ChatMessage(ChatRole.User, "old");
        var oldReply = new ChatMessage(ChatRole.Assistant, "done");
        var newUser = new ChatMessage(ChatRole.User, "new");
        var newTool = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "ok")]);
        ChatMessage[] sent = [new(ChatRole.System, "sys"), new(ChatRole.User, "old"), new(ChatRole.Assistant, "done"), newUser, newTool];

        List<ChatMessage> tail = ColonyAgentSession.SliceNewMessages(sent, [oldUser, oldReply]);

        Assert.That(tail, Has.Count.EqualTo(2));
        Assert.That(tail[0].Text, Is.EqualTo("new"));
        Assert.That(tail[1].Role, Is.EqualTo(ChatRole.Tool));
    }

    [Test]
    public async Task StoredHistoryIsKeptWhenAutoCompactIsOff()
    {
        for (int i = 0; i < 12; i++) _client.Reply("ok " + i.ToString(CultureInfo.InvariantCulture));
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        session.SyncAutoCompact(enabled: false, 5);

        for (int i = 0; i < 12; i++) await session.SendAsync("instruction " + i.ToString(CultureInfo.InvariantCulture));

        Assert.That(session.History.Count, Is.EqualTo(24), "關閉自動壓縮時不動存量歷史");
    }

    [Test]
    public async Task SaveSnapshotOmitsCompactionGroupCopy()
    {
        for (int i = 0; i < 8; i++)
        {
            _client.CallTool("set_work_priorities", new { assignments = "Ali:doctor=1" }).Reply("done " + i.ToString(CultureInfo.InvariantCulture));
        }
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        session.AutoCompactThreshold = 75;
        for (int i = 0; i < 4; i++) await session.SendAsync("set doctor " + i.ToString(CultureInfo.InvariantCulture));

        string saved = session.SerializeForSave();

        Assert.That(saved, Does.Contain("set doctor 3"));
        // 壓縮器的狀態鍵預設是策略型別名。
        Assert.That(saved, Does.Not.Contain("ToolResultCompactionStrategy"), "壓縮器的分組快取是整段歷史的複本，不該進存檔");
    }

    [Test]
    public async Task SerializeForSaveKeepsRestoredHistoryBeforeFirstInstruction()
    {
        _client.Reply("ok");
        ColonyAgentSession original = new(_client, _world, () => _permissions, 8);
        await original.SendAsync("remember the granary");
        string saved = original.SerializeForSave();
        Assert.That(saved, Does.Contain("remember the granary"));

        ColonyAgentSession loaded = new(_client, _world, () => _permissions, 8);
        loaded.RestoreSerializedSession(saved);

        Assert.That(loaded.SerializeForSave(), Is.EqualTo(saved), "讀檔後還沒送指令就存檔，舊歷史不能丟");
    }

    [Test]
    public async Task SerializeForSaveWhileBusyReturnsLastCompletedHistory()
    {
        var client = new ReplyThenGateChatClient("first done");
        ColonyAgentSession session = new(client, _world, () => _permissions, 8);
        await session.SendAsync("first instruction");

        Task<string> running = session.SendAsync("second instruction");
        Assert.That(session.IsBusy, Is.True);
        string saved = session.SerializeForSave();

        Assert.That(saved, Does.Contain("first instruction").And.Contain("first done"), "忙碌中存檔要拿到上一句為止的歷史");
        client.Release("second done");
        await running;
        Assert.That(session.SerializeForSave(), Does.Contain("second done"));
    }

    [Test]
    public async Task RejectedBusyMessageDoesNotInvokeAcceptedCallback()
    {
        var client = new GateChatClient();
        var session = new ColonyAgentSession(client, _world, () => _permissions, 8);
        int accepted = 0;

        Task<string> running = session.SendAsync("第一則對話", onAccepted: () => accepted++);
        Assert.That(accepted, Is.EqualTo(1));

        await Assert.ThrowsAsync<AgentBusyException>(async () =>
            await session.SendAsync("忙碌時的對話", onAccepted: () => accepted++));
        Assert.That(accepted, Is.EqualTo(1));

        client.Release("完成");
        await running;
    }

    [Test]
    public async Task CompactWithEmptyHistoryReturnsNullAndNotices()
    {
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);

        string result = await session.CompactAsync();

        Assert.That(result, Is.Null);
        TranscriptEntry notice = session.Transcript.Snapshot()[^1];
        Assert.That(notice.Kind, Is.EqualTo(TranscriptKind.Notice));
        Assert.That(notice.Text, Does.Contain("Nothing to compact"));
        Assert.That(session.IsBusy, Is.False);
    }

    [Test]
    public async Task CompactSummarizesOldHistoryAndKeepsLog()
    {
        for (int i = 0; i < 6; i++) _client.Reply("ok " + i.ToString(CultureInfo.InvariantCulture));
        _client.Reply("Summary of the colony so far.");
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        for (int i = 0; i < 6; i++) await session.SendAsync("instruction " + i.ToString(CultureInfo.InvariantCulture));
        int before = session.History.Count;
        Assert.That(before, Is.GreaterThan(8), "歷史要夠長，摘要才有東西可折");

        string result = await session.CompactAsync();

        IReadOnlyList<ChatMessage> after = session.History;
        Assert.That(after.Count, Is.LessThan(before));
        Assert.That(after.Any(m => m.Text != null && m.Text.Contains("Summary of the colony so far.", StringComparison.Ordinal)), Is.True);
        Assert.That(result, Does.Contain(before.ToString(CultureInfo.InvariantCulture) + " -> " + after.Count.ToString(CultureInfo.InvariantCulture)));
        TranscriptEntry notice = session.Transcript.Snapshot()[^1];
        Assert.That(notice.Kind, Is.EqualTo(TranscriptKind.Notice));
        // 可見對話紀錄不受影響：6 句指令的 User 條目都在。
        Assert.That(session.Transcript.Snapshot().Count(e => e.Kind == TranscriptKind.User), Is.EqualTo(6));
        Assert.That(session.IsBusy, Is.False);
    }

    [Test]
    public async Task CompactUsesCustomCompactionPromptWhenProvided()
    {
        for (int i = 0; i < 6; i++) _client.Reply("ok " + i.ToString(CultureInfo.InvariantCulture));
        _client.Reply("Structured RimWorld summary.");
        const string customPrompt = "CUSTOM_RIMWORLD_COMPACTION_ANCHORS";
        ColonyAgentSession session = new(_client, _world, () => _permissions, new ColonyAgentSessionOptions
        {
            MaxSteps = 8,
            CompactionPrompt = () => customPrompt
        });
        for (int i = 0; i < 6; i++) await session.SendAsync("instruction " + i.ToString(CultureInfo.InvariantCulture));

        await session.CompactAsync();

        string summarizerPrompt = string.Join('\n', _client.ReceivedMessages[^1].Select(m => m.Text ?? string.Empty));
        Assert.That(summarizerPrompt, Does.Contain(customPrompt));
    }

    [Test]
    public async Task CompactFailureKeepsHistoryAndLogsNotice()
    {
        // 歷史要夠長（超過保留下限），策略才會真的呼叫摘要 client 並觸發 Throw；
        // AF 策略吞掉摘要例外並原樣回傳，Compact 以「一則沒少」認出並誠實回報。
        for (int i = 0; i < 6; i++) _client.Reply("ok " + i.ToString(CultureInfo.InvariantCulture));
        _client.Throw(new InvalidOperationException("summarizer down"));
        ColonyAgentSession session = new(_client, _world, () => _permissions, 8);
        for (int i = 0; i < 6; i++) await session.SendAsync("instruction " + i.ToString(CultureInfo.InvariantCulture));
        int before = session.History.Count;
        Assert.That(before, Is.GreaterThan(8));
        int callsBefore = _client.CallCount;

        string result = await session.CompactAsync();

        Assert.That(_client.CallCount, Is.EqualTo(callsBefore + 1), "壓縮應呼叫摘要 client 一次");
        Assert.That(result, Is.Null);
        Assert.That(session.History.Count, Is.EqualTo(before), "失敗時歷史保持不變");
        TranscriptEntry notice = session.Transcript.Snapshot()[^1];
        Assert.That(notice.Kind, Is.EqualTo(TranscriptKind.Notice));
        Assert.That(notice.Text, Does.Contain("No compaction").And.Contain("summarizer failed"));
        Assert.That(session.IsBusy, Is.False);
    }

    [Test]
    public async Task CompactWhileBusyThrows()
    {
        var gate = new GateChatClient();
        ColonyAgentSession session = new(gate, _world, () => _permissions, 8);
        Task<string> running = session.SendAsync("hello");
        Assert.That(session.IsBusy, Is.True);

        await Assert.ThrowsAsync<AgentBusyException>(() => session.CompactAsync());

        gate.Release("done");
        Assert.That(await running, Is.EqualTo("done"));
        Assert.That(session.IsBusy, Is.False);
    }

    /// <summary>卡住不回的假 client：Release 之前 GetResponseAsync 永不完成，用來佔住 busy 旗標。</summary>
    private sealed class GateChatClient : IChatClient
    {
        private readonly TaskCompletionSource<ChatResponse> _gate = new();

        public void Release(string text)
        {
            _gate.TrySetResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            return _gate.Task;
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("RimAgent does not stream.");
        }

        public object GetService(Type serviceType, object serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }

    /// <summary>第一次呼叫立即回覆，之後卡住直到 Release：用來在已有歷史時佔住 busy 旗標。</summary>
    private sealed class ReplyThenGateChatClient : IChatClient
    {
        private readonly string _firstReply;
        private readonly TaskCompletionSource<ChatResponse> _gate = new();
        private int _calls;

        public ReplyThenGateChatClient(string firstReply)
        {
            _firstReply = firstReply;
        }

        public void Release(string text)
        {
            _gate.TrySetResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, text)));
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            return Interlocked.Increment(ref _calls) == 1
                ? Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, _firstReply)))
                : _gate.Task;
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("RimAgent does not stream.");
        }

        public object GetService(Type serviceType, object serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}
