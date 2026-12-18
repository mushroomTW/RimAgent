using System.Collections.Generic;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
internal sealed class GatePolicyTests
{
    private const AgentMode UnknownMode = (AgentMode)999;

    [TestCase(AgentMode.Confirm, ToolRisk.Query, false, false, false, false, false, false, GateAction.Run)]
    [TestCase(AgentMode.Auto, ToolRisk.Query, true, true, false, true, false, false, GateAction.Run)]
    [TestCase(UnknownMode, ToolRisk.Query, false, false, false, false, false, false, GateAction.Run)]
    [TestCase(AgentMode.Autonomous, ToolRisk.Confirm, true, true, false, true, false, false, GateAction.Run)]
    [TestCase(AgentMode.Confirm, ToolRisk.Confirm, false, false, true, false, false, false, GateAction.Run)]
    [TestCase(AgentMode.Confirm, ToolRisk.Safe, false, false, false, false, false, false, GateAction.Ask)]
    [TestCase(AgentMode.Execute, ToolRisk.Confirm, false, false, true, false, false, false, GateAction.Run)]
    [TestCase(AgentMode.Execute, ToolRisk.Confirm, false, false, false, false, false, false, GateAction.Ask)]
    [TestCase(AgentMode.Execute, ToolRisk.Safe, false, true, false, false, false, false, GateAction.Ask)]
    [TestCase(AgentMode.Execute, ToolRisk.Safe, false, false, false, false, false, false, GateAction.Run)]
    [TestCase(AgentMode.Auto, ToolRisk.Safe, false, false, false, true, false, true, GateAction.Run)]
    [TestCase(AgentMode.Auto, ToolRisk.Confirm, true, false, true, true, false, true, GateAction.Run)]
    [TestCase(AgentMode.Auto, ToolRisk.Confirm, true, false, false, true, true, true, GateAction.Ask)]
    [TestCase(AgentMode.Auto, ToolRisk.Confirm, true, false, false, true, false, true, GateAction.RefusePaused)]
    [TestCase(AgentMode.Auto, ToolRisk.Confirm, true, false, false, false, false, true, GateAction.Classify)]
    [TestCase(AgentMode.Auto, ToolRisk.Confirm, true, false, false, false, false, false, GateAction.Ask)]
    [TestCase(UnknownMode, ToolRisk.Safe, false, false, true, false, true, true, GateAction.Ask)]
    public void DecisionTableMatchesSpecification(
        AgentMode mode,
        ToolRisk risk,
        bool classifyInAuto,
        bool globalMemoryWrite,
        bool approved,
        bool autoPaused,
        bool interactive,
        bool hasClassifier,
        GateAction expected)
    {
        GateAction actual = GatePolicy.Decide(new GateInput(
            mode, risk, classifyInAuto, globalMemoryWrite, approved, autoPaused, interactive, hasClassifier));

        Assert.That(actual, Is.EqualTo(expected));
    }

    private static IEnumerable<object[]> AllCombinations()
    {
        AgentMode[] modes = [AgentMode.Confirm, AgentMode.Execute, AgentMode.Auto, AgentMode.Autonomous, UnknownMode];
        ToolRisk[] risks = [ToolRisk.Query, ToolRisk.Safe, ToolRisk.Confirm];

        foreach (AgentMode mode in modes)
        {
            foreach (ToolRisk risk in risks)
            {
                for (int mask = 0; mask < 64; mask++)
                {
                    yield return
                    [
                        mode,
                        risk,
                        (mask & 1) != 0,
                        (mask & 2) != 0,
                        (mask & 4) != 0,
                        (mask & 8) != 0,
                        (mask & 16) != 0,
                        (mask & 32) != 0
                    ];
                }
            }
        }
    }

    [TestCaseSource(nameof(AllCombinations))]
    public void InvariantsHoldAcrossAllCombinations(
        AgentMode mode,
        ToolRisk risk,
        bool classifyInAuto,
        bool globalMemoryWrite,
        bool approved,
        bool autoPaused,
        bool interactive,
        bool hasClassifier)
    {
        GateAction action = GatePolicy.Decide(new GateInput(
            mode, risk, classifyInAuto, globalMemoryWrite, approved, autoPaused, interactive, hasClassifier));

        if (risk == ToolRisk.Query)
            Assert.That(action, Is.EqualTo(GateAction.Run), "Query 在任何模式都必須執行");

        if (mode == AgentMode.Autonomous)
            Assert.That(action, Is.EqualTo(GateAction.Run), "完整權限模式下永遠執行");

        if (action == GateAction.Classify)
            Assert.That(mode, Is.EqualTo(AgentMode.Auto), "只有自動模式會回傳分類");

        if (risk != ToolRisk.Query && mode is AgentMode.Confirm or AgentMode.Execute && globalMemoryWrite)
            Assert.That(action, Is.Not.EqualTo(GateAction.Run), "確認／執行模式下的全域記憶寫入永遠不會直接執行");

        if (action == GateAction.RefusePaused)
            Assert.That(mode == AgentMode.Auto && autoPaused && !interactive, Is.True, "熔斷拒絕只出現在自動＋熔斷中＋非互動");

        if (mode == UnknownMode && risk != ToolRisk.Query)
            Assert.That(action, Is.Not.EqualTo(GateAction.Run), "未知模式下的非 Query 永遠不會直接執行");
    }
}
