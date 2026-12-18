using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DevTools.Testing;
using HarmonyLib;
using RimAgent.Agent;
using RimAgent.Tools;
using RimAgent.UI;

namespace RimAgent.InGameTests;

[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class ConfirmationCardProof
{
    [Test]
    public static IEnumerator ConfirmationCardAndCollapseFooterRender()
    {
        RimAgentGameComponent component = RimAgentGameComponent.Instance;
        Expect.IsTrue(component != null, "應有 RimAgent 遊戲元件");
        if (component == null) yield break;

        ColonyAgentSession session = component.Session;
        session.Transcript.Clear();

        var firstThought = new TranscriptEntry
        {
            Kind = TranscriptKind.Reasoning,
            Text = "先確認軌道商船 Starweaver 的貨物與目前白銀庫存，再決定是否購買高級零件。\n"
                 + "目前白銀有 500，高級零件每件 55 白銀，買 4 件共 220 白銀，屬於高風險交易，應先請玩家確認。",
            InstructionId = 1
        };
        session.Transcript.Add(new TranscriptEntry { Kind = TranscriptKind.User, Text = "看看商船有沒有高級零件，順便買 4 個", InstructionId = 1 });
        session.Transcript.Add(firstThought);
        session.Transcript.Add(new TranscriptEntry
        {
            Kind = TranscriptKind.Tool,
            ToolName = "list_traders",
            ToolCategory = ToolCategory.Trade,
            ToolRisk = ToolRisk.Query,
            Result = "Starweaver [PassingShip_1]: spacer component x8 (55 silver each)",
            InstructionId = 1
        });
        session.Transcript.Add(new TranscriptEntry
        {
            Kind = TranscriptKind.Tool,
            ToolName = "get_resources",
            ToolCategory = ToolCategory.Observe,
            ToolRisk = ToolRisk.Query,
            Result = "Silver: 500",
            InstructionId = 1
        });

        AgentUiDriver.CloseAgentWindow();
        Window_Agent window = AgentUiDriver.OpenAgentWindow();
        Expect.IsTrue(window != null, "代理視窗應已開啟");
        if (window == null) yield break;

        var groupExpanded = Traverse.Create(window).Field("_groupExpanded").GetValue<Dictionary<TranscriptEntry, bool>>();
        groupExpanded[firstThought] = true;
        Traverse.Create(window).Field("_linesTranscript").SetValue(null);

        using var cts = new CancellationTokenSource();
        Task<ConfirmationDecision> pending = session.ConfirmGate.WaitForInteractiveDecisionAsync(
            "execute_trade",
            ToolText.ConfirmationPrefix + "would trade with Starweaver [PassingShip_1] (negotiator Ali): buy spacer component x4.",
            highRisk: true,
            cts.Token);

        for (int i = 0; i < 30 && session.ActiveConfirmation == null; i++) yield return null;
        Expect.IsTrue(session.ActiveConfirmation != null, "即時確認卡片應已啟動");

        IEnumerator capture = AgentUiDriver.CaptureProof("confirmation-card", frames: 30);
        while (capture.MoveNext()) yield return capture.Current;
        string path = Path.Combine(AgentUiDriver.ProofFolder, "confirmation-card.png");
        Expect.IsTrue(File.Exists(path), "確認卡片截圖應寫入");

        Expect.IsTrue(session.RespondToConfirmation(ConfirmationDecision.Reject), "應可回應拒絕");
        for (int i = 0; i < 30 && !pending.IsCompleted; i++) yield return null;
        Expect.IsTrue(pending.IsCompleted && pending.Result == ConfirmationDecision.Reject, "確認等待應以 Reject 結束");

        AgentUiDriver.CloseAgentWindow();
        session.Transcript.Clear();
    }
}
#pragma warning restore MA0036, S1118
