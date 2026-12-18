using RimAgent.Tools;

namespace RimAgent.Agent;

internal enum GateAction { Run, Ask, Classify, RefusePaused }

internal readonly record struct GateInput(
    AgentMode Mode,
    ToolRisk Risk,
    bool ClassifyInAuto,
    bool GlobalMemoryWrite,
    bool Approved,
    bool AutoPaused,
    bool Interactive,
    bool HasClassifier);

internal static class GatePolicy
{
    public static GateAction Decide(GateInput input)
    {
        if (input.Risk == ToolRisk.Query) return GateAction.Run;
        bool approved = input.Approved && !input.GlobalMemoryWrite;
        return input.Mode switch
        {
            AgentMode.Autonomous => GateAction.Run,
            AgentMode.Confirm => approved ? GateAction.Run : GateAction.Ask,
            AgentMode.Execute => approved || (input.Risk != ToolRisk.Confirm && !input.GlobalMemoryWrite) ? GateAction.Run : GateAction.Ask,
            AgentMode.Auto when !input.ClassifyInAuto || approved => GateAction.Run,
            AgentMode.Auto when input.AutoPaused => input.Interactive ? GateAction.Ask : GateAction.RefusePaused,
            AgentMode.Auto => input.HasClassifier ? GateAction.Classify : GateAction.Ask,
            _ => GateAction.Ask,
        };
    }
}
