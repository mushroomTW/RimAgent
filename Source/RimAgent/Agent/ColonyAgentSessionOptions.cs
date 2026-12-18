using System;
using System.Collections.Generic;
using Microsoft.Extensions.AI;
using RimAgent.Knowledge;
using RimAgent.Mcp;
using RimAgent.Tools;

namespace RimAgent.Agent;

/// <summary><see cref="ColonyAgentSession"/> 的可選依賴與設定回憶集合，集中收納原先散落的建構子參數。</summary>
public sealed class ColonyAgentSessionOptions
{
    public int MaxSteps { get; set; } = 40;
    public Func<AgentMode>? Mode { get; set; }
    public Func<string?>? Instructions { get; set; }
    public Func<string?>? PlayerNotes { get; set; }
    public Func<string?>? CompactionPrompt { get; set; }
    public McpManager? Mcp { get; set; }
    public IChatClient? ClassifierClient { get; set; }
    public Func<string?>? ClassifierModel { get; set; }
    public Func<string?>? ClassifierPrompt { get; set; }
    public Func<string, int?>? ContextWindowLookup { get; set; }
    public AgentMemoryStore? Memory { get; set; }
    public Func<bool>? UseLocalSearch { get; set; }
    public Func<string>? SearxngUrl { get; set; }
    public Func<AgentSkillCatalog>? SkillsProvider { get; set; }
    public Func<IReadOnlyList<AgentSubagent>>? SubagentsProvider { get; set; }
    public ModelRouting? Routing { get; set; }
    public Func<string?>? DecisionRiskCriteria { get; set; }
    public IDecisionService? DecisionService { get; set; }
    public DecisionReasoningRouter? Router { get; set; }
    public Func<string, bool?>? VisionLookup { get; set; }
    public Func<string, int?>? OutputLimitLookup { get; set; }
    public DecisionLedger? DecisionLedger { get; set; }
    /// <summary>主選單會話：只登錄不需要遊戲的工具，不提供 run_script。</summary>
    public bool MainMenu { get; set; }
    public DefSemanticIndex? DefSemantic { get; set; }
    public WikiKnowledgeStore? WikiKnowledge { get; set; }
}
