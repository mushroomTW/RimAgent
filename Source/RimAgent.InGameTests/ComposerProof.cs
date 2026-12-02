using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DevTools.Testing;
using RimAgent.Agent;
using RimAgent.UI;

namespace RimAgent.InGameTests;

[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class ComposerProof
{
    [Test]
    public static IEnumerator ComposerShowsGoalBarAndControls()
    {
        RimAgentGameComponent component = RimAgentGameComponent.Instance;
        Expect.IsTrue(component != null, "應有 RimAgent 遊戲元件");
        if (component == null) yield break;
        List<string> saved = [.. component.Goals];
        bool savedPaused = component.GoalPaused;

        component.ClearGoals();
        component.AddGoal("研發電力，以研究頁顯示「電力」已完成確認；過程中不拆除既有建築。卡住時說明試過什麼與需要玩家提供什麼。");
        component.AddGoal("蓋一間至少 3 張病床的醫院");
        component.AddGoal("儲存 30 天份的簡易餐");
        // 暫停，避免截圖期間真的呼叫模型跑目標。
        component.PauseGoal();

        AgentUiDriver.CloseAgentWindow();
        Window_Agent window = AgentUiDriver.OpenAgentWindow();
        Expect.IsTrue(window != null, "代理視窗應已開啟");
        if (window == null) yield break;

        IEnumerator capture = AgentUiDriver.CaptureProof("composer-collapsed", frames: 60);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, "composer-collapsed.png")), "收合截圖應寫入");

        window.ToggleGoalList();
        capture = AgentUiDriver.CaptureProof("composer-expanded", frames: 60);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, "composer-expanded.png")), "展開截圖應寫入");

        string viaSlash = GoalCommandHandler.Execute(component, "remove 1", () => false, () => { }, Window_Agent.TranslateGoal);
        Expect.IsTrue(component.Goals.Count == 3, "/goal remove 不應再新增或刪除目標：" + viaSlash);

        AgentUiDriver.CloseAgentWindow();
        component.ClearGoals();
        foreach (string goal in saved.Where(g => g.Length > 0)) component.AddGoal(goal);
        if (savedPaused) component.PauseGoal();
    }
}
#pragma warning restore MA0036, S1118
