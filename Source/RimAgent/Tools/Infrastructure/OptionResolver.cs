using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RimAgent.Tools;

/// <summary>編號或標籤選單選項的共用比對：先比對 1 起序號，其次比對完整標籤，最後比對唯一包含子字串。</summary>
internal static class OptionResolver
{
    public static T? ResolveByNumberOrLabel<T>(
        IReadOnlyList<T> options,
        string? input,
        Func<T, int> getNumber,
        Func<T, string> getLabel) where T : class
    {
        string needle = input?.Trim() ?? string.Empty;
        if (needle.Length == 0) return null;
        if (int.TryParse(needle, CultureInfo.InvariantCulture, out int number))
        {
            return options.FirstOrDefault(o => getNumber(o) == number);
        }
        T? exact = options.FirstOrDefault(o => string.Equals(getLabel(o), needle, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;
        List<T> partial = [.. options.Where(o => getLabel(o).Contains(needle, StringComparison.OrdinalIgnoreCase))];
        return partial.Count == 1 ? partial[0] : null;
    }
}
