using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Tools;

namespace RimAgent.Agent;

/// <summary>
/// 技能的索引、load_skill 與 read_skill_resource 由 AF 的 AgentSkillsProvider 產生；索引放進系統提示的固定位置保住前綴快取。
/// 只讀取本模組 AgentPack/Skills/ 下的 .md 參考檔，不掃描其他模組；腳本執行仍不開放。
/// </summary>
public sealed class AgentSkillCatalog
{
    private const string IndexPrompt =
        "Available skills (names and descriptions only; call load_skill with the exact name to read one when it is relevant, " +
        "and read_skill_resource for any reference page it lists; " +
        "they are written for vanilla RimWorld, so mods can make parts of them wrong):\n{skills}";

    private const string ExpansionMetadataKey = "expansion";

    private readonly Dictionary<string, IReadOnlyList<string>> _resourcesBySkill;

    public static AgentSkillCatalog Empty { get; } = new([]);

    public AgentSkillCatalog(
        IEnumerable<AgentSkill> skills,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resourcesBySkill = null)
    {
        Items = [.. (skills ?? []).Where(s => s != null).OrderBy(s => s.Frontmatter.Name, StringComparer.Ordinal)];
        _resourcesBySkill = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (resourcesBySkill != null)
        {
            foreach (string name in Items.Select(s => s.Frontmatter.Name))
            {
                if (resourcesBySkill.TryGetValue(name, out IReadOnlyList<string>? list) && list.Count > 0)
                {
                    _resourcesBySkill[name] = list;
                }
            }
        }
        if (Items.Count == 0)
        {
            Index = string.Empty;
            return;
        }
        using var provider = new AgentSkillsProvider(Items, new AgentSkillsProviderOptions
        {
            SkillsInstructionPrompt = IndexPrompt,
            DisableLoadSkillApproval = true,
            DisableReadSkillResourceApproval = true
        });
        AIContext provided = ProviderToolHost.Provide(provider);
        Index = provided.Instructions ?? string.Empty;
        LoadSkill = provided.Tools?.OfType<AIFunction>().FirstOrDefault(t => t.Name == AgentSkillsProvider.LoadSkillToolName);
        ReadSkillResource = provided.Tools?.OfType<AIFunction>().FirstOrDefault(t => t.Name == AgentSkillsProvider.ReadSkillResourceToolName);
    }

    public IReadOnlyList<AgentSkill> Items { get; }

    public string Index { get; }

    internal AIFunction? LoadSkill { get; }

    internal AIFunction? ReadSkillResource { get; }

    public AgentSkill? Find(string? name)
    {
        string wanted = (name ?? string.Empty).Trim();
        return Items.FirstOrDefault(s => string.Equals(s.Frontmatter.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<string> ResourcesOf(string? skillName)
    {
        if (string.IsNullOrWhiteSpace(skillName)) return [];
        return _resourcesBySkill.TryGetValue(skillName.Trim(), out IReadOnlyList<string>? list) ? list : [];
    }

    internal static string? RequiredExpansion(AgentSkill skill)
    {
        if (skill?.Frontmatter.Metadata is not { } metadata) return null;
        string? value = metadata
            .FirstOrDefault(e => string.Equals(e.Key, ExpansionMetadataKey, StringComparison.OrdinalIgnoreCase))
            .Value?.ToString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>
    /// 名稱與資料夾不同或不合 Agent Skills 規格（小寫英數與連字號）的技能，AF 1.28 的 AgentFileSkillsSource 會略過。
    /// </summary>
    public static AgentSkillCatalog Load(string skillsDir, IReadOnlyCollection<string>? activeExpansions = null)
    {
        if (!Directory.Exists(skillsDir)) return Empty;
        var resources = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using var source = new AgentFileSkillsSource(skillsDir, options: new AgentFileSkillsSourceOptions
        {
            AllowedResourceExtensions = [".md"],
            ResourceFilter = ctx =>
            {
                if (!resources.TryGetValue(ctx.SkillName, out List<string>? list))
                {
                    list = [];
                    resources[ctx.SkillName] = list;
                }
                list.Add(ctx.RelativeFilePath);
                return true;
            },
            ScriptFilter = _ => false
        });
        IEnumerable<AgentSkill> loaded = ProviderToolHost.GetSkills(source);
        if (activeExpansions != null)
        {
            var active = new HashSet<string>(activeExpansions, StringComparer.OrdinalIgnoreCase);
            loaded = loaded.Where(s => RequiredExpansion(s) is not { } req || active.Contains(req));
        }
        var readOnlyResources = resources.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<string>)[.. kv.Value.OrderBy(p => p, StringComparer.Ordinal)],
            StringComparer.OrdinalIgnoreCase);
        return new AgentSkillCatalog(loaded, readOnlyResources);
    }
}
