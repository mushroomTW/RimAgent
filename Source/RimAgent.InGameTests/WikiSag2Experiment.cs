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
        "深鑽機要怎麼搭配掃描儀採礦？會有什麼風險？只要回答，不要下任何指令。",
        "風電前面種樹會不會擋到發電？無遮蔽區可以種什麼？只要回答，不要下任何指令。",
        "血源放大器的淨血源收益怎麼算？什麼情況下不划算？只要回答，不要下任何指令。"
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
                int before = session.Transcript.Snapshot().Count;
                var sw = Stopwatch.StartNew();
                string reply;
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
                List<TranscriptEntry> tools = [.. added.Where(e => e.Kind == TranscriptKind.Tool)];
                string errors = string.Join(" | ", added.Where(e => e.Kind == TranscriptKind.Error).Select(e => e.Text));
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
