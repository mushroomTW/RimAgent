using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RimAgent.Knowledge;

public sealed record ParsedKnowledgeFile(string Version, IReadOnlyList<WikiDocument> Documents);

public static partial class KnowledgeParsers
{
    private const int TxtChunkChars = 1000;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gz", ".json", ".md", ".markdown", ".txt", ".html", ".htm", ".xml", ".docx", ".epub"
    };

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<h([1-4])\b[^>]*>(.*?)</h\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlHeadingRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"[ \t]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HorizontalSpaceRegex();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ExcessNewlineRegex();

    public static bool IsSupportedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)) return true;
        string ext = Path.GetExtension(path);
        return ext.Length > 0 && !string.Equals(ext, ".gz", StringComparison.OrdinalIgnoreCase) && SupportedExtensions.Contains(ext);
    }

    public static bool IsPdfFile(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    public static ParsedKnowledgeFile ParseFile(string path, Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new ParsedKnowledgeFile(string.Empty, []);

        if (IsPdfFile(path))
        {
            warn?.Invoke($"PDF is not parsed by built-in BCL parsers ({Path.GetFileName(path)}); convert to .md or .docx to index.");
            return new ParsedKnowledgeFile(string.Empty, []);
        }

        if (path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
            return ParseJsonGzip(path);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".json" => ParseJson(path),
            ".md" or ".markdown" => new ParsedKnowledgeFile(string.Empty, [ParseMarkdown(path, File.ReadAllText(path, Encoding.UTF8))]),
            ".txt" => new ParsedKnowledgeFile(string.Empty, [ParsePlainText(path, File.ReadAllText(path, Encoding.UTF8))]),
            ".html" or ".htm" => new ParsedKnowledgeFile(string.Empty, [ParseHtml(path, File.ReadAllText(path, Encoding.UTF8))]),
            ".xml" => new ParsedKnowledgeFile(string.Empty, ParseXml(path)),
            ".docx" => new ParsedKnowledgeFile(string.Empty, [ParseDocx(path)]),
            ".epub" => new ParsedKnowledgeFile(string.Empty, [ParseEpub(path)]),
            _ => new ParsedKnowledgeFile(string.Empty, [])
        };
    }

    private static ParsedKnowledgeFile ParseJsonGzip(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return DeserializeJsonStream(gzip, path);
    }

    private static ParsedKnowledgeFile ParseJson(string path)
    {
        using FileStream file = File.OpenRead(path);
        return DeserializeJsonStream(file, path);
    }

    private static ParsedKnowledgeFile DeserializeJsonStream(Stream stream, string sourcePath)
    {
        using JsonDocument doc = JsonDocument.Parse(stream);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("docs", out _))
        {
            WikiKnowledgeBundle? bundle = root.Deserialize<WikiKnowledgeBundle>();
            if (bundle == null || bundle.Docs.Count == 0)
                return new ParsedKnowledgeFile(string.Empty, []);
            return new ParsedKnowledgeFile(bundle.Version, [.. bundle.Docs.Select(d => WithSource(d, sourcePath))]);
        }

        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("title", out _))
        {
            WikiDocument? single = root.Deserialize<WikiDocument>();
            return single != null
                ? new ParsedKnowledgeFile(string.Empty, [WithSource(single, sourcePath)])
                : new ParsedKnowledgeFile(string.Empty, []);
        }

        string fallbackText = root.ToString();
        return new ParsedKnowledgeFile(string.Empty, [ParsePlainText(sourcePath, fallbackText)]);
    }

    private static WikiDocument ParseMarkdown(string path, string content)
    {
        string defaultTitle = Path.GetFileNameWithoutExtension(path);
        string title = defaultTitle;
        var aliases = new List<string>();
        var categories = new List<string>();
        string body = StripFrontmatter(content, ref title, aliases, categories);

        var overview = new StringBuilder();
        var sections = new List<WikiSection>();
        string? currentHeading = null;
        var currentBody = new StringBuilder();

        using var reader = new StringReader(body);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#'))
            {
                int level = 0;
                while (level < trimmed.Length && trimmed[level] == '#') level++;
                if (level is >= 1 and <= 4 && level < trimmed.Length && trimmed[level] == ' ')
                {
                    string headingText = trimmed[(level + 1)..].Trim().TrimEnd('#').Trim();
                    if (level == 1 && string.Equals(title, defaultTitle, StringComparison.Ordinal) && overview.Length == 0 && sections.Count == 0)
                    {
                        title = headingText;
                        continue;
                    }

                    FlushSection(currentHeading, currentBody, sections);
                    currentHeading = headingText;
                    currentBody.Clear();
                    continue;
                }
            }

            if (currentHeading == null) overview.AppendLine(line);
            else currentBody.AppendLine(line);
        }

        FlushSection(currentHeading, currentBody, sections);
        return new WikiDocument
        {
            Title = string.IsNullOrWhiteSpace(title) ? defaultTitle : title,
            Aliases = aliases,
            Categories = categories.Count > 0 ? categories : ["Custom"],
            Overview = overview.ToString().Trim(),
            Sections = sections,
            SourcePath = path
        };
    }

    private static string StripFrontmatter(string content, ref string title, List<string> aliases, List<string> categories)
    {
        if (!content.StartsWith("---", StringComparison.Ordinal)) return content;
        int end = content.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0) return content;

        string fm = content[3..end];
        int afterEnd = content.IndexOf('\n', end + 4);
        string body = afterEnd >= 0 ? content[(afterEnd + 1)..] : string.Empty;

        using var reader = new StringReader(fm);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            string key = line[..colon].Trim().ToLowerInvariant();
            string val = line[(colon + 1)..].Trim().Trim('"', '\'');
            if (val.Length == 0) continue;

            if (key == "title") title = val;
            else if (key == "aliases") aliases.AddRange(ParseInlineList(val));
            else if (key == "categories" || key == "tags") categories.AddRange(ParseInlineList(val));
        }
        return body;
    }

    private static IEnumerable<string> ParseInlineList(string raw)
    {
        string trimmed = raw.Trim().TrimStart('[').TrimEnd(']');
        foreach (string part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string item = part.Trim().Trim('"', '\'');
            if (item.Length > 0) yield return item;
        }
    }

    private static WikiDocument ParsePlainText(string path, string content)
    {
        string title = Path.GetFileNameWithoutExtension(path);
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (normalized.Length <= TxtChunkChars)
        {
            return new WikiDocument
            {
                Title = title,
                Categories = ["Custom"],
                Overview = normalized,
                SourcePath = path
            };
        }

        string[] paragraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var sections = new List<WikiSection>();
        string overview = string.Empty;
        var buf = new StringBuilder();
        int partIdx = 1;

        foreach (string para in paragraphs)
        {
            string trimmed = para.Trim();
            if (trimmed.Length == 0) continue;
            if (buf.Length > 0 && buf.Length + trimmed.Length + 2 > TxtChunkChars)
            {
                if (overview.Length == 0) overview = buf.ToString().Trim();
                else sections.Add(new WikiSection { Heading = string.Create(CultureInfo.InvariantCulture, $"Part {partIdx++}"), Content = buf.ToString().Trim() });
                buf.Clear();
            }
            if (buf.Length > 0) buf.Append("\n\n");
            buf.Append(trimmed);
        }

        if (buf.Length > 0)
        {
            if (overview.Length == 0) overview = buf.ToString().Trim();
            else sections.Add(new WikiSection { Heading = string.Create(CultureInfo.InvariantCulture, $"Part {partIdx}"), Content = buf.ToString().Trim() });
        }

        return new WikiDocument
        {
            Title = title,
            Categories = ["Custom"],
            Overview = overview,
            Sections = sections,
            SourcePath = path
        };
    }

    private static WikiDocument ParseHtml(string path, string html, string? overrideTitle = null)
    {
        string title = overrideTitle ?? Path.GetFileNameWithoutExtension(path);
        string cleaned = ScriptStyleRegex().Replace(html, " ");
        MatchCollection matches = HtmlHeadingRegex().Matches(cleaned);
        if (matches.Count == 0)
        {
            return new WikiDocument
            {
                Title = title,
                Categories = ["Custom"],
                Overview = CleanHtmlText(cleaned),
                SourcePath = path
            };
        }

        string overview = CleanHtmlText(cleaned[..matches[0].Index]);
        var sections = new List<WikiSection>(matches.Count);
        for (int i = 0; i < matches.Count; i++)
        {
            string heading = CleanHtmlText(matches[i].Groups[2].Value);
            int contentStart = matches[i].Index + matches[i].Length;
            int contentEnd = i + 1 < matches.Count ? matches[i + 1].Index : cleaned.Length;
            string body = CleanHtmlText(cleaned[contentStart..contentEnd]);

            if (i == 0 && matches[i].Groups[1].Value == "1" && overrideTitle == null && overview.Length == 0 && heading.Length > 0)
            {
                title = heading;
                overview = body;
            }
            else if (heading.Length > 0 || body.Length > 0)
            {
                sections.Add(new WikiSection { Heading = heading, Content = body });
            }
        }

        return new WikiDocument
        {
            Title = title,
            Categories = ["Custom"],
            Overview = overview,
            Sections = sections,
            SourcePath = path
        };
    }

    private static List<WikiDocument> ParseXml(string path)
    {
        XDocument xdoc;
        try
        {
            xdoc = XDocument.Load(path);
        }
        catch (XmlException)
        {
            return [ParsePlainText(path, File.ReadAllText(path, Encoding.UTF8))];
        }

        XElement? root = xdoc.Root;
        if (root == null) return [];

        if (string.Equals(root.Name.LocalName, "Defs", StringComparison.OrdinalIgnoreCase))
        {
            var docs = new List<WikiDocument>();
            foreach (XElement def in root.Elements())
            {
                string defName = def.Element("defName")?.Value.Trim() ?? string.Empty;
                string label = def.Element("label")?.Value.Trim() ?? string.Empty;
                string description = def.Element("description")?.Value.Trim() ?? string.Empty;
                if (defName.Length == 0 && label.Length == 0) continue;

                string title = label.Length > 0 ? label : defName;
                var aliases = new List<string>();
                if (defName.Length > 0 && !string.Equals(defName, title, StringComparison.OrdinalIgnoreCase))
                    aliases.Add(defName);

                var infobox = new Dictionary<string, string>(StringComparer.Ordinal) { ["defType"] = def.Name.LocalName };
                if (defName.Length > 0) infobox["defName"] = defName;

                docs.Add(new WikiDocument
                {
                    Title = title,
                    Aliases = aliases,
                    Categories = ["XML Def", def.Name.LocalName],
                    Infobox = infobox,
                    Overview = description,
                    SourcePath = path
                });
            }
            if (docs.Count > 0) return docs;
        }

        string text = string.Join('\n', root.Descendants()
            .Where(e => !e.HasElements && !string.IsNullOrWhiteSpace(e.Value))
            .Select(e => e.Name.LocalName + ": " + e.Value.Trim()));
        return [ParsePlainText(path, text)];
    }

    private static WikiDocument ParseDocx(string path)
    {
        string title = Path.GetFileNameWithoutExtension(path);
        using ZipArchive archive = ZipFile.OpenRead(path);
        ZipArchiveEntry? entry = archive.GetEntry("word/document.xml");
        if (entry == null)
            return new WikiDocument { Title = title, Categories = ["Custom"], SourcePath = path };

        using Stream stream = entry.Open();
        XDocument xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var overview = new StringBuilder();
        var sections = new List<WikiSection>();
        string? currentHeading = null;
        var currentBody = new StringBuilder();

        foreach (XElement p in xdoc.Descendants(w + "p"))
        {
            string paraText = string.Concat(p.Descendants(w + "t").Select(t => t.Value)).Trim();
            if (paraText.Length == 0) continue;

            string style = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? string.Empty;
            bool isHeading = style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
                || style.StartsWith("Title", StringComparison.OrdinalIgnoreCase);

            if (isHeading)
            {
                if (overview.Length == 0 && sections.Count == 0 && currentHeading == null && string.Equals(title, Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal))
                {
                    title = paraText;
                    continue;
                }
                FlushSection(currentHeading, currentBody, sections);
                currentHeading = paraText;
                currentBody.Clear();
            }
            else if (currentHeading == null)
            {
                overview.AppendLine(paraText);
            }
            else
            {
                currentBody.AppendLine(paraText);
            }
        }

        FlushSection(currentHeading, currentBody, sections);
        return new WikiDocument
        {
            Title = title,
            Categories = ["Custom"],
            Overview = overview.ToString().Trim(),
            Sections = sections,
            SourcePath = path
        };
    }

    private static WikiDocument ParseEpub(string path)
    {
        string title = Path.GetFileNameWithoutExtension(path);
        using ZipArchive archive = ZipFile.OpenRead(path);
        ZipArchiveEntry? containerEntry = archive.GetEntry("META-INF/container.xml");
        if (containerEntry == null)
            return new WikiDocument { Title = title, Categories = ["Custom"], SourcePath = path };

        string? opfPath;
        using (Stream cs = containerEntry.Open())
        {
            XDocument cdoc = XDocument.Load(cs);
            opfPath = cdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
        }
        if (string.IsNullOrWhiteSpace(opfPath))
            return new WikiDocument { Title = title, Categories = ["Custom"], SourcePath = path };

        ZipArchiveEntry? opfEntry = archive.GetEntry(opfPath);
        if (opfEntry == null)
            return new WikiDocument { Title = title, Categories = ["Custom"], SourcePath = path };

        XDocument opfDoc;
        using (Stream os = opfEntry.Open()) opfDoc = XDocument.Load(os);

        string? metaTitle = opfDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value.Trim();
        if (!string.IsNullOrWhiteSpace(metaTitle)) title = metaTitle;

        string opfDir = Path.GetDirectoryName(opfPath)?.Replace('\\', '/') ?? string.Empty;
        var manifest = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement item in opfDoc.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            string? id = item.Attribute("id")?.Value;
            string? href = item.Attribute("href")?.Value;
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(href))
                manifest[id] = string.IsNullOrEmpty(opfDir) ? href : opfDir + "/" + href;
        }

        var sections = new List<WikiSection>();
        var overview = new StringBuilder();
        int chapterIdx = 1;

        foreach (XElement itemRef in opfDoc.Descendants().Where(e => e.Name.LocalName == "itemref"))
        {
            string? idref = itemRef.Attribute("idref")?.Value;
            if (string.IsNullOrWhiteSpace(idref) || !manifest.TryGetValue(idref, out string? chapterPath)) continue;

            ZipArchiveEntry? chapEntry = archive.GetEntry(Uri.UnescapeDataString(chapterPath));
            if (chapEntry == null) continue;

            using var reader = new StreamReader(chapEntry.Open(), Encoding.UTF8);
            WikiDocument chapDoc = ParseHtml(path, reader.ReadToEnd(), overrideTitle: string.Create(CultureInfo.InvariantCulture, $"Chapter {chapterIdx++}"));
            if (overview.Length == 0 && !string.IsNullOrWhiteSpace(chapDoc.Overview))
                overview.Append(chapDoc.Overview);
            else if (!string.IsNullOrWhiteSpace(chapDoc.Overview))
                sections.Add(new WikiSection { Heading = chapDoc.Title, Content = chapDoc.Overview });

            sections.AddRange(chapDoc.Sections);
        }

        return new WikiDocument
        {
            Title = title,
            Categories = ["Custom", "EPUB"],
            Overview = overview.ToString().Trim(),
            Sections = sections,
            SourcePath = path
        };
    }

    private static void FlushSection(string? heading, StringBuilder body, List<WikiSection> sections)
    {
        if (heading == null) return;
        string content = body.ToString().Trim();
        if (heading.Length > 0 || content.Length > 0)
            sections.Add(new WikiSection { Heading = heading, Content = content });
    }

    private static string CleanHtmlText(string raw)
    {
        string noTags = HtmlTagRegex().Replace(raw, "\n");
        string decoded = WebUtility.HtmlDecode(noTags);
        string collapsed = HorizontalSpaceRegex().Replace(decoded, " ");
        return ExcessNewlineRegex().Replace(collapsed, "\n\n").Trim();
    }

    private static WikiDocument WithSource(WikiDocument doc, string sourcePath)
    {
        if (!string.IsNullOrEmpty(doc.SourcePath)) return doc;
        return new WikiDocument
        {
            Id = doc.Id,
            Title = doc.Title,
            Aliases = doc.Aliases,
            ZhHints = doc.ZhHints,
            Categories = doc.Categories,
            Infobox = doc.Infobox,
            Overview = doc.Overview,
            Sections = doc.Sections,
            SourcePath = sourcePath
        };
    }
}
