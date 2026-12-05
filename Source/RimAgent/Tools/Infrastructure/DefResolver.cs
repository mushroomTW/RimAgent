using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RimAgent.Game;

namespace RimAgent.Tools;

public static partial class DefResolver
{
    private const int MaxListedCandidates = 10;
    private const int MaxSuggestions = 5;
    private const int MinWordLength = 3;
    private const string NoMatchPrefix = "no ";

    public static Result<DefInfo> Resolve(string input, IReadOnlyList<DefInfo> candidates, string kindLabel, string defPrefix = "")
    {
        return Resolve(input, candidates, kindLabel, defPrefix, out _);
    }

    /// <param name="ambiguous">名稱對到多個時的所有候選；其他結果為空。</param>
    /// <param name="abbreviations">接受省略中間字詞的 defName；會動手的工具不要開，免得做到別的東西上。</param>
    public static Result<DefInfo> Resolve(string input, IReadOnlyList<DefInfo> candidates, string kindLabel, string defPrefix, out IReadOnlyList<DefInfo> ambiguous, bool abbreviations = false)
    {
        Result<DefInfo> result = ResolveInScript(input, candidates, kindLabel, defPrefix, out ambiguous, abbreviations);
        return IsNoMatch(result) ? ResolveScriptFolded(input, candidates, kindLabel, defPrefix, ref ambiguous, abbreviations) ?? result : result;
    }

    // 玩家常用繁體下指令，遊戲名稱卻是簡體（或反過來），兩邊都折成簡體再比一次。
    private static Result<DefInfo>? ResolveScriptFolded(string input, IReadOnlyList<DefInfo> candidates, string kindLabel, string defPrefix, ref IReadOnlyList<DefInfo> ambiguous, bool abbreviations)
    {
        string original = (input ?? string.Empty).Trim();
        if (!original.Any(IsCjk)) return null;
        string needle = ChineseScript.Fold(original);
        List<DefInfo> folded = [.. candidates.Select(c => new DefInfo(c.DefName, ChineseScript.Fold(c.Label)) { Note = c.Note })];
        if (needle == original && !folded.Where((f, i) => !ReferenceEquals(f.Label, candidates[i].Label)).Any()) return null;

        Result<DefInfo> result = ResolveInScript(needle, folded, kindLabel, defPrefix, out IReadOnlyList<DefInfo> foldedAmbiguous, abbreviations);
        // 折過的 Closest 才找得到跨字體的近似名稱；訊息裡仍寫玩家原本的字。
        if (IsNoMatch(result)) return Result<DefInfo>.Fail(result.Error.Replace($"\"{needle}\"", $"\"{original}\"", StringComparison.Ordinal));
        DefInfo Original(DefInfo f) => candidates[folded.IndexOf(f)];
        ambiguous = [.. foldedAmbiguous.Select(Original)];
        if (result.Success) return Result<DefInfo>.Ok(Original(result.Value));
        return ambiguous.Count > 0 ? Ambiguous(original, [.. ambiguous], kindLabel, out ambiguous) : result;
    }

