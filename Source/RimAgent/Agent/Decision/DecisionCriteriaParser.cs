using System;
using System.Collections.Generic;

namespace RimAgent.Agent;

internal static class DecisionCriteriaParser
{
    /// <summary>依「## 標題」切出各章節的內文行；鍵為小寫標題，第一個標題之前的內容略過。</summary>
    internal static Dictionary<string, List<string>> SplitSections(string markdown)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        foreach (string line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                current = [];
                sections[trimmed.Substring(3).Trim().ToLowerInvariant()] = current;
            }
            else
            {
                current?.Add(line);
            }
        }
        return sections;
    }

    /// <summary>解析 noul 區段：「true:」「false:」行取代對應敘述，其餘非空行合併為說明。</summary>
    internal static void ParseNoulSection(List<string> lines, ref string instructions, ref string whenTrue, ref string whenFalse)
    {
        var instLines = new List<string>();
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("true:", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("true：", StringComparison.OrdinalIgnoreCase))
            {
                whenTrue = trimmed.Substring(5).Trim();
            }
            else if (trimmed.StartsWith("false:", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("false：", StringComparison.OrdinalIgnoreCase))
            {
                whenFalse = trimmed.Substring(6).Trim();
            }
            else if (!string.IsNullOrEmpty(trimmed))
            {
                instLines.Add(trimmed);
            }
        }
        if (instLines.Count > 0)
        {
            instructions = string.Join('\n', instLines);
        }
    }

    internal static string Section(string tag, string? value)
    {
        return "<" + tag + ">\n" + Escape(value) + "\n</" + tag + ">\n";
    }

    internal static string Escape(string? value)
    {
        return (value ?? string.Empty).Replace("<", "\\<", StringComparison.Ordinal);
    }
}
