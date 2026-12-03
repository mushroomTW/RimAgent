using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace RimAgent.UI;

public sealed class SlashCommand
{
    public string Name { get; }
    public bool TakesArgs { get; }
    public string DescriptionKey { get; }
    public IReadOnlyList<SlashCommand> Subcommands { get; }

    public SlashCommand(string name, bool takesArgs, string descriptionKey, IReadOnlyList<SlashCommand>? subcommands = null)
    {
        Name = name;
        TakesArgs = takesArgs;
        DescriptionKey = descriptionKey;
        Subcommands = subcommands ?? [];
    }
}

public enum GoalAction
{
    List,
    Add,
    Clear,
    Pause,
    Resume,
    Draft,
    Manage
}

/// <summary>純字串邏輯，不得碰 Verse（供單元測試）。</summary>
public static class SlashCommands
{
    public static readonly SlashCommand Goal = new("goal", takesArgs: true, "RimAgent.Slash.Goal",
    [
        new("pause", takesArgs: false, "RimAgent.Slash.Goal.Pause"),
        new("resume", takesArgs: false, "RimAgent.Slash.Goal.Resume"),
        new("clear", takesArgs: false, "RimAgent.Slash.Goal.Clear"),
        new("draft", takesArgs: true, "RimAgent.Slash.Goal.Draft")
    ]);
    public static readonly SlashCommand Clear = new("clear", takesArgs: false, "RimAgent.Slash.Clear");
    public static readonly SlashCommand Compact = new("compact", takesArgs: false, "RimAgent.Slash.Compact");
    public static readonly SlashCommand Stop = new("stop", takesArgs: false, "RimAgent.Slash.Stop");

    /// <summary>復原不是指令：狀態列在有可復原的操作時顯示按鈕（見 Window_Agent.DrawUndoButton）。</summary>
    public static readonly IReadOnlyList<SlashCommand> All = [Goal, Clear, Compact, Stop];

    public static bool IsTypingName([NotNullWhen(true)] string? input)
    {
        return input != null && input.Length > 0 && input[0] == '/' && input.IndexOf(' ', StringComparison.Ordinal) < 0;
    }

    public static List<SlashCommand> Match(string? input)
    {
        if (!IsTypingName(input)) return [];
        string prefix = input.Substring(1);
        return [.. All.Where(c => c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
    }

    public static bool TryGetSubcommandToken(string? input, [NotNullWhen(true)] out SlashCommand? parent, out string prefix)
    {
        parent = null;
        prefix = string.Empty;
        if (string.IsNullOrEmpty(input) || input[0] != '/') return false;
        int space = input.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0) return false;
        string rest = input.Substring(space + 1);
        if (rest.IndexOfAny([' ', '\t', '\r', '\n']) >= 0) return false;
        string name = input.Substring(1, space - 1);
        parent = All.FirstOrDefault(c => c.Subcommands.Count > 0 && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        prefix = rest;
        return parent != null;
    }

    public static List<SlashCommand> MatchSubcommands(string? input)
    {
        if (!TryGetSubcommandToken(input, out SlashCommand? parent, out string prefix)) return [];
        return [.. parent.Subcommands.Where(c => c.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
    }

    public static bool TryParse(string? input, out SlashCommand? command, out string args)
    {
        args = string.Empty;
        string text = (input ?? string.Empty).Trim();
        if (text.Length == 0 || text[0] != '/')
        {
            command = null;
            return false;
        }
        int space = text.IndexOf(' ', StringComparison.Ordinal);
        string name = space < 0 ? text.Substring(1) : text.Substring(1, space - 1);
        args = space < 0 ? string.Empty : text.Substring(space + 1).Trim();
        command = All.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    public static bool TryGetSkillToken([NotNullWhen(true)] string? input, out string prefix, out int start)
    {
        prefix = string.Empty;
        start = -1;
        if (string.IsNullOrEmpty(input)) return false;
        int space = input.LastIndexOfAny([' ', (char)9, (char)10]);
        start = space + 1;
        if (start >= input.Length || input[start] != '$') return false;
        prefix = input.Substring(start + 1);
        return true;
    }

    public static List<string> MatchSkills(string? input, IEnumerable<string?>? skillNames)
    {
        if (!TryGetSkillToken(input, out string prefix, out _) || skillNames == null) return [];
        return [.. skillNames
            .OfType<string>()
            .Select(n => n.Trim())
            .Where(n => n.Length > 0 && n.IndexOfAny([' ', (char)9]) < 0
                        && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// 對齊 Codex `/goal`：無參數檢視、文字新增、pause／resume／clear；另加 draft 起草。
    /// 編輯與移除改由目標列處理；舊格式（show／edit／remove 單獨或後接序號）導向目標列，避免誤加成目標，其餘照常新增。
    /// </summary>
    public static GoalAction ParseGoal(string? args, out string text)
    {
        text = (args ?? string.Empty).Trim();
        if (text.Length == 0) return GoalAction.List;

        int space = text.IndexOfAny([' ', '\t', '\r', '\n']);
        string head = (space < 0 ? text : text.Substring(0, space)).ToLowerInvariant();
        string rest = space < 0 ? string.Empty : text.Substring(space + 1).Trim();
        switch (head)
        {
            case "pause" when rest.Length == 0: return GoalAction.Pause;
            case "resume" when rest.Length == 0: return GoalAction.Resume;
            case "clear" when rest.Length == 0: return GoalAction.Clear;
            case "draft":
                text = rest;
                return GoalAction.Draft;
            case "show" or "edit" or "remove" when rest.Length == 0 || char.IsAsciiDigit(rest[0]):
                return GoalAction.Manage;
            default:
                return GoalAction.Add;
        }
    }
}
