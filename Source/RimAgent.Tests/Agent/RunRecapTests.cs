using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class RunRecapTests
{
    private FakeGameWorld _world;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith"));
    }

    private ColonyAgentSession NewSession(ScriptedChatClient client, bool recap = false, bool suggestions = false)
    {
        var session = new ColonyAgentSession(client, _world, () => ToolPermissions.All, 8, () => AgentMode.Autonomous);
        session.RecapEnabled = () => recap;
        session.PromptSuggestionsEnabled = () => suggestions;
        return session;
    }

    [Test]
    public void SplitRemovesTheBlockAndNormalizesIt()
    {
        string reply = RunRecap.Split("Planted rice.\n\n<recap>\nNorth field is sown.\nOnly one grower.\n* Raise Bob's growing priority\n2. Build a freezer\n- a\n- b\n</recap>", out string recap);

        Assert.That(reply, Is.EqualTo("Planted rice."));
        Assert.That(recap, Is.EqualTo("North field is sown. Only one grower.\n- Raise Bob's growing priority\n- Build a freezer\n- a"));
    }

    [Test]
    public void SplitKeepsTextAfterTheBlockAndAcceptsAMissingCloseTag()
    {
        Assert.That(RunRecap.Split("Done.\n<RECAP>Fed everyone.</RECAP>\nGOAL: done", out string recap), Is.EqualTo("Done.\nGOAL: done"));
        Assert.That(recap, Is.EqualTo("Fed everyone."));

        Assert.That(RunRecap.Split("Done.\n<recap>\n- Check the pens", out recap), Is.EqualTo("Done."));
        Assert.That(recap, Is.EqualTo("- Check the pens"));
    }

    [Test]
    public void SplitWithoutABlockOrWithAnEmptyOneHasNoRecap()
    {
        Assert.That(RunRecap.Split("Just an answer.", out string recap), Is.EqualTo("Just an answer."));
        Assert.That(recap, Is.Null);
        Assert.That(RunRecap.Split("Answer.\n<recap>\n</recap>", out recap), Is.EqualTo("Answer."));
        Assert.That(recap, Is.Null);
    }

    [TestCase("  \"Build a freezer\"\nbecause food rots", "Build a freezer")]
    [TestCase("「蓋冷藏庫」", "蓋冷藏庫")]
    [TestCase("NONE", null)]
    [TestCase("   ", null)]
    public void CleanSuggestionKeepsOnlyTheFirstUnquotedLine(string raw, string expected)
    {
        Assert.That(ColonyAgentSession.CleanSuggestion(raw), Is.EqualTo(expected));
    }

    [Test]
    public async Task RecapIsSplitIntoTheTranscriptAndHidesTheSuggestion()
    {
        var client = new ScriptedChatClient()
            .Reply("Sown.\n<recap>\nRice field ready.\n- Build a freezer\n</recap>")
            .Reply("should not be asked");
        ColonyAgentSession session = NewSession(client, recap: true, suggestions: true);

        string reply = await session.SendAsync("plant rice");

        Assert.That(reply, Is.EqualTo("Sown."));
        TranscriptEntry assistant = session.Transcript.Snapshot().Last(e => e.Kind == TranscriptKind.Assistant);
        Assert.That(assistant.Text, Is.EqualTo("Sown."));
        Assert.That(assistant.Recap, Is.EqualTo("Rice field ready.\n- Build a freezer"));
        Assert.That(client.ReceivedOptions[0].Instructions, Does.Contain("<recap>"));
        Assert.That(client.CallCount, Is.EqualTo(1));
        Assert.That(session.PromptSuggestion, Is.Null);
    }

    [Test]
    public async Task RecapSwitchOnlyAppliesToANewSession()
    {
        bool recap = false;
        var client = new ScriptedChatClient().Reply("ok");
        ColonyAgentSession session = NewSession(client);
        session.RecapEnabled = () => recap;

        await session.SendAsync("first");
        recap = true;
        await session.SendAsync("second");
        Assert.That(client.ReceivedOptions.Last().Instructions, Does.Not.Contain("<recap>"));

        session.Clear();
        await session.SendAsync("third");
        Assert.That(client.ReceivedOptions.Last().Instructions, Does.Contain("<recap>"));
    }

    [Test]
    public async Task SuggestionReusesTheLastRequestAsItsPrefix()
    {
        var client = new ScriptedChatClient().Reply("Food lasts 9 days.").Reply("\"Plant more rice\"");
        ColonyAgentSession session = NewSession(client, suggestions: true);

        await session.SendAsync("how long will food last?");

        Assert.That(client.CallCount, Is.EqualTo(2));
        Assert.That(session.PromptSuggestion, Is.EqualTo("Plant more rice"));
        var main = client.ReceivedMessages[0];
        var suggest = client.ReceivedMessages[1];
        Assert.That(suggest.Take(main.Count).Select(m => m.Text), Is.EqualTo(main.Select(m => m.Text)));
        Assert.That(suggest[main.Count].Text, Is.EqualTo("Food lasts 9 days."));
        Assert.That(suggest[^1].Role, Is.EqualTo(ChatRole.User));
        Assert.That(client.ReceivedOptions[1].Instructions, Is.EqualTo(client.ReceivedOptions[0].Instructions));
        Assert.That(client.ReceivedOptions[1].Tools.Select(t => t.Name), Is.EqualTo(client.ReceivedOptions[0].Tools.Select(t => t.Name)));

        client.Reply("next answer");
        await session.SendAsync("thanks");
        Assert.That(session.PromptSuggestion, Is.EqualTo("next answer"));
    }

    [Test]
    public async Task NoSuggestionWhenDisabledOrForAutonomousRuns()
    {
        var client = new ScriptedChatClient().Reply("ok");
        ColonyAgentSession session = NewSession(client);
        await session.SendAsync("hello");
        Assert.That(client.CallCount, Is.EqualTo(1));

        session.PromptSuggestionsEnabled = () => true;
        await session.SendAsync("patrol", autonomous: true);
        Assert.That(client.CallCount, Is.EqualTo(2));
        Assert.That(session.PromptSuggestion, Is.Null);
    }
}
