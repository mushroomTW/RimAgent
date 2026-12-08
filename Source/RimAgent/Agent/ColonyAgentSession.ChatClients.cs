using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using RimAgent.Mcp;
using RimAgent.Tools;
using RimLLM_Framework;
using RimLLM_Framework.Api;

namespace RimAgent.Agent;

public sealed partial class ColonyAgentSession
{
    private sealed class TokenTrackingChatClient : DelegatingChatClient
    {
        private readonly Lock _telemetryLock = new();
        private long _lastInputTokens = -1;
        private long? _lastCachedInputTokens;
        private long? _lastOutputTokens;
        private long? _lastElapsedMs;
        private long _sessionCacheableInputTokens;
        private long _sessionCachedInputTokens;
        private long _sessionOutputTokens;
        private long _sessionElapsedMs;
        private string? _lastModel;
        public string? LastModel => Volatile.Read(ref _lastModel);
        public void ResetModel() => Volatile.Write(ref _lastModel, null);
        public Action<ChatResponse, long>? ResponseObserved { get; set; }

        /// <summary>最近一次實際送出的請求與回應；提示建議照抄這份前綴才吃得到快取。</summary>
        public ModelExchange? LastExchange => Volatile.Read(ref _lastExchange);
        private ModelExchange? _lastExchange;

        public TokenTrackingChatClient(IChatClient innerClient) : base(innerClient) { }

        public long? LastInputTokens
        {
            get
            {
                long value = Interlocked.Read(ref _lastInputTokens);
                return value < 0 ? (long?)null : value;
            }
        }

        public ContextMeter Meter { get; } = new();

        public PerformanceTelemetry GetTelemetry()
        {
            long? lastInput = LastInputTokens;
            lock (_telemetryLock)
            {
                return new PerformanceTelemetry
                {
                    LastInputTokens = lastInput,
                    LastCachedInputTokens = _lastCachedInputTokens,
                    LastOutputTokens = _lastOutputTokens,
                    LastElapsedMs = _lastElapsedMs,
                    SessionCacheableInputTokens = _sessionCacheableInputTokens,
                    SessionCachedInputTokens = _sessionCachedInputTokens,
                    SessionOutputTokens = _sessionOutputTokens,
                    SessionElapsedMs = _sessionElapsedMs
                };
            }
        }

        public void Reset(bool clearTelemetry = false)
        {
            Interlocked.Exchange(ref _lastInputTokens, -1);
            Volatile.Write(ref _lastExchange, null);
            ResetModel();
            Meter.Reset();
            if (!clearTelemetry) return;
            lock (_telemetryLock)
            {
                _lastCachedInputTokens = null;
                _lastOutputTokens = null;
                _lastElapsedMs = null;
                _sessionCacheableInputTokens = 0;
                _sessionCachedInputTokens = 0;
                _sessionOutputTokens = 0;
                _sessionElapsedMs = 0;
            }
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            IList<ChatMessage> sent = messages as IList<ChatMessage> ?? [.. messages];
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            ChatResponse response = await base.GetResponseAsync(sent, options, cancellationToken).ConfigureAwait(false);
            long elapsedMs = stopwatch.ElapsedMilliseconds;
            // 上層工具迴圈可能重用同一個清單繼續追加，存複本。
            Volatile.Write(ref _lastExchange, new ModelExchange([.. sent], options, response));
            Volatile.Write(ref _lastModel, response.ModelId);
            long? tokens = response.Usage?.InputTokenCount;
            Interlocked.Exchange(ref _lastInputTokens, tokens.HasValue && tokens.Value >= 0 ? tokens.Value : -1);
            RecordTelemetry(response.Usage, elapsedMs);
            // 備援可能換成別的模型回答，以回應的 ModelId 為準；要求的 ModelId 只在回應沒帶時補位。
            Meter.Observe(sent, tokens, response.ModelId ?? options?.ModelId);
            Meter.ObserveOutput(response.Messages, response.Usage?.OutputTokenCount, response.Usage?.ReasoningTokenCount);
            try { ResponseObserved?.Invoke(response, elapsedMs); }
            catch { /* 選用紀錄失敗不影響模型回覆。 */ }
            return response;
        }

