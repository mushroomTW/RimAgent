using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RimAgent.Tools;

internal static class ChineseScript
{
    // .NET 沒有跨平台的繁簡轉換；對照表由 Windows LCMapStringEx（LCMAP_SIMPLIFIED_CHINESE）
    // 對 U+4E00–U+9FFF 逐字產生：第一行繁體、第二行對應的簡體。只做單字對應，不處理詞彙差異。
    private static readonly Dictionary<char, char> ToSimplified = Load();

    public static string Fold(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        StringBuilder? folded = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (!ToSimplified.TryGetValue(text[i], out char simplified)) continue;
            folded ??= new StringBuilder(text);
            folded[i] = simplified;
        }
        return folded?.ToString() ?? text;
    }

    private static Dictionary<char, char> Load()
    {
        using Stream? stream = typeof(ChineseScript).Assembly.GetManifestResourceStream("RimAgent.ChineseVariants.txt");
        if (stream == null) return [];
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string traditional = reader.ReadLine() ?? string.Empty;
        string simplified = reader.ReadLine() ?? string.Empty;
        var map = new Dictionary<char, char>(traditional.Length);
        for (int i = 0; i < traditional.Length && i < simplified.Length; i++) map[traditional[i]] = simplified[i];
        return map;
    }
}
