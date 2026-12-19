using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Agents.AI;
using NUnit.Framework;
using RimAgent.Agent;

namespace RimAgent.Tests;

[TestFixture]
public class ReplyStyleTests
{
    [Test]
    public void CatalogListsStylesInGroupsWithTemplates()
    {
        var all = ReplyStyleCatalog.All;

        Assert.That(all[0].Id, Is.EqualTo(ReplyStyleCatalog.Standard));
        Assert.That(all[0].Template, Is.Empty, "標準不送風格指示");
        Assert.That(all.Skip(1).All(s => s.Template.Length > 0), Is.True);
        Assert.That(all.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count(), Is.EqualTo(all.Count));
        Assert.That(all.Select(s => s.Group).Distinct(StringComparer.Ordinal), Is.EqualTo((string[])["basic", "character", "race"]));
        Assert.That(all.Select(s => s.Id), Does.Contain("catgirl").And.Contain("brat").And.Contain("miliira").And.Contain("ratkin"));
    }

    [Test]
    public void TemplatesAreEnglish()
    {
        foreach (ReplyStyle style in ReplyStyleCatalog.All)
        {
            Assert.That(style.Template.All(c => c < 0x2E80), Is.True, style.Id + " 的模板要用英文寫");
        }
    }

    [Test]
    public void ComposeSkipsStandardAndAppendsCustom()
    {
        Assert.That(ReplyStyleCatalog.Compose(ReplyStyleCatalog.Standard, "  "), Is.Empty);
        Assert.That(ReplyStyleCatalog.Compose("no-such-style", null), Is.Empty, "改版移除的風格視同標準");

        string concise = ReplyStyleCatalog.Compose("concise", null);
        Assert.That(concise, Does.StartWith("Reply style: Be concise.").And.Contain("never changes your judgement"));

        string both = ReplyStyleCatalog.Compose("butler", " 叫我總督 ");
        Assert.That(both.IndexOf("butler", StringComparison.Ordinal), Is.LessThan(both.IndexOf("叫我總督", StringComparison.Ordinal)));
        Assert.That(both, Does.EndWith("叫我總督"));

        Assert.That(ReplyStyleCatalog.Compose(ReplyStyleCatalog.Standard, "叫我總督"), Does.StartWith("Additional reply style"));
    }

    [Test]
    public void ReplyStyleGoesAfterSkillIndex()
    {
        var skills = new AgentSkillCatalog([new AgentInlineSkill("raid-defense", "fight", "Draft all.")]);

        string text = AgentPromptComposer.ComposeWithSkillIndex("CORE", "Tall.", "Be brief.", skills.Index,
            new AgentPromptComposer.PromptLayerOptions(ReplyStyle: "Reply style: X"));

        Assert.That(text, Does.EndWith("Reply style: X"));
        Assert.That(text.IndexOf("raid-defense", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Reply style", StringComparison.Ordinal)));
    }

    [TestCase("English")]
    [TestCase("ChineseTraditional")]
    [TestCase("ChineseSimplified")]
    public void EveryStyleAndGroupIsTranslated(string language)
    {
        string path = Path.Combine(FindRepoRoot(), "Languages", language, "Keyed", "RimAgent.xml");
        var keys = XDocument.Load(path).Root.Elements().Select(e => e.Name.LocalName).ToHashSet(StringComparer.Ordinal);
        foreach (ReplyStyle style in ReplyStyleCatalog.All)
        {
            Assert.That(keys, Does.Contain("RimAgent.ReplyStyle." + style.Id));
            Assert.That(keys, Does.Contain("RimAgent.ReplyStyle." + style.Id + "Desc"));
            Assert.That(keys, Does.Contain("RimAgent.ReplyStyleGroup." + style.Group));
        }
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Languages", "English", "Keyed", "RimAgent.xml"))) return dir.FullName;
        }
        Assert.Fail("找不到 repo 的 Languages 資料夾");
        return string.Empty;
    }
}

[TestFixture]
public class PlayerNotesFileTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "RimAgentNotes_" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Test]
    public void MissingFileReadsEmptyAndWriteCreatesFolder()
    {
        var notes = new PlayerNotesFile(Path.Combine(_dir, "RimAgent", "AGENTS.md"));

        Assert.That(notes.Read(), Is.Empty);
        notes.Write("Play tall.");
        Assert.That(File.ReadAllText(notes.FilePath), Is.EqualTo("Play tall."));
        Assert.That(notes.Read(), Is.EqualTo("Play tall."));
    }

    [Test]
    public void PicksUpEditsMadeOutsideTheGame()
    {
        var notes = new PlayerNotesFile(Path.Combine(_dir, "AGENTS.md"));
        notes.Write("old");
        Assert.That(notes.Read(), Is.EqualTo("old"));

        File.WriteAllText(notes.FilePath, "new");
        File.SetLastWriteTimeUtc(notes.FilePath, DateTime.UtcNow.AddMinutes(1));

        Assert.That(notes.Read(), Is.EqualTo("new"));
        File.Delete(notes.FilePath);
        Assert.That(notes.Read(), Is.Empty);
    }

    [Test]
    public void EnsureExistsCreatesEmptyFileWithoutOverwritingExisting()
    {
        var notes = new PlayerNotesFile(Path.Combine(_dir, "RimAgent", "AGENTS.md"));
        notes.EnsureExists();
        Assert.That(File.Exists(notes.FilePath), Is.True);
        Assert.That(notes.Read(), Is.Empty);

        notes.Write("Keep this.");
        notes.EnsureExists();
        Assert.That(File.ReadAllText(notes.FilePath), Is.EqualTo("Keep this."));
    }
}
