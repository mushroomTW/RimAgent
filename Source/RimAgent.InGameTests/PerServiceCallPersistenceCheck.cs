using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Agent;
using RimLLM;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// 求證 Documentation/decisions/architecture.md「不用 AF 的逐次保存」：工具執行中途取消後，
/// <c>RequirePerServiceCallChatHistoryPersistence</c> 是否在歷史留下沒有結果的工具呼叫，下一句又是否被供應商拒收。
/// </summary>
internal static class PerServiceCallPersistenceCheck
{
    private sealed class RecordingChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public List<ChatMessage> LastSent { get; private set; } = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null, CancellationToken cancellationToken = default)
        {
            LastSent = [.. messages];
            return base.GetResponseAsync(LastSent, options, cancellationToken);
        }
    }

    public static async Task<string> RunAsync(bool perServiceCall)
    {
        using var stop = new CancellationTokenSource();
        bool fired = false;
        AIFunction tool = AIFunctionFactory.Create(
            () =>
            {
                if (fired) return "Storehouse: 40 steel, 12 meals.";
                fired = true;
                // 模擬玩家在工具執行中按下停止。
                stop.Cancel();
                stop.Token.ThrowIfCancellationRequested();
                return "unreachable";
            },
            "check_storehouse",
            "Reports what is stored in the storehouse.");
        var chatOptions = new ChatOptions { Tools = [tool] };
        ModelSlots.ApplyModel(chatOptions, EndgameExperimentBase.FreeModel);
        var recorder = new RecordingChatClient(RimLLMProvider.CreateChatClient(ColonyAgentSession.ModId));
        var agent = new ChatClientAgent(recorder, new ChatClientAgentOptions
        {
            Name = "PerServiceCallCheck",
            ChatOptions = chatOptions,
            RequirePerServiceCallChatHistoryPersistence = perServiceCall
        });
        AgentSession session = await agent.CreateSessionAsync(stop.Token);

        string first;
        try
        {
            await agent.RunAsync("Call the check_storehouse tool now. Do not answer before calling it.", session, cancellationToken: stop.Token);
            first = fired ? "completed" : "completed without calling the tool (inconclusive)";
        }
        catch (OperationCanceledException)
        {
            first = "cancelled";
        }

        List<ChatMessage> history = ((InMemoryChatHistoryProvider)agent.ChatHistoryProvider).GetMessages(session);
        int danglingInHistory = Dangling(history);

        string second;
        try
        {
            AgentResponse response = await agent.RunAsync("Reply with the single word OK.", session, cancellationToken: CancellationToken.None);
            second = "accepted: " + Short(response.Text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            second = "rejected: " + ex.GetType().Name + ": " + Short(ex.Message);
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"perServiceCall={perServiceCall} first={first} history=[{Describe(history)}] danglingInHistory={danglingInHistory} sentNext=[{Describe(recorder.LastSent)}] danglingSentNext={Dangling(recorder.LastSent)} second={second}");
    }

    private static string Describe(IEnumerable<ChatMessage> messages)
    {
        return string.Join(", ", messages.Select(m => m.Role.Value + ":" +
            string.Join('+', m.Contents.Select(c => c switch
            {
                FunctionCallContent call => "call(" + call.Name + ")",
                FunctionResultContent result => "result(" + Short(result.Result?.ToString()) + ")",
                TextContent text => "text(" + Short(text.Text) + ")",
                _ => c.GetType().Name
            }))));
    }

    private static int Dangling(IEnumerable<ChatMessage> messages)
    {
        List<AIContent> contents = [.. messages.SelectMany(m => m.Contents)];
        HashSet<string> answered = [.. contents.OfType<FunctionResultContent>().Select(r => r.CallId)];
        return contents.OfType<FunctionCallContent>().Count(c => !answered.Contains(c.CallId));
    }

    private static string Short(string text)
    {
        string flat = (text ?? string.Empty).Replace('\n', ' ').Trim();
        return flat.Length <= 300 ? flat : flat[..300] + "…";
    }
}

/// <summary>隔離環境 Config 有標記檔時，進圖後各跑一次開／關逐次保存，結果以 "[RimAgent.InGameTests] PerServiceCallCheck" 警告輸出。</summary>
public sealed class PerServiceCallPersistenceCheckComponent : GameComponent
{
    private const string MarkerFileName = "RimAgentPerServiceCallCheck.xml";
    private bool _started;

    public PerServiceCallPersistenceCheckComponent(Verse.Game game)
    {
    }

    public override void GameComponentUpdate()
    {
        if (_started || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
        _started = true;
        if (!File.Exists(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName))) return;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        string prefix = TestHelpers.LogPrefix + "PerServiceCallCheck ";
        foreach (bool perServiceCall in new[] { true, false })
        {
            try
            {
                Log.Warning(prefix + await PerServiceCallPersistenceCheck.RunAsync(perServiceCall));
            }
            catch (Exception ex)
            {
                Log.Warning(prefix + $"perServiceCall={perServiceCall} exception: " + ex);
            }
        }
        Log.Warning(prefix + "DONE");
    }
}
