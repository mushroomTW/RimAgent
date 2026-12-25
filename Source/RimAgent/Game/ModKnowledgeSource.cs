using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimAgent.Knowledge;
using RimWorld;
using Verse;
using Verse.Grammar;

namespace RimAgent.Game;

internal static class ModKnowledgeSource
{
    private const string QuestNameKeyword = "questName";
    private const string QuestDescriptionKeyword = "questDescription";

    // 模組清單變更必須重開遊戲；切換語言則在同一個行程內重新載入 Def。
    public static GeneratedKnowledge Knowledge { get; } = new(() => LanguageDatabase.activeLanguage?.folderName ?? string.Empty, Build);

    private static IReadOnlyList<WikiDocument> Build()
    {
        ModContentPack? self = LoadedModManager.GetMod<RimAgentMod>()?.Content;
        List<ModContentPack> mods = [.. LoadedModManager.RunningModsListForReading.Where(m => !m.IsOfficialMod && m != self)];
        ILookup<string, OriginalText> originals = OriginalTexts().ToLookup(o => o.DefName, StringComparer.Ordinal);
        RecipeLinks recipes = RecipeLinks.FromDatabase();
        return ModKnowledgeBuilder.Build(mods.SelectMany(m => DefTexts(m, originals, recipes)), InterfaceTexts(mods));
    }

    private static IEnumerable<ModDefText> DefTexts(ModContentPack mod, ILookup<string, OriginalText> originals, RecipeLinks recipes) =>
        mod.AllDefs.Where(d => IsGameplayDef(d) && IsInUse(d)).Select(d => Describe(mod, d, originals, recipes)).OfType<ModDefText>();

    // 同名 Def 只有最後載入的進 DefDatabase，被取代的仍留在原模組的 AllDefs。
    private static bool IsInUse(Def def) => GenDefDatabase.GetDefSilentFail(DatabaseType(def.GetType()), def.defName, specialCaseForSoundDefs: false) == def;

    // 遊戲只為最上層的非抽象型別建資料庫（GenDefDatabase.AllDefTypesWithDatabases）；模組自訂的子類別登記在父型別底下。
    private static Type DatabaseType(Type defType)
    {
        Type result = defType;
        for (Type? parent = defType.BaseType; parent != null && parent != typeof(Def); parent = parent.BaseType)
        {
            if (!parent.IsAbstract) result = parent;
        }
        return result;
    }

