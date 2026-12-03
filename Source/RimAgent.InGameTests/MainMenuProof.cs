using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using DevTools.Testing;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;
using RimAgent.UI;
using UnityEngine;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>主選單就能用 RimAgent：收合頭像常駐、展開後是主選單會話，只帶不需要遊戲的工具。</summary>
[TestFixture(TestType.MainMenu)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class MainMenuProof
{
    [Test]
    public static IEnumerator IconExpandsIntoTheMainMenuSession()
    {
        for (int i = 0; i < 5; i++) yield return null;
        Window_Agent icon = Find.WindowStack.WindowOfType<Window_Agent>();
        Expect.IsTrue(icon != null, "主選單應有收合頭像");
        IEnumerator capture = AgentUiDriver.CaptureProof("main-menu-icon");
        while (capture.MoveNext()) yield return capture.Current;

        Window_Agent.Toggle();
        RimAgentGameComponent host = RimAgentGameComponent.Active;
        Expect.IsTrue(host != null && host.IsMainMenu, "主選單應交給主選單宿主");
        if (host == null) yield break;
        ColonyAgentSession session = host.Session;

        ColonyAgentSession.ContextPart tools = session.GetContextBreakdown().Single(p => p.Key == "Tools");
        Log.Message(TestHelpers.LogPrefix + "main menu tools " + tools.Count.ToString(CultureInfo.InvariantCulture) + " ~" + tools.Tokens.ToString(CultureInfo.InvariantCulture) + " tokens");
        Expect.IsTrue(tools.Count <= 16, "主選單不該帶遊戲工具，實際 " + tools.Count.ToString(CultureInfo.InvariantCulture));

        Window_Agent window = Find.WindowStack.WindowOfType<Window_Agent>();
        Window_Agent.ContextPanel.ToggleContextPanel(session, new Vector2(window.windowRect.xMax, window.windowRect.y + 40f));
        capture = AgentUiDriver.CaptureProof("main-menu-window", frames: 30);
        while (capture.MoveNext()) yield return capture.Current;
        Expect.IsTrue(File.Exists(Path.Combine(AgentUiDriver.ProofFolder, "main-menu-window.png")), "截圖應寫入");
        Find.WindowStack.WindowOfType<Window_Agent.ContextPanel>()?.Close(doCloseSound: false);
    }

    [Test]
    public static void ListSavesReadsTheRealSaveFolder()
    {
        string text = new MainMenuSaveTools(new RimWorldGameWorld(boundGame: null, mainMenu: true)).ListSaves();
        Log.Message(TestHelpers.LogPrefix + "main menu list_saves: " + text);
        Expect.IsTrue(text.Length > 0, "list_saves 應有輸出");
    }
}
#pragma warning restore MA0036, S1118
