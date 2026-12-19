using System.Collections;
using DevTools.Testing;
using RimAgent.UI;
using UnityEngine;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// 回歸：對話區置頂的工具群組標頭點了不收合。標頭在捲動區之後才註冊按鈕，
/// 底下可框選的 TextArea 先處理 MouseDown 把事件用掉。這裡用真的 Waylith GUI 驗證
/// 置頂標頭使用的 <see cref="Window_Agent.OverlayClickedBeforeContent"/> 收得到點擊，並保留反向順序作為引擎行為的對照。
/// </summary>
[TestFixture(TestType.Playing)]
[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.All)]
#pragma warning disable MA0036, S1118 // 類別不能改成 static，否則 DevTools 無法以公開建構式註冊
internal sealed class StickyHeaderClickTests
{
    [Test]
    public static IEnumerator OverlayButtonRegisteredBeforeTextAreaGetsClick()
    {
        bool? before = null;
        bool? after = null;
        IEnumerator run = Click(buttonFirst: true, r => before = r);
        while (run.MoveNext()) yield return run.Current;
        run = Click(buttonFirst: false, r => after = r);
        while (run.MoveNext()) yield return run.Current;

        Expect.IsTrue(before == true, "OverlayClickedBeforeContent 的浮層按鈕應收到點擊");
        Expect.IsTrue(after == false, "TextArea 之後註冊的按鈕會被吃掉點擊；若 Waylith 改了行為，置頂標頭的提前註冊可以拿掉");
    }

    private static IEnumerator Click(bool buttonFirst, System.Action<bool> report)
    {
        var probe = new OverlayClickProbeWindow(buttonFirst);
        Find.WindowStack.Add(probe);
        for (int i = 0; i < 60 && probe.Clicked == null; i++) yield return null;
        Find.WindowStack.TryRemove(probe, doCloseSound: false);
        Expect.IsTrue(probe.Clicked != null, "探測視窗沒有跑完");
        report(probe.Clicked.GetValueOrDefault());
    }

    /// <summary>
    /// 每輪 Repaint 只推進一步，按下與放開各在一輪。Waylith 的 Event.type 在 hotControl 為 0 且實體滑鼠不在可點範圍時
    /// 把滑鼠事件讀成 Ignore（UnityStubs Event.type，RimWorld 1.7），測試時滑鼠不在視窗上，所以注入期間借一個非零 hotControl。
    /// 不畫捲動區：進出群組會用實體滑鼠改寫事件座標，合成點擊就不準了。
    /// </summary>
    private sealed class OverlayClickProbeWindow : Window
    {
        private readonly bool _buttonFirst;
        private int _step;

        public OverlayClickProbeWindow(bool buttonFirst) => _buttonFirst = buttonFirst;

        public bool? Clicked { get; private set; }

        public override Vector2 InitialSize => new(400f, 240f);

        public override void DoWindowContents(Rect inRect)
        {
            if (Clicked != null || Event.current.type != EventType.Repaint) return;
            var textRect = new Rect(0f, 0f, inRect.width, 160f);
            var overlay = new Rect(0f, 0f, inRect.width, 30f);
            switch (_step++)
            {
                case 0:
                    Draw(textRect, overlay);
                    break;
                case 1:
                    Inject(EventType.mouseDown, overlay, () => Draw(textRect, overlay));
                    break;
                default:
                    Inject(EventType.mouseUp, overlay, () => Clicked = Draw(textRect, overlay));
                    break;
            }
        }

        private const int FakeHotControl = 987654;

        private static void Inject(EventType type, Rect overlay, System.Action draw)
        {
            Event repaint = Event.current;
            Event.current = new Event { type = type, button = 0, mousePosition = overlay.center };
            GUIUtility.hotControl = FakeHotControl;
            try
            {
                draw();
            }
            finally
            {
                GUIUtility.hotControl = 0;
                Event.current = repaint;
            }
        }

        private bool Draw(Rect textRect, Rect overlay)
        {
            if (_buttonFirst)
            {
                return Window_Agent.OverlayClickedBeforeContent(overlay, active: true,
                    () => GUI.TextArea(textRect, "思考文字", Window_Agent.GetSelectableStyle()));
            }
            GUI.TextArea(textRect, "思考文字", Window_Agent.GetSelectableStyle());
            return Widgets.ButtonInvisible(overlay);
        }
    }
}
#pragma warning restore MA0036, S1118
