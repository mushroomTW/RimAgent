using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using RimAgent.Agent;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>
/// 真模型實測 wiki_search 與 lookup_def 的分工：題目不提示工具名稱，看模型第一個用的百科工具是否符合題型
/// （想了解內容或不知道名稱用 wiki_search；已知名稱要數值或狀態用 lookup_def）。
/// 只有隔離環境的 Config 有 <see cref="MarkerFileName"/> 才啟動；需要載入 Milira Race。
/// 每題的工具呼叫與回覆以訊息輸出，最後一行 "[RimAgent.InGameTests] LookupDefExperiment DONE" 彙總。
/// </summary>
public sealed class LookupDefExperimentComponent : GameComponent
{
    public const string MarkerFileName = "RimAgentLookupDefExperiment.xml";
    private const string LogPrefix = TestHelpers.LogPrefix + "LookupDefExperiment ";
    private static readonly bool Enabled = File.Exists(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName));

    private const string Wiki = "wiki_search";
    private const string Lookup = "lookup_def";
    private const string AnswerOnly = "只要回答，不要下任何指令。";

    private static readonly (string Question, string Expected)[] Cases =
    [
        ("Milira 這個模組有哪些派系？它們各是什麼來歷？", Wiki),
        ("Milira 種族的飛行能力是怎麼運作的？有什麼代價？", Wiki),
        ("有沒有哪件 Milira 裝備是專門用來指揮 Milian 作戰的？", Wiki),
        ("冷氣機的散熱端對著密閉的小房間會怎樣？", Wiki),
        ("做一件 milira daedalus armor 要哪些材料、各多少？我現在的庫存夠嗎？", Lookup),
        ("milira sunblast furnace 佔地多大？要花哪些材料蓋？", Lookup),
        ("突擊步槍的射程和每發傷害是多少？", Lookup),
        ("瘟疫的嚴重度到多少會致命？", Lookup)
    ];

    private bool _started;
    private float _readyAt = -1f;

    public LookupDefExperimentComponent(Verse.Game game)
    {
    }

    public override void GameComponentUpdate()
    {
        if (!Enabled || _started || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
        // 等 RimAgent 自己的初始化跑完再送指令。
        if (_readyAt < 0f) _readyAt = UnityEngine.Time.realtimeSinceStartup + 5f;
        if (UnityEngine.Time.realtimeSinceStartup < _readyAt) return;
        _started = true;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        try
        {
            RimAgentSettings settings = RimAgentMod.Settings;
            RimAgentGameComponent agent = RimAgentGameComponent.Instance;
            if (settings == null || agent == null)
            {
                Log.Warning(LogPrefix + $"FAIL not started: settings={settings != null}, component={agent != null}");
                return;
            }
            XElement marker = XDocument.Parse(await File.ReadAllTextAsync(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName))).Root;
            string model = (string)marker?.Attribute("model");
            // 只改隔離環境記憶體裡的設定：關掉自主任務免得插隊，確認模式讓行動類工具停在待確認。
            if (!string.IsNullOrEmpty(model)) settings.agentModel = model;
            settings.reasoningRouting = false;
            settings.reasoning = ReasoningLevel.Medium;
            settings.mode = AgentMode.Confirm;
            settings.autonomousCare = false;
            settings.recordRuns = true;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;

            int rounds = (int?)marker?.Attribute("rounds") ?? 1;
            var summary = new List<string>();
            for (int round = 1; round <= rounds; round++)
            {
                for (int i = 0; i < Cases.Length; i++) summary.Add(await RunCaseAsync(agent.Session, round, i));
            }
            Log.Warning(LogPrefix + "DONE: " + string.Join("; ", summary));
        }
        catch (Exception ex)
        {
            Log.Warning(LogPrefix + "FAIL exception: " + ex);
        }
    }

    private static async Task<string> RunCaseAsync(ColonyAgentSession session, int round, int index)
    {
        (string question, string expected) = Cases[index];
        // 每題都從空白對話開始，前一題查過的內容才不會影響選工具。
        session.Clear();
        int before = session.Transcript.Snapshot().Count;
        string reply;
        try
        {
            reply = await session.SendAsync(question + AnswerOnly);
        }
        catch (Exception ex)
        {
            reply = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
        }
        List<TranscriptEntry> added = [.. session.Transcript.Snapshot().Skip(before)];
        List<TranscriptEntry> tools = [.. added.Where(e => e.Kind == TranscriptKind.Tool)];
        string errors = string.Join(" | ", added.Where(e => e.Kind == TranscriptKind.Error).Select(e => e.Text));
        string first = tools.Select(t => t.ToolName).FirstOrDefault(n => n is Wiki or Lookup) ?? "none";
        string verdict = first == expected ? "OK" : "MISS";
        if (errors.Length > 0) verdict = "INVALID";
        string line = string.Create(CultureInfo.InvariantCulture, $"R{round}Q{index + 1} {verdict} first={first} expected={expected} wiki={tools.Count(t => t.ToolName == Wiki)} lookup={tools.Count(t => t.ToolName == Lookup)} tools={tools.Count}");
        Log.Warning(LogPrefix + line + "\n" + question + "\n" +
                    string.Join('\n', tools.Select(t => $"- {t.ToolName}({t.Arguments}){(t.Failed ? " FAILED" : string.Empty)} => {Short(t.Result, 300)}")) +
                    (errors.Length > 0 ? "\nErrors: " + errors : string.Empty) +
                    "\nReply:\n" + (reply ?? "(null)"));
        return line;
    }

    private static string Short(string text, int max)
    {
        string flat = (text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", " / ", StringComparison.Ordinal);
        return flat.Length > max ? flat[..max] + "…" : flat;
    }
}
