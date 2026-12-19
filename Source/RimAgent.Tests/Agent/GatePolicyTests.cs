using System.Collections.Generic;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
internal sealed class GatePolicyTests
{
    private const AgentMode UnknownMode = (AgentMode)999;

    private static IEnumerable<TestCaseData> SpecificationCases()
    {
        yield return new TestCaseData(new GateInput(AgentMode.Confirm, ToolRisk.Query, false, false, false, false, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Query, true, true, false, true, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(UnknownMode, ToolRisk.Query, false, false, false, false, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Autonomous, ToolRisk.Confirm, true, true, false, true, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Confirm, ToolRisk.Confirm, false, false, true, false, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Confirm, ToolRisk.Safe, false, false, false, false, false, false), GateAction.Ask);
        yield return new TestCaseData(new GateInput(AgentMode.Execute, ToolRisk.Confirm, false, false, true, false, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Execute, ToolRisk.Confirm, false, false, false, false, false, false), GateAction.Ask);
        yield return new TestCaseData(new GateInput(AgentMode.Execute, ToolRisk.Safe, false, true, false, false, false, false), GateAction.Ask);
        yield return new TestCaseData(new GateInput(AgentMode.Execute, ToolRisk.Safe, false, false, false, false, false, false), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Safe, false, false, false, true, false, true), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Confirm, true, false, true, true, false, true), GateAction.Run);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Confirm, true, false, false, true, true, true), GateAction.Ask);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Confirm, true, false, false, true, false, true), GateAction.RefusePaused);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Confirm, true, false, false, false, false, true), GateAction.Classify);
        yield return new TestCaseData(new GateInput(AgentMode.Auto, ToolRisk.Confirm, true, false, false, false, false, false), GateAction.Ask);
        yield return new TestCaseData(new GateInput(UnknownMode, ToolRisk.Safe, false, false, true, false, true, true), GateAction.Ask);
    }

    [TestCaseSource(nameof(SpecificationCases))]
    public void DecisionTableMatchesSpecification(GateInput input, GateAction expected)
    {
        GateAction actual = GatePolicy.Decide(input);

        Assert.That(actual, Is.EqualTo(expected));
    }

    private static IEnumerable<GateInput> AllCombinations()
    {
        AgentMode[] modes = [AgentMode.Confirm, AgentMode.Execute, AgentMode.Auto, AgentMode.Autonomous, UnknownMode];
        ToolRisk[] risks = [ToolRisk.Query, ToolRisk.Safe, ToolRisk.Confirm];

        foreach (AgentMode mode in modes)
        {
            foreach (ToolRisk risk in risks)
            {
                for (int mask = 0; mask < 64; mask++)
                {
                    yield return new GateInput(
                        mode,
                        risk,
                        (mask & 1) != 0,
                        (mask & 2) != 0,
                        (mask & 4) != 0,
                        (mask & 8) != 0,
                        (mask & 16) != 0,
                        (mask & 32) != 0);
                }
            }
        }
    }

    [TestCaseSource(nameof(AllCombinations))]
    public void InvariantsHoldAcrossAllCombinations(GateInput input)
    {
        GateAction action = GatePolicy.Decide(input);

        if (input.Risk == ToolRisk.Query)
            Assert.That(action, Is.EqualTo(GateAction.Run), "Query 在任何模式都必須執行");

        if (input.Mode == AgentMode.Autonomous)
            Assert.That(action, Is.EqualTo(GateAction.Run), "完整權限模式下永遠執行");

        if (action == GateAction.Classify)
            Assert.That(input.Mode, Is.EqualTo(AgentMode.Auto), "只有自動模式會回傳分類");

        if (input.Risk != ToolRisk.Query && input.Mode is AgentMode.Confirm or AgentMode.Execute && input.GlobalMemoryWrite)
            Assert.That(action, Is.Not.EqualTo(GateAction.Run), "確認／執行模式下的全域記憶寫入永遠不會直接執行");

        if (action == GateAction.RefusePaused)
            Assert.That(input.Mode == AgentMode.Auto && input.AutoPaused && !input.Interactive, Is.True, "熔斷拒絕只出現在自動＋熔斷中＋非互動");

        if (input.Mode == UnknownMode && input.Risk != ToolRisk.Query)
            Assert.That(action, Is.Not.EqualTo(GateAction.Run), "未知模式下的非 Query 永遠不會直接執行");
    }
}
