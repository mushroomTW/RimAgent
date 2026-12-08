using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RimAgent.Agent;
using Verse;

namespace RimAgent.InGameTests;

/// <summary>真模型實測摘要卡片與提示建議：需要玩家的框架設定與金鑰。</summary>
public sealed class RecapCheckComponent : GameComponent
{
    private const string MarkerFileName = "RimAgentRecapCheck.xml";
    private bool _started;

    public RecapCheckComponent(Verse.Game game)
    {
    }

    public override void GameComponentUpdate()
    {
        if (_started || Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return;
        _started = true;
        if (!File.Exists(Path.Combine(GenFilePaths.ConfigFolderPath, MarkerFileName))) return;
        _ = RunAsync();
    }

    private static async Task RunAsync()
    {
        string prefix = TestHelpers.LogPrefix + "RecapCheck ";
        try
        {
            RimAgentSettings settings = RimAgentMod.Settings;
            settings.agentModel = EndgameExperimentBase.FreeModel;
            settings.promptSuggestions = true;
            ColonyAgentSession session = RimAgentGameComponent.Instance.Session;

            settings.runRecap = true;
            session.Clear();
            await RunOnce(session, prefix + "recap-on ", "看一下殖民地概況，告訴我目前最缺什麼資源。");

            settings.runRecap = false;
            session.Clear();
            await RunOnce(session, prefix + "recap-off ", "看一下殖民地概況，告訴我目前最缺什麼資源。");
            Log.Warning(prefix + "DONE");
        }
        catch (Exception ex)
        {
            Log.Warning(prefix + "FAIL exception: " + ex);
        }
    }

    private static async Task RunOnce(ColonyAgentSession session, string prefix, string instruction)
    {
        string reply = await session.SendAsync(instruction);
        TranscriptEntry assistant = session.Transcript.Snapshot().LastOrDefault(e => e.Kind == TranscriptKind.Assistant);
        int tools = session.Transcript.Snapshot().Count(e => e.Kind == TranscriptKind.Tool);
        Log.Warning(prefix + "tools=" + tools + " reply=" + Flat(reply) + " | recap=" + Flat(assistant?.Recap));
        for (int i = 0; i < 120 && session.PromptSuggestion == null; i++) await Task.Delay(500);
        Log.Warning(prefix + "suggestion=" + Flat(session.PromptSuggestion));
    }

    private static string Flat(string text) => text == null ? "(null)" : text.Replace('\n', '⏎');
}
