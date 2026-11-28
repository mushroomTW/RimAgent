using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Tools;

namespace RimAgent.Agent;

/// <summary>
/// 技能的索引與 load_skill 由 AF 的 AgentSkillsProvider 產生；索引放進系統提示的固定位置保住前綴快取。
/// 技能資源與腳本不開放：擴充包目前沒有，開放就得每次多送兩個工具。
/// </summary>
public sealed class AgentSkillCatalog
{
    private const string IndexPrompt =
        "Available skills (names and descriptions only; call load_skill with the exact name to read one when it is relevant; " +
        "they are written for vanilla RimWorld, so mods can make parts of them wrong):\n{skills}";

    public static AgentSkillCatalog Empty { get; } = new([]);

    public AgentSkillCatalog(IEnumerable<AgentSkill> skills)
    {
        Items = [.. (skills ?? []).Where(s => s != null).OrderBy(s => s.Frontmatter.Name, StringComparer.Ordinal)];
        if (Items.Count == 0)
        {
            Index = string.Empty;
            return;
        }
        using var provider = new AgentSkillsProvider(Items, new AgentSkillsProviderOptions
        {
            SkillsInstructionPrompt = IndexPrompt,
            DisableLoadSkillApproval = true
        });
        AIContext provided = ProviderToolHost.Provide(provider);
        Index = provided.Instructions ?? string.Empty;
        LoadSkill = provided.Tools?.OfType<AIFunction>().FirstOrDefault(t => t.Name == AgentSkillsProvider.LoadSkillToolName);
    }

    public IReadOnlyList<AgentSkill> Items { get; }

    public string Index { get; }

    internal AIFunction? LoadSkill { get; }

    public AgentSkill? Find(string? name)
    {
        string wanted = (name ?? string.Empty).Trim();
        return Items.FirstOrDefault(s => string.Equals(s.Frontmatter.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 讀 <paramref name="skillsDir"/>/*/SKILL.md。名稱與資料夾不同或不合 Agent Skills 規格（小寫英數與連字號）的技能，
    /// AF 1.28 的 AgentFileSkillsSource 會略過。
    /// </summary>
    public static AgentSkillCatalog Load(string skillsDir)
    {
        if (!Directory.Exists(skillsDir)) return Empty;
        using var source = new AgentFileSkillsSource(skillsDir, options: new AgentFileSkillsSourceOptions
        {
            ResourceFilter = _ => false,
            ScriptFilter = _ => false
        });
        return new AgentSkillCatalog(ProviderToolHost.GetSkills(source));
    }
}
