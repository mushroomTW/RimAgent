using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RimAgent.Agent;

/// <summary>主模型照 Prompts/Recap.md 附在回覆尾端的摘要區塊；存成「摘要\n- 步驟」。</summary>
public static partial class RunRecap
{
    public const int MaxSteps = 3;
    private const string Open = "<recap>";
    private const string Close = "</recap>";

    /// <summary>回傳拿掉區塊後的回覆；沒有區塊或區塊是空的，<paramref name="recap"/> 為 null。</summary>
    public static string Split(string? reply, out string? recap)
    {
        recap = null;
        if (string.IsNullOrEmpty(reply)) return reply ?? string.Empty;
        int start = reply.LastIndexOf(Open, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return reply;
        int bodyStart = start + Open.Length;
        int end = reply.IndexOf(Close, bodyStart, StringComparison.OrdinalIgnoreCase);
        string body = end < 0 ? reply[bodyStart..] : reply[bodyStart..end];
        string after = end < 0 ? string.Empty : reply[(end + Close.Length)..];
        (string summary, IReadOnlyList<string> steps) = Parse(body);
        if (summary.Length > 0 || steps.Count > 0)
        {
            recap = string.Join('\n', new[] { summary }.Where(s => s.Length > 0).Concat(steps.Select(s => "- " + s)));
        }
        return (reply[..start].TrimEnd() + "\n" + after.Trim()).Trim();
    }

    public static (string Summary, IReadOnlyList<string> Steps) Parse(string? recap)
    {
        var summary = new List<string>();
        var steps = new List<string>();
        foreach (string raw in (recap ?? string.Empty).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            Match bullet = Bullet.Match(line);
            if (!bullet.Success)
            {
                summary.Add(line);
                continue;
            }
            string step = line[bullet.Length..].Trim();
            if (step.Length > 0 && steps.Count < MaxSteps) steps.Add(step);
        }
        return (string.Join(' ', summary), steps);
    }

    [GeneratedRegex(@"^(?:[-*•]|\d+[.)])\s+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Bullet { get; }
}
