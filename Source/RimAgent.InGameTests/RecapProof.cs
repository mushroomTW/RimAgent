using System.Collections;
using System.IO;
using DevTools.Testing;
using RimAgent.Agent;
using RimAgent.UI;

namespace RimAgent.InGameTests;

[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class RecapProof
{
    [Test]
    public static IEnumerator RecapCardAndSuggestionRender()
    {
        RimAgentGameComponent component = RimAgentGameComponent.Instance;
        Expect.IsTrue(component != null, "應有 RimAgent 遊戲元件");
        if (component == null) yield break;
        ColonyAgentSession session = component.Session;
        session.Clear();
        int id = session.Transcript.BeginInstruction();
        session.Transcript.Add(new TranscriptEntry { Kind = TranscriptKind.User, Text = "幫我把北邊那塊地種滿米", InstructionId = id });
        session.Transcript.Add(new TranscriptEntry
        {
            Kind = TranscriptKind.Assistant,
            Text = "已在北側建立 24×18 的種植區並設為稻米。",
            InstructionId = id,
            Recap = "北側新增 432 格稻田；種植人手只有一人，可能拖慢播種。\n- 把 Tynan 的種植優先度調到 1\n- 在稻田旁蓋一間冷藏庫"
        });

        AgentUiDriver.CloseAgentWindow();
        Window_Agent window = AgentUiDriver.OpenAgentWindow();
        Expect.IsTrue(window != null, "代理視窗應已開啟");
        if (window == null) yield break;
        IEnumerator capture = AgentUiDriver.CaptureProof("recap-card", frames: 60);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, "recap-card.png")), "摘要卡片截圖應寫入");

        session.PromptSuggestion = "幫我再開一塊溫室種米，撐過冬天";
        capture = AgentUiDriver.CaptureProof("prompt-suggestion", frames: 60);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, "prompt-suggestion.png")), "提示建議截圖應寫入");

        AgentUiDriver.CloseAgentWindow();
        session.Clear();
    }
}
#pragma warning restore MA0036, S1118
