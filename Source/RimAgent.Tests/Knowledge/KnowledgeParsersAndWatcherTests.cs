using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using RimAgent.Knowledge;

namespace RimAgent.Tests.Knowledge;

[TestFixture]
public class KnowledgeParsersAndWatcherTests
{
    private string _tempDir;

    [SetUp]
    public void CreateTempDir()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RimAgentKnowledgeTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void CleanupTempDir()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void ParsesAllSevenPureBclFormatsAndWarnsOnPdf()
    {
        string mdPath = Path.Combine(_tempDir, "killbox_guide.md");
        File.WriteAllText(mdPath, """
            ---
            title: Modular Killbox Guide
            aliases: [殺戮箱指南, 机枪阵地]
            categories: [Combat, Tactics]
            ---
            Intro to killboxes.

            ## Funnel Design
            Use alternating barricades to stagger raiders.
            """, Encoding.UTF8);

        string txtPath = Path.Combine(_tempDir, "colony_notes.txt");
        File.WriteAllText(txtPath, "Always roof batteries before rainy thunderstorms.", Encoding.UTF8);

        string htmlPath = Path.Combine(_tempDir, "thermals.html");
        File.WriteAllText(htmlPath, "<html><body><script>var x=1;</script><h1>Double Wall Insulation</h1><p>Two tiles of stone wall reduce heat loss.</p><h2>Freezer Tips</h2><p>Build an airlock with two autodoors.</p></body></html>", Encoding.UTF8);

        string xmlPath = Path.Combine(_tempDir, "CustomDefs.xml");
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>PlasmaCutterMod</defName>
                <label>plasma cutter</label>
                <description>A modded mining laser that slices compacted plasteel rapidly.</description>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);

        string jsonPath = Path.Combine(_tempDir, "single_doc.json");
        File.WriteAllText(jsonPath, """{"title":"Quantum Freezer","aliases":["量子冷凍庫"],"overview":"Keeps meals frozen at minus forty degrees."}""", Encoding.UTF8);

        string docxPath = Path.Combine(_tempDir, "mod_manual.docx");
        CreateMinimalDocx(docxPath, "Spacer Tech Manual", "Power Grid", "Vanometric cells produce endless clean electricity.");

        string epubPath = Path.Combine(_tempDir, "rimworld_handbook.epub");
        CreateMinimalEpub(epubPath, "RimWorld Survival Handbook", "<h2>Winter Farming</h2><p>Hydroponics basins grow rice in under two days.</p>");

        string pdfPath = Path.Combine(_tempDir, "unsupported.pdf");
        File.WriteAllText(pdfPath, "%PDF-1.4 fake", Encoding.UTF8);

        var warnings = new List<string>();
        using var store = new WikiKnowledgeStore(() => [_tempDir], enableWatch: false, warn: warnings.Add);
        WikiBm25Index index = store.GetIndex();

