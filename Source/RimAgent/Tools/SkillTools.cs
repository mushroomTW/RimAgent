using System;
using System.Collections.Generic;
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
        string wanted = ReadArg(arguments, SkillNameArgument);
        AgentSkill? match = catalog.Find(wanted);
        if (match == null || catalog.LoadSkill == null)
        {
            return UnknownSkillError(catalog, wanted);
        }
        var forwarded = new AIFunctionArguments(arguments, StringComparer.Ordinal) { [SkillNameArgument] = match.Frontmatter.Name };
        return await catalog.LoadSkill.InvokeAsync(forwarded, cancellationToken);
    }

    internal static string ReadArg(AIFunctionArguments arguments, string name)
    {
        return (arguments.TryGetValue(name, out object? value) ? value?.ToString() : null)?.Trim() ?? string.Empty;
    }

    internal static string UnknownSkillError(AgentSkillCatalog catalog, string wanted)
    {
        return ToolText.Error(catalog.Items.Count == 0
            ? "no skills are installed."
            : "unknown skill '" + wanted + "'. Available: " + string.Join(", ", catalog.Items.Select(s => "'" + s.Frontmatter.Name + "'")) + ".");
    }
}

/// <summary>
/// 轉接 AF 的 read_skill_resource，比照 <see cref="SkillTools"/> 補上大小寫／斜線容錯與可用資源清單提示。
/// </summary>
public sealed class SkillResourceTools : AIFunction
{
    public const string ToolName = AgentSkillsProvider.ReadSkillResourceToolName;

    private const string SkillNameArgument = "skillName";
    private const string ResourceNameArgument = "resourceName";

    private static readonly AIFunction Template = CreateTemplate();

    private readonly Func<AgentSkillCatalog> _skills;

    public SkillResourceTools(Func<AgentSkillCatalog> skills)
    {
        _skills = skills ?? throw new ArgumentNullException(nameof(skills));
    }

    public override string Name => ToolName;

    public override string Description =>
        "Reads a reference page listed inside a loaded skill (for example, references/raid-points-wealth.md).";

    public override JsonElement JsonSchema => Template.JsonSchema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        AgentSkillCatalog catalog = _skills() ?? AgentSkillCatalog.Empty;
        string wantedSkill = SkillTools.ReadArg(arguments, SkillNameArgument);
        AgentSkill? match = catalog.Find(wantedSkill);
        if (match == null)
        {
            return SkillTools.UnknownSkillError(catalog, wantedSkill);
        }

        string wantedResource = NormalizeResourcePath(SkillTools.ReadArg(arguments, ResourceNameArgument));
        IReadOnlyList<string> known = catalog.ResourcesOf(match.Frontmatter.Name);
        string? resolved = known.FirstOrDefault(r => string.Equals(r, wantedResource, StringComparison.OrdinalIgnoreCase));
        if (resolved == null && known.Count > 0)
        {
            return ToolText.Error("unknown resource '" + wantedResource + "' in skill '" + match.Frontmatter.Name + "'. Available: "
                + string.Join(", ", known.Select(r => "'" + r + "'")) + ".");
        }
        if (resolved == null)
        {
            AgentSkillResource? direct = await match.GetResourceAsync(wantedResource, cancellationToken);
            if (direct == null)
            {
                return ToolText.Error("unknown resource '" + wantedResource + "' in skill '" + match.Frontmatter.Name + "'.");
            }
            resolved = direct.Name;
        }
        if (catalog.ReadSkillResource == null)
        {
            return ToolText.Error("skill '" + match.Frontmatter.Name + "' has no readable resources.");
        }

        var forwarded = new AIFunctionArguments(arguments, StringComparer.Ordinal)
        {
            // AF 1.28.0 的 read_skill_resource 內部綁定 IServiceProvider 參數，arguments.Services 為 null 時會拋出 ArgumentNullException。
            Services = arguments.Services ?? EmptyServiceProvider.Instance,
            [SkillNameArgument] = match.Frontmatter.Name,
            [ResourceNameArgument] = resolved
        };
        return await catalog.ReadSkillResource.InvokeAsync(forwarded, cancellationToken);
    }

    private static AIFunction CreateTemplate()
    {
        var skill = new AgentInlineSkill("template", "Schema template.", "-");
        skill.AddResource("template.md", "-");
        return new AgentSkillCatalog([skill]).ReadSkillResource
            ?? throw new InvalidOperationException("AgentSkillsProvider no longer provides " + ToolName + ".");
    }

    private static string NormalizeResourcePath(string path)
    {
        string normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized;
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public static readonly EmptyServiceProvider Instance = new();
        public object? GetService(Type serviceType) => null;
    }
}
