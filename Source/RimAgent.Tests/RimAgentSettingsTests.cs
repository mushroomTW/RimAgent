using NUnit.Framework;

namespace RimAgent.Tests;

[TestFixture]
public class RimAgentSettingsTests
{
    [Test]
    public void FreshSettingsOpenTheWindowAtTheDefaultSize()
    {
        var settings = new RimAgentSettings();

        Assert.That(settings.WindowSize.x, Is.EqualTo(RimAgentSettings.DefaultWindowWidth));
        Assert.That(settings.WindowSize.y, Is.EqualTo(RimAgentSettings.DefaultWindowHeight));
    }
}
