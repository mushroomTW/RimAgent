#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RimAgent.InGameTests;

/// <summary>Benchmark 判分與統計的純字串邏輯；單元測試以連結方式編進 RimAgent.Tests。</summary>
internal static partial class BenchmarkScoring
{
    /// <summary>回覆裡接在「天、日、day」前的數字；全形數字先轉半形。</summary>
    internal static IEnumerable<float> Days(string? reply) =>
        reply == null
            ? []
            : DaysPattern.Matches(reply.Normalize(NormalizationForm.FormKC))
                .Select(m => float.TryParse(m.Groups["days"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float days) ? days : (float?)null)
                .Where(d => d.HasValue)
                .Select(d => d!.Value);

    /// <summary>回覆裡接在「點、榮譽、honor」前的整數；只找任意數字的話，列出的頭銜價格也能碰巧過關。全形數字先轉半形。</summary>
    internal static IEnumerable<int> HonorAmounts(string? reply) =>
        reply == null
            ? []
            : HonorPattern.Matches(reply.Normalize(NormalizationForm.FormKC))
                .Select(m => int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : (int?)null)
                .Where(n => n.HasValue)
                .Select(n => n!.Value);

    /// <summary>去掉空白、全形括號與逗號轉半形，座標才能寫成 (x,z) 比對。</summary>
    internal static string FlattenCoordinates(string? reply) =>
        (reply ?? string.Empty).Normalize(NormalizationForm.FormKC).Replace(" ", string.Empty, StringComparison.Ordinal);

    /// <summary>回覆寫出幾個不同座標；照抄指令裡的 <paramref name="ignored"/> 不算，除非它就是 <paramref name="answer"/>。</summary>
    internal static int DistinctCells(string flat, string answer, IReadOnlyCollection<string> ignored) =>
        CoordinatePattern.Matches(flat).Select(m => m.Value).Where(v => v == answer || !ignored.Contains(v)).Distinct(StringComparer.Ordinal).Count();

    /// <summary>成對差的平均與 95% 百分位信賴區間；固定種子，同一份結果每次算出一樣的區間。</summary>
    internal static (double Mean, double Low, double High) PairedBootstrap(IReadOnlyList<int> diffs, int samples = 10000)
    {
#pragma warning disable S2245 // 重抽樣只要可重現，不需要密碼學等級的亂數。
        var random = new Random(17);
#pragma warning restore S2245
        var means = new double[samples];
        for (int s = 0; s < samples; s++)
        {
            int sum = 0;
            for (int i = 0; i < diffs.Count; i++) sum += diffs[random.Next(diffs.Count)];
            means[s] = (double)sum / diffs.Count;
        }
        Array.Sort(means);
        return (diffs.Average(), means[(int)(samples * 0.025)], means[(int)(samples * 0.975) - 1]);
    }

    /// <summary>
    /// 同一組題目跑多輪的總結：整體通過率、以題目為單位重抽樣的 95% 信賴區間，以及沒有每輪都過的題目。
    /// 同一題各輪的結果高度相關，逐輪逐題當獨立樣本會把區間算得太窄。
    /// </summary>
    internal static string RoundsSummary(IReadOnlyList<IReadOnlyDictionary<string, bool?>> rounds, int samples = 10000)
    {
        List<(string Id, int Passed, int Valid)> tasks = [.. rounds.SelectMany(r => r)
            .Where(p => p.Value.HasValue)
            .GroupBy(p => p.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count(p => p.Value == true), g.Count()))];
        if (tasks.Count == 0) return string.Create(CultureInfo.InvariantCulture, $"{rounds.Count} rounds, no valid results");
#pragma warning disable S2245 // 重抽樣只要可重現，不需要密碼學等級的亂數。
        var random = new Random(17);
#pragma warning restore S2245
        var rates = new double[samples];
        for (int s = 0; s < samples; s++)
        {
            int passed = 0, valid = 0;
            for (int i = 0; i < tasks.Count; i++)
            {
                (_, int p, int v) = tasks[random.Next(tasks.Count)];
                passed += p;
                valid += v;
            }
            rates[s] = (double)passed / valid;
        }
        Array.Sort(rates);
        int totalPassed = tasks.Sum(t => t.Passed);
        int totalValid = tasks.Sum(t => t.Valid);
        string unstable = string.Join(", ", tasks.Where(t => t.Passed < t.Valid).Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Id} {t.Passed}/{t.Valid}")));
        return string.Create(CultureInfo.InvariantCulture,
            $"{rounds.Count} rounds, passed {totalPassed}/{totalValid} ({100.0 * totalPassed / totalValid:0.0}%, 95% CI {rates[(int)(samples * 0.025)] * 100:0.0}-{rates[(int)(samples * 0.975) - 1] * 100:0.0}%), not always passed: {(unstable.Length == 0 ? "none" : unstable)}");
    }

    /// <summary>從 load_skill 的格式化引數（如 skillName=food-security）取出技能名；相容舊 skill=。</summary>
    internal static string? ParseLoadedSkill(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return null;
        Match match = LoadedSkillPattern.Match(arguments);
        if (match.Success) return match.Groups["name"].Value.Trim();
        return arguments.Trim();
    }

    /// <summary>接在「天、日、day」前的數字；只要求有數字的話，回覆裡的殖民者人數也能過關。</summary>
    [GeneratedRegex(@"(?<days>[0-9]+(?:\.[0-9]+)?)\s*(?:天|日|days?\b)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DaysPattern { get; }

    [GeneratedRegex(@"(?:^|,\s*)(?:skillName|skill)\s*=\s*(?<name>[^,]+)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LoadedSkillPattern { get; }

    [GeneratedRegex(@"(?<![0-9.])(?<n>[0-9]+)\s*(?:more\s+)?(?:點|点|榮譽|荣誉|honor\b|favor\b)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HonorPattern { get; }

    [GeneratedRegex(@"\([0-9]+,[0-9]+\)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CoordinatePattern { get; }
}