    private static ModDefText? Describe(ModContentPack mod, Def def, ILookup<string, OriginalText> originals, RecipeLinks recipes)
    {
        try
        {
            List<OriginalText> original = [.. originals[def.defName].Where(o => o.DefType.IsInstanceOfType(def))];
            return new ModDefText(
                mod.Name, def.GetType().Name, def.defName, Label(def).StripTags(), Text(def).StripTags(),
                (original.Find(o => o.IsLabel)?.Value ?? string.Empty).StripTags(),
                string.Join('\n', original.Where(o => !o.IsLabel).Select(o => o.Value)).StripTags(),
                Relations(mod, def, recipes), Category(def));
        }
        catch (Exception ex)
        {
            Log.Warning($"[RimAgent] Skipped {def.defName} from {mod.Name} in the knowledge index: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>說明常只寫專有名稱，不寫「這是裝備」；補上英文類別與遊戲語言的分類名稱，用類別才搜得到。</summary>
    private static string Category(Def def)
    {
        if (def is not ThingDef thing) return string.Empty;
        string kind = thing switch
        {
            { IsApparel: true } => "equipment, apparel",
            { IsWeapon: true } => "equipment, weapon",
            _ => thing.category.ToString().ToLowerInvariant()
        };
        return string.Join(", ", (thing.thingCategories ?? []).Select(c => c.label).Where(l => !l.NullOrEmpty()).Prepend(kind).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static List<ModRelation> Relations(ModContentPack mod, Def def, RecipeLinks recipes)
    {
        try
        {
            return [.. ModKnowledgeRelations.Of(def, recipes)];
        }
        catch (Exception ex)
        {
            Log.Warning($"[RimAgent] Skipped the relations of {def.defName} from {mod.Name} in the knowledge index: {ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    private sealed record OriginalText(Type DefType, string DefName, bool IsLabel, string Value);

    /// <summary>翻譯注入時遊戲會留下被換掉的原文；收進來才能用英文查到非英文遊戲裡的內容。</summary>
    private static IEnumerable<OriginalText> OriginalTexts() =>
        from package in LanguageDatabase.activeLanguage?.defInjections ?? []
        from injection in package.injections.Values
        where injection.injected
        from original in OriginalTexts(package.defType, injection)
        select original;

    private static IEnumerable<OriginalText> OriginalTexts(Type defType, DefInjectionPackage.DefInjection injection)
    {
        string[] path = (injection.normalizedPath ?? injection.path).Split('.');
        if (path.Length < 2) return [];
        IEnumerable<string?> texts = injection.IsFullListInjection ? injection.replacedList ?? [] : [injection.replacedString];
        return path[1] switch
        {
            "label" => Entries(texts, isLabel: true),
            "description" or "letterText" or "tips" or "degreeDatas" => Entries(texts, isLabel: false),
            "questNameRules" => Entries(RawRuleTexts(texts, QuestNameKeyword), isLabel: true),
            "questDescriptionRules" => Entries(RawRuleTexts(texts, QuestDescriptionKeyword), isLabel: false),
            _ => []
        };

        IEnumerable<OriginalText> Entries(IEnumerable<string?> values, bool isLabel) =>
            values.OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => new OriginalText(defType, path[0], isLabel, v));
    }

    private static IEnumerable<string> RawRuleTexts(IEnumerable<string?> rawRules, string keyword) =>
        rawRules.OfType<string>().Select(r => r.Split("->", 2))
            .Where(r => r.Length == 2 && r[0].Split('(')[0].Trim() == keyword)
            .Select(r => r[1]);

    private static bool IsGameplayDef(Def def) => def switch
    {
        ThingDef t => t.category is ThingCategory.Item or ThingCategory.Building or ThingCategory.Plant or ThingCategory.Pawn
            && !t.IsBlueprint && !t.IsFrame && !t.IsCorpse,
        // 自動產生的「製作某物」配方，說明只重述產物名稱。
        RecipeDef r => !r.generated,
        TerrainDef or ResearchProjectDef or HediffDef or AbilityDef or GeneDef or XenotypeDef or TraitDef => true,
        FactionDef or SitePartDef or WorldObjectDef or BiomeDef or GameConditionDef => true,
        RoyalTitleDef or RoyalTitlePermitDef or MemeDef or PreceptDef or ScenarioDef or StorytellerDef => true,
        QuestScriptDef or IncidentDef or TipSetDef => true,
        _ => false
    };

    private static string Label(Def def) => def switch
    {
        QuestScriptDef quest => RuleTexts(quest.questNameRules, QuestNameKeyword).FirstOrDefault() ?? def.label ?? string.Empty,
        TraitDef trait when def.label.NullOrEmpty() => string.Join(" / ", (trait.degreeDatas ?? []).Select(d => d.label)),
        _ => def.label ?? string.Empty
    };

    private static string Text(Def def) => def switch
    {
        QuestScriptDef quest => string.Join('\n', RuleTexts(quest.questDescriptionRules, QuestDescriptionKeyword)),
        IncidentDef incident => incident.letterText ?? def.description ?? string.Empty,
        TipSetDef tips => string.Join('\n', tips.tips ?? []),
        TraitDef trait => string.Join('\n', (trait.degreeDatas ?? []).Select(d => $"{d.label}: {d.description}")),
        _ => def.description ?? string.Empty
    };

    private static IEnumerable<string> RuleTexts(RulePack? rules, string keyword) =>
        (rules?.Rules ?? []).OfType<Rule_String>()
            .Where(r => r.keyword == keyword)
            .Select(r => r.Generate())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.Ordinal);

    private static IEnumerable<ModInterfaceText> InterfaceTexts(List<ModContentPack> mods)
    {
        // 語言檔是用到才載入；翻譯完整時英文可能從沒被讀過。
        LanguageDatabase.activeLanguage?.LoadData();
        LanguageDatabase.defaultLanguage?.LoadData();
        Dictionary<string, LoadedLanguage.KeyedReplacement> active = LanguageDatabase.activeLanguage?.keyedReplacements ?? [];
        Dictionary<string, LoadedLanguage.KeyedReplacement> fallback = LanguageDatabase.defaultLanguage?.keyedReplacements ?? [];
        List<(string Root, string Name)> roots = [.. mods.Select(m => (Path.GetFullPath(m.RootDir) + Path.DirectorySeparatorChar, m.Name))];

        foreach (string key in fallback.Keys.Union(active.Keys, StringComparer.Ordinal))
        {
            LoadedLanguage.KeyedReplacement? original = fallback.GetValueOrDefault(key);
            LoadedLanguage.KeyedReplacement? translated = active.GetValueOrDefault(key);
            // 先看英文原文的檔案：翻譯可能由另一個漢化模組提供，內容仍屬於原模組。
            string? owner = OwnerOf(original ?? translated, roots);
            string? text = translated is { isPlaceholder: false } ? translated.value : original?.value;
            if (owner != null && !string.IsNullOrWhiteSpace(text)) yield return new ModInterfaceText(owner, key, text.StripTags(), (original?.value ?? string.Empty).StripTags());
        }
    }

    private static string? OwnerOf(LoadedLanguage.KeyedReplacement? entry, List<(string Root, string Name)> roots)
    {
        if (string.IsNullOrEmpty(entry?.fileSourceFullPath)) return null;
        string path = Path.GetFullPath(entry.fileSourceFullPath);
        return roots.Where(r => path.StartsWith(r.Root, StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).FirstOrDefault();
    }
}
