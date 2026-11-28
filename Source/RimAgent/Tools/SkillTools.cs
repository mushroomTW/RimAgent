using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using RimAgent.Agent;

namespace RimAgent.Tools;

/// <summary>
/// 登錄表只建一次工具，每次呼叫轉給目前擴充包的 AF load_skill（擴充包重載後下一句即生效）。
/// AF 1.28 AgentSkillsProvider 的 load_skill 名稱比對分大小寫、找不到也不列可用名稱；先在這層換成正式名稱，找不到就列出來。
/// </summary>
public sealed class SkillTools : AIFunction
{
    public const string ToolName = AgentSkillsProvider.LoadSkillToolName;

    private const string SkillNameArgument = "skillName";

    private static readonly AIFunction Template =
        new AgentSkillCatalog([new AgentInlineSkill("template", "Schema template.", "-")]).LoadSkill
        ?? throw new InvalidOperationException("AgentSkillsProvider no longer provides " + ToolName + ".");

    private readonly Func<AgentSkillCatalog> _skills;

    public SkillTools(Func<AgentSkillCatalog> skills)
    {
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
    }

    public override string Name => ToolName;

    public override string Description =>
        "Loads the full text of one skill listed in your instructions. Call it when a skill looks relevant to the current instruction.";

    public override JsonElement JsonSchema => Template.JsonSchema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        AgentSkillCatalog catalog = _skills() ?? AgentSkillCatalog.Empty;
        string wanted = (arguments.TryGetValue(SkillNameArgument, out object? value) ? value?.ToString() : null)?.Trim() ?? string.Empty;
        AgentSkill? match = catalog.Find(wanted);
        if (match == null || catalog.LoadSkill == null)
        {
            return ToolText.Error(catalog.Items.Count == 0
                ? "no skills are installed."
                : "unknown skill '" + wanted + "'. Available: " + string.Join(", ", catalog.Items.Select(s => "'" + s.Frontmatter.Name + "'")) + ".");
        }
        var forwarded = new AIFunctionArguments(arguments, StringComparer.Ordinal) { [SkillNameArgument] = match.Frontmatter.Name };
        return await catalog.LoadSkill.InvokeAsync(forwarded, cancellationToken);
    }
}
