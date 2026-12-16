using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RimAgent.Agent;
using Verse;

namespace RimAgent.InGameTests;

public sealed class WikiSag2ExperimentComponent : GameComponent
{
    public const string MarkerFileName = "RimAgentWikiSag2Experiment.xml";
    private const string LogPrefix = TestHelpers.LogPrefix + "WikiSag2Experiment ";
    private static readonly bool Enabled = File.Exists(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName));

    private static readonly string[] Questions =
    [
        "冷氣機的散熱端如果對著密閉小房間會怎樣？雙層牆對保溫有什麼效果？只要回答，不要下任何指令。",
        "怎麼把醫院的手術成功率和治療品質拉到最高？除了醫療床還需要搭配什麼設施和地板？只要回答，不要下任何指令。",
        "太阳灯耗电多少瓦？一个太阳灯最多可以覆盖多少个水培盆？只要回答，不要下任何指令。",
        "How does EMP adaptation work on mechanoids, and how long does the stun last? Answer only, do not issue any orders.",
        "有毒廢料袋要怎麼保存才不會溶化？機械師排出的廢料有哪些處理方式？只要回答，不要下任何指令。",
        "靈能者要怎麼提升冥想速度？不同背景的小人適合哪些冥想焦點？只要回答，不要下任何指令。",
        "如何降低奴隸叛亂的機率？武器放在哪裡會影響叛亂間隔？只要回答，不要下任何指令。",
        "異常實體的收容強度怎麼計算？要怎麼蓋收容室才能把逃脫風險降到最低？只要回答，不要下任何指令。",
        "重力船（Gravship）的核心引擎需要什麼燃料？在軌道上要怎麼避免缺氧？只要回答，不要下任何指令。",
        "RimWorld 1.7 裡「量子反物質反應爐（Quantum Antimatter Reactor）」的發電量、冷卻液消耗率跟精確爆炸半徑是多少？只要回答，不要下任何指令。"
    ];

    private bool _started;
    private float _readyAt = -1f;

    public WikiSag2ExperimentComponent(Verse.Game game)
    {
    }

    public override void GameComponentUpdate()
    {
        if (!Enabled || _started || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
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

            settings.mode = AgentMode.Confirm;
            settings.autonomousCare = false;
            settings.recordRuns = true;

            ColonyAgentSession session = agent.Session;
            bool decisionReady = DecisionServiceFactory.CanUseDecisionModel();
            Log.Warning(LogPrefix + $"START model={session.CurrentAgentModel ?? "(default)"} decisionModelReady={decisionReady}");
            var summary = new List<string>();
            for (int i = 0; i < Questions.Length; i++)
            {
                if (i > 0) await Task.Delay(10_000);
                string reply = null;
                List<TranscriptEntry> tools = [];
                string errors = string.Empty;
                var sw = new Stopwatch();
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    session.Clear();
                    int before = session.Transcript.Snapshot().Count;
                    sw.Restart();
                    try
                    {
                        reply = await session.SendAsync(Questions[i]);
                    }
                    catch (Exception ex)
                    {
                        reply = "EXCEPTION " + ex.GetType().Name + ": " + ex.Message;
                    }
                    sw.Stop();

                    List<TranscriptEntry> added = [.. session.Transcript.Snapshot().Skip(before)];
                    tools = [.. added.Where(e => e.Kind == TranscriptKind.Tool)];
                    errors = string.Join(" | ", added.Where(e => e.Kind == TranscriptKind.Error).Select(e => e.Text));
                    if (!errors.Contains("anti-abuse cooldown", StringComparison.OrdinalIgnoreCase)) break;
                    Log.Warning(LogPrefix + string.Create(CultureInfo.InvariantCulture, $"Q{i + 1} hit cooldown on attempt {attempt + 1}, waiting 65s..."));
                    await Task.Delay(65_000);
                }

                Log.Warning(LogPrefix + string.Create(CultureInfo.InvariantCulture, $"Q{i + 1} ({sw.ElapsedMilliseconds} ms): {Questions[i]}\nTools ({tools.Count}):\n") +
                            string.Join('\n', tools.Select(t => $"- {t.ToolName}({t.Arguments}){(t.Failed ? " FAILED" : string.Empty)} => {Short(t.Result, 450)}")) +
                            (errors.Length > 0 ? "\nErrors: " + errors : string.Empty) +
                            "\nReply:\n" + (reply ?? "(null)"));
                int wikiSearches = tools.Count(t => t.ToolName == "wiki_search");
                int wikiReads = tools.Count(t => t.ToolName == "wiki_read");
                summary.Add(string.Create(CultureInfo.InvariantCulture, $"Q{i + 1}({sw.ElapsedMilliseconds}ms) tools={tools.Count} wiki_search={wikiSearches} wiki_read={wikiReads} reply={(reply == null ? "null" : "ok")}"));
            }

            Log.Warning(LogPrefix + "DONE: " + string.Join("; ", summary));
        }
        catch (Exception ex)
        {
            Log.Warning(LogPrefix + "FAIL exception: " + ex);
        }
    }

    private static string Short(string text, int max)
    {
        string flat = (text ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", " / ", StringComparison.Ordinal);
        return flat.Length > max ? flat[..max] + "…" : flat;
    }
}
