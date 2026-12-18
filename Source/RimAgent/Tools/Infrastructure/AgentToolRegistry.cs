using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.AI;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

/// <summary>權限以「有沒有放進 ChatOptions.Tools」表達，不在執行期再檢查。</summary>
public sealed class ToolPermissions
{
    private static readonly int CategoryCount = Enum.GetValues<ToolCategory>().Length;
    private readonly bool[] _flags = new bool[CategoryCount];

    public static ToolPermissions All
    {
        get
        {
            var permissions = new ToolPermissions();
            for (int i = 0; i < CategoryCount; i++) permissions._flags[i] = true;
            return permissions;
        }
    }

    public static ToolPermissions For(params ToolCategory[]? enabled)
    {
        var permissions = new ToolPermissions();
        if (enabled == null) return permissions;
        foreach (ToolCategory category in enabled) permissions.Set(category, value: true);
        return permissions;
    }

    /// <summary>類別允許也不給的個別工具。</summary>
    public IReadOnlySet<string> Hidden { get; init; } = FrozenSet<string>.Empty;

    /// <summary>為 true 時，非記憶／網路的遊戲工具只允許 ToolRisk.Query（唯讀），不開放任何修改遊戲狀態的命令（例如 LookOnly 預設）。</summary>
    public bool ReadOnlyColony { get; init; }

    public bool Allows(ToolCategory category)
    {
        return _flags[(int)category];
    }

    public bool Allows(ToolCategory category, string tool)
    {
        return Allows(category) && !Hidden.Contains(tool);
    }

    public void Set(ToolCategory category, bool value)
    {
        _flags[(int)category] = value;
    }
}

public sealed class AgentToolRegistry
{
    private sealed class Entry
    {
        public required string Name;
        public ToolCategory Category;
        public ToolRisk Risk;
        public required AITool Tool;
        public string? Pack;
    }

    private readonly List<Entry> _tools = [];
    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;
    private readonly IRiskChecker? _classifier;
    private readonly PlayerInterjections? _interjections;
    private readonly FailureLoopGuard? _loopGuard;
    private readonly AgentActivityTracker? _activity;

    public AgentToolRegistry(IGameWorld world, AgentTranscript transcript) : this(world, transcript, undo: null, gate: null)
    {
    }

    public AgentToolRegistry(IGameWorld world, AgentTranscript transcript, WorkUndoStack? undo)
        : this(world, transcript, undo, gate: null)
    {
    }

#pragma warning disable S107 // Tool registry aggregates all domain tool implementations
    public AgentToolRegistry(IGameWorld world, AgentTranscript transcript, WorkUndoStack? undo, ConfirmationGate? gate, Mcp.McpManager? mcp = null, IRiskChecker? classifier = null, AgentMemoryStore? memory = null, Func<bool>? useLocalSearch = null, Func<string>? searxngUrl = null, Func<AgentSkillCatalog>? skills = null, PlayerInterjections? interjections = null, AgentActivityTracker? activity = null, Func<bool>? layoutsEnabled = null, FailureLoopGuard? loopGuard = null, CombatAutopilot? combatAutopilot = null, bool mainMenu = false, DefSemanticIndex? defSemantic = null, WikiKnowledgeTools? wikiTools = null)
#pragma warning restore S107
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(transcript);
        _world = world;
        _gate = gate;
        _classifier = classifier;
        _interjections = interjections;
        _loopGuard = loopGuard;
        _activity = activity;

