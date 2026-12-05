using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DevTools.Testing;
using RimAgent.Agent;
using RimAgent.UI;
using UnityEngine;

namespace RimAgent.InGameTests;

[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class LayoutProof
{
    [Test]
    public static IEnumerator SidebarPagesHeroAndNarrowLayoutsRender()
    {
        RimAgentGameComponent component = RimAgentGameComponent.Instance;
        Expect.IsTrue(component != null, "應有 RimAgent 遊戲元件");
        if (component == null) yield break;
        List<string> saved = [.. component.Goals];
        bool savedPaused = component.GoalPaused;

        component.ClearGoals();
        component.AddGoal("發射飛船離開邊緣世界");
        component.AddGoal("冬天前存夠 30 天份的簡易餐");
        // 暫停，避免截圖期間真的呼叫模型跑目標。
        component.PauseGoal();
        // 待辦平常由模型呼叫工具產生；截圖直接填入快照。
        component.Session.Todos =
        [
            new("確認飛船零件研究樹", IsComplete: true),
            new("盤點鈾、塑鋼、高階零件", IsComplete: true),
            new("研究飛船反應爐", IsComplete: false),
            new("建造船體與冬眠艙 ×6", IsComplete: false),
            new("撐過 15 天啟動防守", IsComplete: false)
        ];

        AgentUiDriver.CloseAgentWindow();
        Window_Agent window = AgentUiDriver.OpenAgentWindow();
        Expect.IsTrue(window != null, "代理視窗應已開啟");
        if (window == null) yield break;

        Expect.IsFalse(window.SidebarOpen, "目標與計畫側邊欄預設應收起");
        window.windowRect = new Rect(80f, 60f, 1000f, 640f);
        window.SidebarOpen = true;
        IEnumerator capture = Capture("layout-sidebar");
        while (capture.MoveNext()) yield return capture.Current;

        component.Session.Clear();
        window.SidebarOpen = false;
        capture = Capture("layout-hero");
        while (capture.MoveNext()) yield return capture.Current;

        RimAgentSettings settings = RimAgentMod.Settings;
        ReasoningLevel savedLevel = settings.reasoning;
        bool savedRouting = settings.reasoningRouting;
        settings.reasoning = ReasoningLevel.Medium;
        settings.reasoningRouting = false;
        Window_Agent.ReasoningPanel.TogglePanel(() => { }, new Vector2(window.windowRect.xMax - 40f, window.windowRect.yMax - 70f));
        capture = Capture("layout-reasoning");
        while (capture.MoveNext()) yield return capture.Current;
        Verse.Find.WindowStack.WindowOfType<Window_Agent.ReasoningPanel>()?.Close(doCloseSound: false);
        settings.reasoning = savedLevel;
        settings.reasoningRouting = savedRouting;

        // 展開第一個技能：SKILL.md 在背景讀，截圖要看到內文而不是「讀取中」。
        string firstSkill = component.Skills.Items.Select(s => s.Frontmatter.Name).FirstOrDefault() ?? string.Empty;
        window.Page = Window_Agent.AgentPage.Skills;
        window.ExpandedItem = "skill:" + firstSkill;
        capture = Capture("layout-skills");
        while (capture.MoveNext()) yield return capture.Current;

        const string memoryName = "layout_proof_note.md";
        _ = component.Memory.SaveScope.WriteAsync(memoryName, "# 糧食計畫\n\n冬天前要存 **30 天份**的簡易餐。\n\n- 擴建冷凍庫\n- 第二座爐灶用 `add_bill` 掛「直到 30 份」");
        window.Page = Window_Agent.AgentPage.Memory;
        window.ExpandedItem = "memory:save:" + memoryName;
        capture = Capture("layout-memory");
        while (capture.MoveNext()) yield return capture.Current;
        _ = component.Memory.SaveScope.DeleteAsync(memoryName);

        window.Page = Window_Agent.AgentPage.Mcp;
        capture = Capture("layout-mcp");
        while (capture.MoveNext()) yield return capture.Current;

        window.Page = Window_Agent.AgentPage.Chat;
        window.windowRect = new Rect(80f, 60f, 600f, 480f);
        capture = Capture("layout-narrow");
        while (capture.MoveNext()) yield return capture.Current;

        AgentUiDriver.CloseAgentWindow();
        component.ClearGoals();
        foreach (string goal in saved.Where(g => g.Length > 0)) component.AddGoal(goal);
        if (savedPaused) component.PauseGoal();
    }

    private static IEnumerator Capture(string name)
    {
        IEnumerator capture = AgentUiDriver.CaptureProof(name, frames: 60);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, name + ".png")), name + " 截圖應寫入");
    }
}
#pragma warning restore MA0036, S1118