        private void RecordTelemetry(UsageDetails? usage, long elapsedMs)
        {
            long? input = usage?.InputTokenCount is >= 0 ? usage.InputTokenCount : null;
            long? cached = usage?.CachedInputTokenCount is >= 0 ? usage.CachedInputTokenCount : null;
            long? output = usage?.OutputTokenCount is >= 0 ? usage.OutputTokenCount : null;
            long? ms = elapsedMs > 0 ? elapsedMs : null;
            lock (_telemetryLock)
            {
                _lastCachedInputTokens = cached;
                _lastOutputTokens = output;
                _lastElapsedMs = ms;
                if (cached.HasValue && input is > 0)
                {
                    _sessionCacheableInputTokens += input.Value;
                    _sessionCachedInputTokens += Math.Min(cached.Value, input.Value);
                }
                if (output is > 0 && ms.HasValue)
                {
                    _sessionOutputTokens += output.Value;
                    _sessionElapsedMs += ms.Value;
                }
            }
        }
    }

    private sealed record ModelExchange(IReadOnlyList<ChatMessage> Sent, ChatOptions? Options, ChatResponse Response);

    /// <summary>記下工具迴圈最近一步實際使用的 ChatOptions；掛在迴圈內側，因為迴圈可能中途換成複本（ConversationId 改變、最後一輪剝除工具）。load_toolpack 靠它改 options.Tools，迴圈下一步重讀（或複製）後新清單才生效。</summary>
    private sealed class RunOptionsCapture : DelegatingChatClient
    {
        private readonly Action<int, ChatResponse> _responseObserved;
        private readonly ConcurrentDictionary<string, object?> _results = new(StringComparer.Ordinal);
        private ChatResponse? _lastResponse;
        private ChatOptions? _current;
        private List<ChatMessage>? _lastRequest;
        private int _steps;

        public RunOptionsCapture(IChatClient innerClient, Action<int, ChatResponse> responseObserved) : base(innerClient)
        {
            _responseObserved = responseObserved;
        }

        /// <summary>最近一次送出的完整訊息；工具迴圈只在結果到齊後才送出，所以呼叫與結果必定成對。</summary>
        public IReadOnlyList<ChatMessage> LastRequest => Volatile.Read(ref _lastRequest) ?? [];

        /// <summary>還沒送回模型的那一步：呼叫與已有的結果，缺的補上說明，讓呼叫與結果成對。</summary>
        public IReadOnlyList<ChatMessage> UnsentStep()
        {
            ChatResponse? response = Volatile.Read(ref _lastResponse);
            if (response == null) return [];
            List<FunctionCallContent> calls = [.. response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()];
            if (calls.Count == 0) return [];
            return [.. response.Messages, new ChatMessage(ChatRole.Tool, [.. calls.Select(c => (AIContent)new FunctionResultContent(
                c.CallId, _results.TryGetValue(c.CallId ?? string.Empty, out object? result) ? result : "Interrupted: no result; this call may or may not have run."))])];
        }

        public void RecordToolResults(FunctionInvokingChatClient invoking)
        {
            var inner = invoking.FunctionInvoker;
            invoking.FunctionInvoker = async (context, cancellationToken) =>
            {
                try
                {
                    object? result = inner == null
                        ? await context.Function.InvokeAsync(context.Arguments, cancellationToken).ConfigureAwait(false)
                        : await inner(context, cancellationToken).ConfigureAwait(false);
                    _results[context.CallContent.CallId ?? string.Empty] = result;
                    return result;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _results[context.CallContent.CallId ?? string.Empty] = "Error: " + ex.Message;
                    throw;
                }
            };
        }

        public void BeginRun()
        {
            Volatile.Write(ref _lastResponse, null);
            _results.Clear();
            Volatile.Write(ref _lastRequest, null);
            Volatile.Write(ref _steps, 0);
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            List<ChatMessage> sent = [.. messages];
            AppendTrailingTools(options);
            Volatile.Write(ref _current, options);
            Volatile.Write(ref _lastRequest, sent);
            Volatile.Write(ref _lastResponse, null);
            _results.Clear();
            ChatResponse response = await base.GetResponseAsync(sent, options, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _lastResponse, response);
            _responseObserved(Interlocked.Increment(ref _steps), response);
            return response;
        }

