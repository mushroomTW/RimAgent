using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

/// <summary>上下文分析面板的估算：類別齊全、工具與對話都有算進去。</summary>
[TestFixture]
public class ContextBreakdownTests
{
    private static readonly string[] _contextParts =
    [
        "SystemPrompt", "Tools", "ToolPacks", "Subagents", "Memory",
        "UserMessages", "AssistantMessages", "ToolCalls", "ToolResults", "DeferredPacks"
    ];

    [Test]
    public void EstimateCountsCjkPerCharAndLatinPerFourChars()
    {
        Assert.That(ColonyAgentSession.EstimateTokens(text: null), Is.EqualTo(0));
        Assert.That(ColonyAgentSession.EstimateTokens("殖民地"), Is.EqualTo(3));
        Assert.That(ColonyAgentSession.EstimateTokens("abcdefgh"), Is.EqualTo(2));
    }

    [Test]
    public async Task BreakdownCoversToolsAndConversation()
    {
        var world = new FakeGameWorld();
        world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
        var client = new ScriptedChatClient();
        ToolPermissions permissions = ToolPermissions.For(ToolCategory.Observe);
        var session = new ColonyAgentSession(client, world, () => permissions, 8);
        client.Reply("殖民地一切正常。");
        await session.SendAsync("查看殖民地狀況");

        var parts = session.GetContextBreakdown().ToDictionary(p => p.Key);

        Assert.That(parts.Keys, Is.EquivalentTo(_contextParts));
        Assert.That(parts["Tools"].Tokens, Is.GreaterThan(0));
        Assert.That(parts["Tools"].Count, Is.GreaterThan(0));
        Assert.That(parts["UserMessages"].Tokens, Is.GreaterThan(0));
        Assert.That(parts["UserMessages"].Count, Is.EqualTo(1));
        Assert.That(parts["AssistantMessages"].Tokens, Is.GreaterThan(0));
    }

    [Test]
    public void PerformanceTelemetryComputesCacheHitRateAndTokenSpeed()
    {
        var empty = default(ColonyAgentSession.PerformanceTelemetry);
        Assert.That(empty.LastCacheHitRate, Is.Null);
        Assert.That(empty.SessionCacheHitRate, Is.Null);
        Assert.That(empty.LastTokensPerSecond, Is.Null);
        Assert.That(empty.SessionTokensPerSecond, Is.Null);

        var telemetry = new ColonyAgentSession.PerformanceTelemetry
        {
            LastInputTokens = 1000,
            LastCachedInputTokens = 850,
            LastOutputTokens = 120,
            LastElapsedMs = 2000,
            SessionCacheableInputTokens = 2000,
            SessionCachedInputTokens = 1500,
            SessionOutputTokens = 300,
            SessionElapsedMs = 6000
        };

        Assert.That(telemetry.LastCacheHitRate, Is.EqualTo(0.85).Within(0.0001));
        Assert.That(telemetry.SessionCacheHitRate, Is.EqualTo(0.75).Within(0.0001));
        Assert.That(telemetry.LastTokensPerSecond, Is.EqualTo(60.0).Within(0.0001));
        Assert.That(telemetry.SessionTokensPerSecond, Is.EqualTo(50.0).Within(0.0001));
    }

    [Test]
    public async Task SessionTracksCacheHitRateAndSpeedAcrossTurnsAndClearsOnReset()
    {
        var world = new FakeGameWorld();
        var client = new TelemetryStubChatClient(
            new UsageDetails { InputTokenCount = 1000, CachedInputTokenCount = 200, OutputTokenCount = 50 },
            new UsageDetails { InputTokenCount = 1000, CachedInputTokenCount = 800, OutputTokenCount = 100 });
        var session = new ColonyAgentSession(client, world, () => ToolPermissions.For(ToolCategory.Observe), 4);

        await session.SendAsync("第一句");
        ColonyAgentSession.PerformanceTelemetry first = session.GetContextStatus().Telemetry;
        Assert.That(first.LastCacheHitRate, Is.EqualTo(0.2).Within(0.0001));
        Assert.That(first.SessionCacheHitRate, Is.EqualTo(0.2).Within(0.0001));
        Assert.That(first.LastTokensPerSecond, Is.GreaterThan(0.0));

        await session.SendAsync("第二句");
        ColonyAgentSession.PerformanceTelemetry second = session.GetContextStatus().Telemetry;
        Assert.That(second.LastCacheHitRate, Is.EqualTo(0.8).Within(0.0001));
        Assert.That(second.SessionCacheHitRate, Is.EqualTo(0.5).Within(0.0001));
        Assert.That(second.SessionOutputTokens, Is.EqualTo(150));
        Assert.That(second.SessionTokensPerSecond, Is.GreaterThan(0.0));

        session.Clear();
        ColonyAgentSession.PerformanceTelemetry cleared = session.GetContextStatus().Telemetry;
        Assert.That(cleared.LastCacheHitRate, Is.Null);
        Assert.That(cleared.SessionCacheHitRate, Is.Null);
        Assert.That(cleared.LastTokensPerSecond, Is.Null);
        Assert.That(cleared.SessionTokensPerSecond, Is.Null);
    }

    private sealed class TelemetryStubChatClient(params UsageDetails[] usages) : IChatClient
    {
        private readonly Queue<UsageDetails> _usages = new(usages);

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions options = null,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(15, cancellationToken).ConfigureAwait(false);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "OK"))
            {
                ModelId = "test-model",
                Usage = _usages.Count > 0 ? _usages.Dequeue() : null
            };
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public object GetService(System.Type serviceType, object serviceKey = null) => null;
        public void Dispose() { }
    }
}