        // 主選單工具少，開讀檔與畫面選項（list_pending_choices / choose_option）又是主選單的主要用途，不必先載入工具包。
        if (mainMenu)
        {
            Register(new MainMenuSaveTools(world, gate), transcript, packable: false);
            Register(new ChoiceTools(world, gate), transcript, packable: false);
        }
        else
        {
            RegisterCoreGameTools(world, transcript, undo, gate, defSemantic);
            RegisterColonyManagementTools(world, transcript, gate, interjections, layoutsEnabled, combatAutopilot);
        }
        Register(new McpTools(mcp ?? new Mcp.McpManager(configPath: null), gate), transcript);
        Register(new WebSearchTools(useLocalSearch: useLocalSearch, searxngUrl: searxngUrl, gate: gate), transcript);
        Register(wikiTools ?? new WikiKnowledgeTools(store: null), transcript, packable: false);
        foreach (AIFunction function in MemoryTools.Create(memory ?? new AgentMemoryStore(), gate))
            Add(function, ToolCategory.Memory, MemoryTools.RiskOf(function.Name), transcript, requiresMap: false);
        if (skills != null)
        {
            Add(new SkillTools(skills), ToolCategory.Observe, ToolRisk.Query, transcript, requiresMap: false);
            Add(new SkillResourceTools(skills), ToolCategory.Observe, ToolRisk.Query, transcript, requiresMap: false);
        }
        Register(new ToolOutputTools(Outputs), transcript);
        _outputReader = _tools.Single(t => t.Name == ToolOutputTools.ToolName);
    }

    private void RegisterCoreGameTools(IGameWorld world, AgentTranscript transcript, WorkUndoStack? undo, ConfirmationGate? gate, DefSemanticIndex? defSemantic)
    {
        Register(new ObserveTools(world, gate), transcript);
        Register(new DefLookupTools(world, defSemantic), transcript);
        Register(new MapOverviewTools(world), transcript);
        Register(new ChoiceTools(world, gate), transcript);
        Register(new QuestTools(world, gate), transcript);
        Register(new WorkTools(world, undo ?? new WorkUndoStack(), gate), transcript);
        Register(new ShipTools(world), transcript);
        Register(new GizmoTools(world, gate), transcript);
        Register(new FloatMenuTools(world, gate), transcript);
    }

    private void RegisterColonyManagementTools(IGameWorld world, AgentTranscript transcript, ConfirmationGate? gate, PlayerInterjections? interjections, Func<bool>? layoutsEnabled, CombatAutopilot? combatAutopilot)
    {
        Register(new BuildTools(world, gate, layoutsEnabled), transcript);
        Register(new CombatTools(world, gate, combatAutopilot), transcript);
        Register(new TradeTools(world, gate), transcript);
        Register(new CaravanTools(world, gate), transcript);
        Register(new WorldTools(world, gate), transcript);
        Register(new MedicalTools(world, gate), transcript);
        Register(new PrisonerTools(world, gate), transcript);
        Register(new AnimalTools(world, gate), transcript);
        Register(new ZoneTools(world, gate), transcript);
        Register(new ProductionTools(world, gate), transcript);
        Register(new TimeTools(world, gate, interjections, transcript), transcript);
        Register(new SaveTools(world, gate), transcript);
    }

    private readonly Entry _outputReader;

    /// <summary>主 Agent 被截斷的工具結果原文；子代理各自用自己的 store，避免讀到別人的輸出。</summary>
    internal ToolOutputStore Outputs { get; } = new ToolOutputStore();

    private IReadOnlyList<AITool>? _allTools;
    private IReadOnlyList<AgentToolDescriptor>? _descriptors;

    public IReadOnlyList<AITool> All => _allTools ??= [.. _tools.Select(t => t.Tool)];

    public IReadOnlyList<AgentToolDescriptor> Descriptors =>
        _descriptors ??= [.. _tools.Select(t => new AgentToolDescriptor(t.Name, t.Category, t.Risk))];

    /// <summary>依權限挑選完整工具清單；模式只管怎麼執行，不影響清單。</summary>
    public IList<AITool> Select(ToolPermissions permissions)
    {
        return [.. WithOutputReader(Allowed(permissions)).Select(t => t.Tool)];
    }

    internal sealed class MainAgentTools
    {
        public readonly List<AITool> Advertised = [];
        public readonly Dictionary<string, List<AITool>> PackTools = new(StringComparer.Ordinal);
        public IReadOnlyList<ToolPacks.Pack> Packs = [];
    }

    internal MainAgentTools SelectForMainAgent(ToolPermissions permissions)
    {
        var result = new MainAgentTools();
        foreach (Entry t in WithOutputReader(Allowed(permissions)))
        {
            if (t.Pack != null)
            {
                if (!result.PackTools.TryGetValue(t.Pack, out List<AITool>? tools))
                {
                    tools = [];
                    result.PackTools[t.Pack] = tools;
                }
                tools.Add(t.Tool);
                continue;
            }
            result.Advertised.Add(t.Tool);
        }
        result.Packs = [.. ToolPacks.All.Where(p => result.PackTools.ContainsKey(p.Id))];
        return result;
    }

    /// <summary>
    /// read_tool_output 只讀已允許工具被截斷的輸出：清單裡有其他工具就一併給，不看類別開關；
    /// 否則關掉觀察類（或子代理沒宣告觀察類）時，截斷說明會指向不存在的工具。
    /// 子代理的儲存由呼叫流程上的 AsyncLocal 決定，工具實例本身仍只有一個。
    /// </summary>
    private List<Entry> WithOutputReader(IEnumerable<Entry> entries)
    {
        List<Entry> list = [.. entries];
        if (list.Count > 0 && !list.Contains(_outputReader)) list.Add(_outputReader);
        return list;
    }

    private IEnumerable<Entry> Allowed(ToolPermissions permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return _tools.Where(t => permissions.Allows(t.Category)
            && !permissions.Hidden.Contains(t.Name)
            && (!permissions.ReadOnlyColony
                || t.Category is ToolCategory.Memory or ToolCategory.Web
                || t.Risk == ToolRisk.Query));
    }

    /// <summary>子代理專用版本；輸出儲存由 <see cref="SubagentTools"/> 在每次任務的呼叫流程上指定。</summary>
    public IList<AITool> SelectForSubagent(ToolPermissions permissions, IReadOnlyList<ToolCategory>? categories, bool readOnly)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        var scoped = new ToolPermissions { Hidden = permissions.Hidden, ReadOnlyColony = permissions.ReadOnlyColony };
        foreach (ToolCategory category in categories ?? [])
        {
            scoped.Set(category, permissions.Allows(category));
        }
        // 讀取器在唯讀過濾之後才補：沒有其他可用工具的子代理仍視為不可用。
        // Web 工具不改動殖民地，唯讀子代理宣告 Web 類別時應一併開放；但在 Confirm 模式下未核准時不給背景子代理，避免污染主會話確認列。
        return [.. WithOutputReader(Allowed(scoped).Where(t =>
            !readOnly
            || t.Risk == ToolRisk.Query
            || (t.Category == ToolCategory.Web && (_gate == null || _gate.Mode != AgentMode.Confirm || _gate.IsApprovedForSession(t.Name)))))
            .Select(t => t.Tool)];
    }

    /// <summary>
    /// 通用按鈕通道：它們只是「按下某個按鈕／某個右鍵選項／回答某個對話」的通道，
    /// 同一個工具可能執行無害操作，也可能啟動飛船、自毀或吞噬神經強化器；不能因工具名稱固定就整場放行。
    /// </summary>
    private static readonly HashSet<string> GenericActionToolNames = new(StringComparer.Ordinal)
    {
        "use_gizmo",
        "use_right_click_option",
        "choose_option"
    };

    public static bool IsGenericActionTool(string? name)
    {
        return !string.IsNullOrEmpty(name) && GenericActionToolNames.Contains(name);
    }

    private static readonly HashSet<string> DynamicBatchUnsafeTools = new(StringComparer.Ordinal)
    {
        "delete_bill",
        "set_current_map",
        "mcp_call_tool"
    };

    public static bool IsUnsafeForBatchClassification(string? name) =>
        IsGenericActionTool(name) || (!string.IsNullOrEmpty(name) && DynamicBatchUnsafeTools.Contains(name));

    private static readonly HashSet<string> AutoProtectedSafeTools = new(StringComparer.Ordinal)
    {
        "web_fetch"
    };

    public static bool RequiresAutoClassification(ToolRisk risk, string? toolName, IDictionary<string, object?>? arguments = null)
    {
        if (risk == ToolRisk.Query) return false;
        if (risk == ToolRisk.Confirm) return true;
        return (!string.IsNullOrEmpty(toolName) && AutoProtectedSafeTools.Contains(toolName))
            || MemoryTools.IsGlobalMemoryWrite(toolName, arguments);
    }

    internal void ClearClassifierCache()
    {
        if (_classifier is RiskClassifier rc) rc.ClearCache();
        else if (_classifier is DecisionRiskChecker drc) drc.ClearCache();
    }

    public ToolRisk RiskOf(string toolName)
    {
        Entry entry = _tools.FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.Ordinal)) ?? throw new ArgumentException($"unknown tool {toolName}", nameof(toolName));
        return entry.Risk;
    }

    private void Register(object target, AgentTranscript transcript, bool packable = true)
    {
        foreach (MethodInfo method in target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = method.GetCustomAttribute<AgentToolAttribute>();
            if (attribute == null) continue;

            // 說明交給 AIFunctionFactory 從 [Description] 讀取（description 傳 null）；
            // 建造工具在房型開關關掉時另給一段不提 layout 的說明。
            string? description = (target as BuildTools)?.DescriptionOverride(attribute.Name);
            AIFunction function = AIFunctionFactory.Create(method, target, attribute.Name, description, serializerOptions: null);
            Add(function, attribute.Category, attribute.Risk, transcript, attribute.RequiresMap, packable);
        }
    }

    private void Add(AIFunction function, ToolCategory category, ToolRisk risk, AgentTranscript transcript, bool requiresMap = true, bool packable = true)
    {
        _tools.Add(new Entry
        {
            Name = function.Name,
            Category = category,
            Risk = risk,
            Pack = packable ? ToolPacks.PackOf(function.Name, category) : null,
            Tool = new LoggingAIFunction(function, transcript, _world, category, risk, _gate, _classifier, Outputs, _interjections, activity: _activity, loopGuard: _loopGuard, requiresMap: requiresMap)
        });
    }
}

public sealed class AgentToolDescriptor
{
    public AgentToolDescriptor(string name, ToolCategory category, ToolRisk risk)
    {
        Name = name;
        Category = category;
        Risk = risk;
    }

    public string Name { get; }
    public ToolCategory Category { get; }
    public ToolRisk Risk { get; }
}