        private readonly Lock _toolsLock = new();
        private IReadOnlyList<AITool> _trailingTools = [];

        public void SetTrailingTools(IReadOnlyList<AITool> tools)
        {
            lock (_toolsLock) _trailingTools = tools;
        }

        private void AppendTrailingTools(ChatOptions? options)
        {
            if (options?.Tools is not { Count: > 0 }) return;
            lock (_toolsLock)
            {
                if (_trailingTools.Count == 0) return;
                var list = new List<AITool>(options.Tools);
                list.AddRange(_trailingTools.Except(list));
                options.Tools = list;
            }
        }

        public void AddTools(IEnumerable<AITool> tools)
        {
            lock (_toolsLock)
            {
                ChatOptions? options = Volatile.Read(ref _current);
                if (options == null) return;
                var list = new List<AITool>(options.Tools ?? Array.Empty<AITool>());
                list.AddRange(tools.Except(list));
                options.Tools = list;
            }
        }
    }

    /// <summary>把送進壓縮器的訊息換成複本（含 AdditionalProperties），原物件不被改動。</summary>
    /// <remarks>
    /// 補救 Microsoft.Agents.AI 1.28.0：<c>CompactionProvider</c> 掛在 ChatClientBuilder 層時，會把
    /// 這一輪新進的訊息直接改寫來源標記為 ChatHistory（就地寫入 <see cref="ChatMessage.AdditionalProperties"/>）。
    /// 那些正是 ChatClientAgent 稍後要存進歷史的同一批物件，而它只存非 ChatHistory 來源的請求訊息，
    /// 於是玩家這句指令從存量歷史消失。重現：CompactionTests.StoredHistoryIsTrimmedOnUserBoundaryPastTwiceTheLimit、
    /// ColonyAgentSessionTests.SecondInstructionCarriesTheWholeHistory（拿掉這層即失敗）。
    /// <see cref="ChatMessage.Clone"/> 是淺複製、字典共用，所以字典也要另複製。SDK 升級後重新驗證是否仍需要。
    /// </remarks>
    private sealed class MessageIsolatingChatClient : DelegatingChatClient
    {
        public MessageIsolatingChatClient(IChatClient innerClient) : base(innerClient) { }

        public override Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => base.GetResponseAsync(Isolate(messages), options, cancellationToken);

        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => base.GetStreamingResponseAsync(Isolate(messages), options, cancellationToken);

        private static List<ChatMessage> Isolate(IEnumerable<ChatMessage> messages)
        {
            var copies = new List<ChatMessage>();
            foreach (ChatMessage message in messages)
            {
                ChatMessage copy = message.Clone();
                copy.AdditionalProperties = message.AdditionalProperties?.Clone();
                copies.Add(copy);
            }
            return copies;
        }
    }

    /// <summary>框架以 MEAI 原生的 <see cref="TextReasoningContent"/> 交還推理內容，顯示與否由呈現層決定；主 Agent 與子代理的模型呼叫都經過它。</summary>
    private sealed class ThinkingActivityClient : DelegatingChatClient
    {
        private readonly AgentActivityTracker _activity;
        private readonly AgentTranscript? _transcript;

        public ThinkingActivityClient(IChatClient innerClient, AgentActivityTracker activity, AgentTranscript? transcript = null) : base(innerClient)
        {
            _activity = activity;
            _transcript = transcript;
        }

        public override async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ChatResponse response;
            using (_activity.Begin(AgentActivityKind.Thinking))
            {
                response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            }
            RecordReasoning(response);
            return response;
        }

        private void RecordReasoning(ChatResponse? response)
        {
            if (_transcript == null || response?.Messages == null) return;
            string reasoning = string.Join("\n\n", response.Messages
                .SelectMany(m => m.Contents)
                .OfType<TextReasoningContent>()
                .Select(r => r.Text?.Trim())
                .Where(t => !string.IsNullOrEmpty(t)));
            if (reasoning.Length == 0) return;
            _transcript.Add(new TranscriptEntry
            {
                Kind = TranscriptKind.Reasoning,
                Text = reasoning,
                InstructionId = _transcript.CurrentInstructionId,
                Agent = _transcript.CurrentAgent
            });
        }
    }
}