    private static Result<DefInfo> ResolveInScript(string input, IReadOnlyList<DefInfo> candidates, string kindLabel, string defPrefix, out IReadOnlyList<DefInfo> ambiguous, bool abbreviations)
    {
        ambiguous = [];
        string needle = (input ?? string.Empty).Trim();
        if (needle.Length == 0)
        {
            return Result<DefInfo>.Fail($"Error: {kindLabel} name is empty.");
        }

        List<DefInfo> exactDef = [.. candidates.Where(c => string.Equals(c.DefName, needle, StringComparison.OrdinalIgnoreCase))];
        if (exactDef.Count == 1) return Result<DefInfo>.Ok(exactDef[0]);

        List<DefInfo> exactLabel = [.. candidates.Where(c => string.Equals(c.Label, needle, StringComparison.OrdinalIgnoreCase))];
        if (exactLabel.Count == 1) return Result<DefInfo>.Ok(exactLabel[0]);
        if (exactLabel.Count > 1) return Ambiguous(needle, exactLabel, kindLabel, out ambiguous);

        // 「simple research bench」要的是 SimpleResearchBench，不是也含這幾個字的 AncientSimpleResearchBench；
        // 有 defPrefix 時「corn」要的是 Plant_Corn，不是 Plant_Fibercorn；混合清單不能拿掉前綴，否則會蓋掉 RawCorn。
        string compactExact = Compact(needle);
        List<DefInfo> sameName = [.. candidates.Where(c => IsSameCompactName(c, compactExact, Compact(defPrefix)))];
        if (sameName.Count == 1) return Result<DefInfo>.Ok(sameName[0]);

        List<DefInfo> prefix = [.. candidates.Where(c => StartsWith(c.DefName, needle) || StartsWith(c.Label, needle))];
        if (prefix.Count == 1) return Result<DefInfo>.Ok(prefix[0]);
        if (prefix.Count > 1) return Ambiguous(needle, prefix, kindLabel, out ambiguous);

        List<DefInfo> contains = TryMatchContains(candidates, needle);
        if (contains.Count == 1) return Result<DefInfo>.Ok(contains[0]);
        if (contains.Count > 1) return Ambiguous(needle, contains, kindLabel, out ambiguous);

        // 忽略空白、底線、連字號再比一次：非英文遊戲的 label 是在地語言，英文只能對 defName，
        // 模型常把 SimpleResearchBench 寫成 "research bench"、Plant_Rice 寫成 "plant rice"。
        List<KeyValuePair<DefInfo, string>> compacted = [.. candidates.Select(c => new KeyValuePair<DefInfo, string>(c, Compact(c.DefName) + "\n" + Compact(c.Label)))];
        List<DefInfo> compact = TryMatchCompact(compacted, needle);
        if (compact.Count == 1) return Result<DefInfo>.Ok(compact[0]);
        if (compact.Count > 1) return Ambiguous(needle, compact, kindLabel, out ambiguous);

        // 「wood floor」要的是 WoodPlankFloor：首尾字詞相同、中間省略，且只有一個這樣的才算。
        List<DefInfo> abbreviated = TryMatchAbbreviation(candidates, needle, abbreviations);
        if (abbreviated.Count == 1) return Result<DefInfo>.Ok(abbreviated[0]);

        return Result<DefInfo>.Fail($"Error: {NoMatchPrefix}{kindLabel} matches \"{needle}\".{Closest(needle, compacted)}");
    }

    private static List<DefInfo> TryMatchAbbreviation(IReadOnlyList<DefInfo> candidates, string needle, bool abbreviations)
    {
        if (!abbreviations) return [];
        string[] parts = SplitWords(needle);
        if (parts.Length <= 1) return [];
        return [.. candidates.Where(c => IsAbbreviation(parts, SplitWords(c.DefName)))];
    }

    private static bool IsSameCompactName(DefInfo candidate, string compactNeedle, string compactPrefix)
    {
        if (compactNeedle.Length == 0) return false;
        return string.Equals(Compact(candidate.DefName), compactNeedle, StringComparison.OrdinalIgnoreCase)
            || (compactPrefix.Length > 0 && string.Equals(Compact(candidate.DefName), compactPrefix + compactNeedle, StringComparison.OrdinalIgnoreCase))
            || string.Equals(Compact(candidate.Label), compactNeedle, StringComparison.OrdinalIgnoreCase);
    }

    private static List<DefInfo> TryMatchContains(IReadOnlyList<DefInfo> candidates, string needle)
    {
        return [.. candidates
            .Where(c => Contains(c.DefName, needle) || Contains(c.Label, needle) ||
                        // 模組 def 常不填 label（Def.label 預設 null）。
                        (!string.IsNullOrEmpty(c.Label) && Contains(needle, c.Label)))];
    }

