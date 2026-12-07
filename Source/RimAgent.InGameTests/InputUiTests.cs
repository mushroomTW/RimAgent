using System.Collections;
using DevTools.Testing;
using RimAgent.UI;
using UnityEngine;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>主輸入框的回歸測試：用真的 Waylith GUI 跑 TextArea，送合成按鍵事件。</summary>
[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class InputUiTests
{
    /// <summary>
    /// 回歸：多行輸入時首行被切掉一半。按 Shift+Enter 那一下框仍是一行高，Waylith 把內容往下捲；
    /// 下一幀框長高了卻不回捲，首行一直被裁掉。
    /// </summary>
    [Test]
    public static IEnumerator NewlineDoesNotLeaveFirstLineScrolledOut()
    {
        var probe = new InputScrollProbeWindow();
        Find.WindowStack.Add(probe);
        for (int i = 0; i < 60 && probe.ScrollY == null; i++) yield return null;
        Find.WindowStack.TryRemove(probe, doCloseSound: false);

        Expect.IsTrue(probe.ScrollY != null, "探測視窗沒有跑完");
        Expect.AreEqual("abc\n", probe.Text, "Shift+Enter 應插入換行");
        Expect.AreEqual(0f, probe.ScrollY.GetValueOrDefault(-1f), "框已容納全部內容，不該捲動");
    }

    /// <summary>
    /// 同名控制項在同一輪繪製重複出現會拿到不同 ID（UnityStubs GUI.ConsumeNextControlName，RimWorld 1.7.5028），
    /// 所以每輪 Repaint 只畫一次輸入框、分步推進。
    /// </summary>
    private sealed class InputScrollProbeWindow : Window
    {
        private const string ControlName = "RimAgentTest.InputScroll";
        private int _step;

        public float? ScrollY { get; private set; }

        public string Text { get; private set; } = "abc";

        public override Vector2 InitialSize => new(400f, 200f);

        public override void DoWindowContents(Rect inRect)
        {
            if (ScrollY != null || Event.current.type != EventType.Repaint) return;
            GUIStyle style = Window_Agent.GetBareTextAreaStyle();
            var rect = new Rect(0f, 0f, inRect.width, style.CalcHeight(new GUIContent(Text), inRect.width));
            GUI.SetNextControlName(ControlName);
            switch (_step++)
            {
                case 0:
                    GUI.TextArea(rect, Text, style);
                    GUI.FocusControl(ControlName);
                    break;
                case 1:
                    GUI.TextArea(rect, Text, style);
                    TextEditor editor = FocusedEditor();
                    editor.cursorIndex = editor.selectIndex = Text.Length;
                    break;
                case 2:
                    Event repaint = Event.current;
                    Event.current = new Event { type = EventType.KeyDown, keyCode = KeyCode.Return, character = '\n', modifiers = EventModifiers.Shift };
                    try
                    {
                        Text = GUI.TextArea(Window_Agent.InputTextRect(rect), Text, style);
                    }
                    finally
                    {
                        Event.current = repaint;
                    }
                    break;
                default:
                    GUI.TextArea(rect, Text, style);
                    ScrollY = FocusedEditor().scrollOffset.y;
                    break;
            }
        }

        private static TextEditor FocusedEditor() => (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
    }
}
#pragma warning restore MA0036, S1118
