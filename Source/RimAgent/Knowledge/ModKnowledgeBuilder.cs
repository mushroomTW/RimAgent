using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RimAgent.Knowledge;

public sealed record ModDefText(string ModName, string Kind, string DefName, string Label, string Text, string OriginalLabel = "", string OriginalText = "", IReadOnlyList<ModRelation>? Relations = null, string Category = "");

public sealed record ModRelation(string Name, IReadOnlyList<string> Targets);

public sealed record ModInterfaceText(string ModName, string Key, string Text, string OriginalText = "");

public sealed record GeneratedKnowledge(Func<string> Stamp, Func<IReadOnlyList<WikiDocument>> Build);

public static class ModKnowledgeBuilder
{
    private const int MinInterfaceChars = 50;
    private const int MinInterfaceCjkChars = 20;
    private const int MaxRelationTargets = 12;
    private const string OriginalHeading = "Original text";

    public static IReadOnlyList<WikiDocument> Build(IEnumerable<ModDefText> defs, IEnumerable<ModInterfaceText> interfaceTexts)
    {
        List<ModDefText> described = [.. defs.Where(d => !string.IsNullOrWhiteSpace(d.Text))];
        HashSet<string> sharedLabels = Repeated(described.SelectMany(Labels));
        HashSet<string> sharedDefNames = Repeated(described.Select(d => d.DefName));
        // 沒有遊玩內容的模組（漢化、介面、開發工具），介面文字只是選項說明，收了會稀釋搜尋結果。
        var contentMods = new HashSet<string>(described.Select(d => d.ModName), StringComparer.Ordinal);

        return
        [
            .. described.Select(d => ToDocument(d, sharedLabels, sharedDefNames)),
            .. interfaceTexts
                .Where(t => contentMods.Contains(t.ModName) && IsExplanation(t.Text))
                .GroupBy(t => t.ModName, StringComparer.Ordinal)
                .Select(ToInterfaceDocument)
        ];
    }

    private static WikiDocument ToDocument(ModDefText def, HashSet<string> sharedLabels, HashSet<string> sharedDefNames)
    {
        string label = def.Label.Trim();
        bool hasLabel = label.Length > 0 && !string.Equals(label, def.DefName, StringComparison.OrdinalIgnoreCase);
        // 不同類型的 Def 可以共用 defName；標題要帶類型才分得開。
        string id = sharedDefNames.Contains(def.DefName) ? $"{def.DefName}, {def.Kind}" : def.DefName;
        return new WikiDocument
        {
            Title = hasLabel ? $"{label} ({id})" : id,
            // 同名的 Def 不登記別名，wiki_read 才會列出候選而不是任選一個。
            Aliases = [.. Labels(def).Where(l => !sharedLabels.Contains(l)), .. sharedDefNames.Contains(def.DefName) ? (string[])[] : [def.DefName]],
            Infobox = Infobox(def),
            // 放在 Overview 而不另開段落：多跳檢索只從命中的區塊往外連，說明命中時才能一併連到關聯條目。
            Overview = string.Join('\n', RelationLines(def).Prepend(def.Text.Trim())),
            Sections = IsTranslated(def.Text, def.OriginalText) ? [new WikiSection { Heading = OriginalHeading, Content = def.OriginalText.Trim() }] : [],
            IsModContent = true
        };
    }

    private static Dictionary<string, string> Infobox(ModDefText def)
    {
        var infobox = new Dictionary<string, string>(StringComparer.Ordinal) { ["Mod"] = def.ModName, ["Type"] = def.Kind };
        if (def.Category.Length > 0) infobox["Category"] = def.Category;
        return infobox;
    }

    private static IEnumerable<string> RelationLines(ModDefText def) =>
        (def.Relations ?? []).Where(r => r.Targets.Count > 0).Select(r =>
            $"{r.Name}: {string.Join(", ", r.Targets.Take(MaxRelationTargets))}"
            + (r.Targets.Count > MaxRelationTargets ? string.Create(CultureInfo.InvariantCulture, $" and {r.Targets.Count - MaxRelationTargets} more") : string.Empty));

    private static WikiDocument ToInterfaceDocument(IGrouping<string, ModInterfaceText> mod) => new()
    {
        Title = $"{mod.Key} interface text",
        Infobox = new Dictionary<string, string>(StringComparer.Ordinal) { ["Mod"] = mod.Key },
        Sections = [.. mod.Select(t => new WikiSection { Heading = t.Key, Content = IsTranslated(t.Text, t.OriginalText) ? $"{t.Text.Trim()}\n{t.OriginalText.Trim()}" : t.Text.Trim() })],
        IsModContent = true
    };

    private static IEnumerable<string> Labels(ModDefText def) =>
        new[] { def.Label.Trim(), def.OriginalLabel.Trim() }
            .Where(l => l.Length > 0 && !string.Equals(l, def.DefName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> Repeated(IEnumerable<string> names) =>
        names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsTranslated(string text, string original) =>
        !string.IsNullOrWhiteSpace(original) && !string.Equals(text.Trim(), original.Trim(), StringComparison.Ordinal);

    private static bool IsExplanation(string text) =>
        text.Trim().Length >= (WikiBm25Index.ContainsCjk(text) ? MinInterfaceCjkChars : MinInterfaceChars);
}