    private static List<DefInfo> TryMatchCompact(List<KeyValuePair<DefInfo, string>> compacted, string needle)
    {
        string compactNeedle = Compact(needle);
        if (compactNeedle.Length == 0) return [];
        return [.. compacted
            .Where(c => Contains(c.Value, compactNeedle))
            .Select(c => c.Key)];
    }

    public static bool IsNoMatch(Result<DefInfo> result)
    {
        return !result.Success && result.Error != null
            && result.Error.StartsWith("Error: " + NoMatchPrefix, StringComparison.Ordinal);
    }

    /// <summary>找不到時附上最像的候選讓模型換對名稱；一個字詞都沒命中就不附，免得列出無關的東西。</summary>
    private static string Closest(string needle, List<KeyValuePair<DefInfo, string>> compacted)
    {
        List<string> words = [.. Words.Matches(needle).Cast<Match>()
            .SelectMany(m => ClosestTokens(m.Value.ToLowerInvariant()))
            .Distinct(StringComparer.Ordinal)];
        if (words.Count == 0) return string.Empty;

        List<DefInfo> closest = [.. compacted
            .Select(c => new { Def = c.Key, Hits = words.Count(w => Contains(c.Value, w)) })
            .Where(x => x.Hits > 0)
            .OrderByDescending(x => x.Hits)
            .ThenBy(x => x.Def.DefName, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(x => x.Def.DefName, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSuggestions)
            .Select(x => x.Def)];
        if (closest.Count == 0) return string.Empty;
        return " Closest: " + string.Join(", ", closest.Select(d => $"{d.DefName} ({d.Label})")) + ". Use one of these defNames.";
    }

    // 中日韓文字不以空白分詞，整段當一個字詞時「简易研究台」對不到「基础研究台」、「钢材」對不到「钢铁」；改比雙字片段，兩字以下比單字。
    // 其他文字（俄文、德文變音字母）有空白分詞，切片段會讓常見字母組合命中一堆無關的 def，維持整字比對。
    private static IEnumerable<string> ClosestTokens(string word)
    {
        if (!word.Any(IsCjk)) return word.Length >= MinWordLength ? [word] : [];
        if (word.Length <= 2) return word.Select(ch => ch.ToString());
        return Enumerable.Range(0, word.Length - 1).Select(i => word.Substring(i, 2));
    }

    private static bool IsCjk(char c) => c is (>= '぀' and <= '鿿') or (>= '가' and <= '힯') or (>= '豈' and <= '﫿');

    private static string Compact(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return new string([.. text.Where(ch => ch != ' ' && ch != '_' && ch != '-')]);
    }

    private static Result<DefInfo> Ambiguous(string needle, List<DefInfo> matches, string kindLabel, out IReadOnlyList<DefInfo> ambiguous)
    {
        ambiguous = matches;
        string listed = string.Join(", ", matches.Take(MaxListedCandidates).Select(m => $"{m.DefName} ({m.Label}{(m.Note.Length > 0 ? ", " + m.Note : string.Empty)})"));
        string more = matches.Count > MaxListedCandidates ? string.Create(CultureInfo.InvariantCulture, $" and {matches.Count - MaxListedCandidates} more") : string.Empty;
        return Result<DefInfo>.Fail($"Error: \"{needle}\" matches several {kindLabel}s: {listed}{more}. Use the exact defName.");
    }

    private static string[] SplitWords(string text) => [.. Words.Matches(text).Select(m => m.Value.ToLowerInvariant())];

    /// <summary>首尾字詞相同，其餘依序出現。</summary>
    private static bool IsAbbreviation(string[] parts, string[] words)
    {
        if (words.Length < parts.Length || words[0] != parts[0] || words[^1] != parts[^1]) return false;
        int next = 0;
        foreach (string word in words)
        {
            if (next < parts.Length && word == parts[next]) next++;
        }
        return next == parts.Length;
    }

    private static bool StartsWith(string text, string prefix)
    {
        return !string.IsNullOrEmpty(text) && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(string text, string part)
    {
        return !string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(part) && text.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+|[^\x00-\x7F]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Words { get; }
}
