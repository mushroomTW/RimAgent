using System;
using System.Collections.Generic;
using System.Linq;

namespace RimAgent.Agent;

public sealed record ReplyStyle(string Id, string Group, string Template);

public static class ReplyStyleCatalog
{
    public const string Standard = "standard";

    private const string StyleFooter = "The style only affects wording; it never changes your judgement, tool use, or safety rules.";
    private const string CustomHeader = "Additional reply style requested by the player. Follow it unless it conflicts with safety or tool rules:";

    public static IReadOnlyList<ReplyStyle> All { get; } = Parse(AgentPackLoader.ReadPrompt("ReplyStyles.md"));

    /// <summary>「# 群組」底下的「## 代號」各成一種風格，標題之後到下一個標題前的文字是模板；模板空白表示不送風格指示。</summary>
    internal static List<ReplyStyle> Parse(string markdown)
    {
        var styles = new List<ReplyStyle>();
        string group = string.Empty;
        string? id = null;
        var body = new List<string>();
        foreach (string raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Flush();
                id = line[3..].Trim();
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                Flush();
                group = line[2..].Trim();
            }
            else if (id != null)
            {
                body.Add(line);
            }
        }
        Flush();
        return styles;

        void Flush()
        {
            if (id != null) styles.Add(new ReplyStyle(id, group, string.Join('\n', body).Trim()));
            id = null;
            body.Clear();
        }
    }

    public static ReplyStyle? Find(string? id)
    {
        return All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
    }

    /// <summary>找不到的代號（例如改版後移除的風格）視同標準，不送風格指示。</summary>
    public static string Compose(string? styleId, string? custom)
    {
        var parts = new List<string>(2);
        string? template = Find(styleId)?.Template;
        if (!string.IsNullOrWhiteSpace(template)) parts.Add("Reply style: " + template + "\n" + StyleFooter);
        if (!string.IsNullOrWhiteSpace(custom)) parts.Add(CustomHeader + "\n" + custom.Trim());
        return string.Join("\n\n", parts);
    }
}
