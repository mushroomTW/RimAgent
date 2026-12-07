using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimAgent.Tools;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// 真模型、真遊戲走一遍 AF 技能（load_skill）與背景子代理（含 LoopAgent 收尾）：
/// 單元測試用假 client，驗不到框架供應商對這些工具 schema 的處理，也驗不到工具排回主線程。
/// </summary>
public sealed class AgentFrameworkFeatureCheckComponent : GameComponent
{
    private const string MarkerFileName = "RimAgentAfFeatureCheck.xml";
    private const string Instruction =
        "This is a feature test; do both steps before answering. " +
        "1) Call load_skill with skillName \"raid-defense\" and quote the skill's first heading. " +
        "2) Start a background task on the explore subagent asking it to count the colonists, " +
        "then wait for it with the background_agents tools and report the number it found.";

    private bool _started;

    public AgentFrameworkFeatureCheckComponent(Verse.Game game)
    {
    }

    public override void GameComponentUpdate()
    {
        if (_started || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
        _started = true;
        if (!File.Exists(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName))) return;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        string prefix = TestHelpers.LogPrefix + "AfFeatureCheck ";
        try
        {
            RimAgentSettings settings = RimAgentMod.Settings;
            RimAgentGameComponent agent = RimAgentGameComponent.Instance;
            settings.agentModel = EndgameExperimentBase.FreeModel;
            settings.mode = AgentMode.Autonomous;
            settings.autonomousCare = false;
            ToolPermissions permissions = settings.ToPermissions();
            Log.Warning(prefix + $"agents={permissions.Allows(ToolCategory.Agents)} observe={permissions.Allows(ToolCategory.Observe)} " +
                        $"skills={agent.Skills.Items.Count}");

            ColonyAgentSession session = agent.Session;
            string reply = await session.SendAsync(Instruction);

            List<TranscriptEntry> tools = [.. session.Transcript.Snapshot().Where(e => e.Kind == TranscriptKind.Tool)];
            foreach (TranscriptEntry tool in tools)
            {
                Log.Warning(prefix + $"tool {(tool.Agent.Length > 0 ? tool.Agent + ":" : string.Empty)}{tool.ToolName} failed={tool.Failed} " +
                            $"result={Short(tool.Result)}");
            }
            bool skillLoaded = tools.Exists(t => t.ToolName == SkillTools.ToolName && !t.Failed);
            bool started = tools.Exists(t => t.ToolName == SubagentTools.BackgroundStartToolName && !t.Failed);
            bool collected = tools.Exists(t => t.ToolName == "background_agents_get_task_results" && !t.Failed);
            bool exploreWorked = tools.Exists(t => t.Agent == "explore" && !t.Failed);
            Log.Warning(prefix + $"{(skillLoaded && started && collected && exploreWorked ? "PASS" : "FAIL")} " +
                        $"skillLoaded={skillLoaded} started={started} collected={collected} exploreTools={exploreWorked} reply={Short(reply)}");
        }
        catch (Exception ex)
        {
            Log.Warning(prefix + "FAIL exception: " + ex);
        }
        Log.Warning(prefix + "DONE");
    }

    private static string Short(string text)
    {
        string flat = (text ?? string.Empty).Replace('\n', ' ').Trim();
        return flat.Length <= 240 ? flat : flat[..240] + "…";
    }
}