        Assert.That(index, Is.Not.Null);
        Assert.That(index.FindByTitle("殺戮箱指南")?.Sections[0].Heading, Is.EqualTo("Funnel Design"));
        Assert.That(index.Search("alternating barricades", 3)[0].Document.Title, Is.EqualTo("Modular Killbox Guide"));
        Assert.That(index.Search("rainy thunderstorms", 3)[0].Document.Title, Is.EqualTo("colony_notes"));
        Assert.That(index.Search("airlock autodoors", 3)[0].Document.Title, Is.EqualTo("Double Wall Insulation"));
        Assert.That(index.FindByTitle("PlasmaCutterMod")?.Title, Is.EqualTo("plasma cutter"));
        Assert.That(index.FindByTitle("量子冷凍庫")?.Title, Is.EqualTo("Quantum Freezer"));
        Assert.That(index.Search("Vanometric cells", 3)[0].Document.Title, Is.EqualTo("Spacer Tech Manual"));
        Assert.That(index.Search("Hydroponics basins rice", 3)[0].Document.Title, Is.EqualTo("RimWorld Survival Handbook"));
        Assert.That(warnings.Any(w => w.Contains("PDF", StringComparison.OrdinalIgnoreCase)), Is.True);
    }

    [Test]
    public async Task DirectoryWatcherIncrementallyIndexesCreatesEditsAndDeletes()
    {
        using var store = new WikiKnowledgeStore(() => [_tempDir], enableWatch: true);
        WikiBm25Index index = store.GetIndex();
        Assert.That(index, Is.Not.Null);
        Assert.That(index.DocumentCount, Is.EqualTo(0));

        string notePath = Path.Combine(_tempDir, "live_note.md");
        await File.WriteAllTextAsync(notePath, "# Chronos Beacon\nEmits temporal pulses across the map.", Encoding.UTF8);

        Assert.That(await WaitUntilAsync(() => index.Search("temporal pulses", 3).Count > 0), Is.True);
        Assert.That(index.Search("temporal pulses", 3)[0].Document.Title, Is.EqualTo("Chronos Beacon"));

        await File.WriteAllTextAsync(notePath, "# Chronos Beacon\nStabilizes gravship quantum cores.", Encoding.UTF8);
        Assert.That(await WaitUntilAsync(() => index.Search("quantum cores", 3).Count > 0), Is.True);
        Assert.That(index.Search("temporal pulses", 3), Is.Empty);

        string renamedPath = Path.Combine(_tempDir, "chronos_renamed.md");
        File.Move(notePath, renamedPath);
        Assert.That(await WaitUntilAsync(() => index.Search("quantum cores", 3).Count > 0 && index.FindByTitle("Chronos Beacon")?.SourcePath == renamedPath), Is.True);

        File.Delete(renamedPath);
        Assert.That(await WaitUntilAsync(() => index.Search("quantum cores", 3).Count == 0), Is.True);

        store.Dispose();
        string afterDisposePath = Path.Combine(_tempDir, "after_dispose.md");
        await File.WriteAllTextAsync(afterDisposePath, "# Post Dispose Note\nUniquePostDisposeToken should not be indexed.", Encoding.UTF8);
        await Task.Delay(500);
        Assert.That(index.Search("UniquePostDisposeToken", 3), Is.Empty);
    }

    [Test]
    public async Task DirectoryWatcherForgetsAFileThatNoLongerHasDocuments()
    {
        string notePath = Path.Combine(_tempDir, "emptied.json");
        await File.WriteAllTextAsync(notePath, """{"title":"Chronos Beacon","overview":"Emits temporal pulses across the map."}""", Encoding.UTF8);
        using var store = new WikiKnowledgeStore(() => [_tempDir], enableWatch: true);
        WikiBm25Index index = store.GetIndex();
        Assert.That(index.Search("temporal pulses", 3), Is.Not.Empty);

        await File.WriteAllTextAsync(notePath, """{"docs":[]}""", Encoding.UTF8);

        Assert.That(await WaitUntilAsync(() => index.Search("temporal pulses", 3).Count == 0), Is.True);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate()) return true;
            await Task.Delay(50);
        }
        return predicate();
    }

    private static void CreateMinimalDocx(string path, string title, string heading, string body)
    {
        using FileStream fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        ZipArchiveEntry entry = zip.CreateEntry("word/document.xml");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write($"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>
                <w:p><w:pPr><w:pStyle w:val="Title"/></w:pPr><w:r><w:t>{title}</w:t></w:r></w:p>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>{heading}</w:t></w:r></w:p>
                <w:p><w:r><w:t>{body}</w:t></w:r></w:p>
              </w:body>
            </w:document>
            """);
    }

    private static void CreateMinimalEpub(string path, string title, string chapterHtml)
    {
        using FileStream fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        using (var w = new StreamWriter(zip.CreateEntry("META-INF/container.xml").Open(), Encoding.UTF8))
        {
            w.Write("""
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
        }

        using (var w = new StreamWriter(zip.CreateEntry("OEBPS/content.opf").Open(), Encoding.UTF8))
        {
            w.Write($"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{title}</dc:title></metadata>
                  <manifest><item id="c1" href="ch1.xhtml" media-type="application/xhtml+xml"/></manifest>
                  <spine><itemref idref="c1"/></spine>
                </package>
                """);
        }

        using (var w = new StreamWriter(zip.CreateEntry("OEBPS/ch1.xhtml").Open(), Encoding.UTF8))
            w.Write($"<html><body>{chapterHtml}</body></html>");
    }
}
