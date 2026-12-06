using System.Linq;
using NUnit.Framework;
using RimAgent.UI;
using RimLLM_Framework.Mod;

namespace RimAgent.Tests;

[TestFixture]
public class ReplyMarkdownTests
{
    private static string Render(string reply)
    {
        return RimLLMMarkdown.ToRichText(ReplyMarkdown.EscapeAngleBrackets(reply));
    }

    [Test]
    public void BlockQuoteStillRendersAsQuote()
    {
        Assert.That(Render("> 引用 **粗**"), Is.EqualTo("<color=#9aa0a6>| 引用 <b>粗</b></color>"));
    }

    [Test]
    public void IndentedAndNestedQuoteMarkersAreKept()
    {
        Assert.That(ReplyMarkdown.EscapeAngleBrackets("  > 甲\n> > 乙"), Is.EqualTo("  > 甲\n> > 乙"));
    }

    [Test]
    public void AngleBracketsElsewhereAreEscaped()
    {
        Assert.That(
            ReplyMarkdown.EscapeAngleBrackets("HP > 10，List<int>\n> a->b"),
            Is.EqualTo("HP ＞ 10，List＜int＞\n> a-＞b"));
    }

    [Test]
    public void ModelCannotInjectRichTextTags()
    {
        Assert.That(Render("<b>粗</b> <color=red>紅</color>"), Does.Not.Contain("<b>").And.Not.Contain("<color"));
    }

    [Test]
    public void NullBecomesEmpty()
    {
        Assert.That(ReplyMarkdown.EscapeAngleBrackets(reply: null), Is.EqualTo(string.Empty));
    }

    [Test]
    public void LongLineOfAngleBracketsIsEscapedInLinearTime()
    {
        string input = new string(' ', 500) + new string('>', 5000) + " tail <tag>";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string output = ReplyMarkdown.EscapeAngleBrackets(input);
        sw.Stop();

        Assert.That(sw.ElapsedMilliseconds, Is.LessThan(500));
        Assert.That(output, Does.Contain("＜tag＞"));
        Assert.That(output.TrimStart(), Does.StartWith(">>>>>"));
    }

    [Test]
    public void SplitRenderedSegmentsParsesMarkdownAndTablesWhileEscapingTags()
    {
        string input = "幫我查 **重點** 與 <color=red>紅</color>\n\n| 項目 | 數值 |\n| --- | --- |\n| 食物 | 12 |";
        var segments = ReplyMarkdown.SplitRenderedSegments(input, RimLLMMarkdown.ToRichText).ToList();

        Assert.That(segments, Has.Count.EqualTo(2));
        Assert.That(segments[0].IsTable, Is.False);
        Assert.That(segments[0].Content, Does.Contain("<b>重點</b>").And.Not.Contain("<color=red>"));
        Assert.That(segments[1].IsTable, Is.True);
        Assert.That(segments[1].Content, Does.Contain("| 食物 | 12 |"));
    }
}
