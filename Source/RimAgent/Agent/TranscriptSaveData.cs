using System.Collections.Generic;
using System.Linq;
using RimAgent.Tools;
using Verse;

namespace RimAgent.Agent;

/// <summary>玩家看得到的對話（指令、回覆與行動紀錄）的存檔形態；AF session 的模型上下文由 GameComponent 另外序列化。</summary>
public sealed class TranscriptEntryData : IExposable
{
    public const int MaxSavedEntries = 200;

    /// <summary>單一欄位上限（工具結果可能很長，存檔時截斷）。</summary>
    public const int MaxFieldChars = 2000;

#pragma warning disable S1104 // RimWorld Scribe requires public fields passed by ref
    public int kind;
    public string text = string.Empty;
    public int instructionId;
    public string toolName = string.Empty;
    public int toolCategory;
    public int toolRisk;
    public string arguments = string.Empty;
    public string result = string.Empty;
    public bool failed;
    public bool cancelled;
    public long durationMs;
    public bool budgetConsumed;
    public bool toolsStripped;
    public int errorKind;
    public string riskCheck = string.Empty;
    public string riskCheckSource = string.Empty;
    public bool autonomous;
    public bool goalRun;
    public bool interjection;
    public string agent = string.Empty;
    public string recap = string.Empty;
#pragma warning restore S1104

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref text, "text", string.Empty);
        Scribe_Values.Look(ref instructionId, "instruction", 0);
        Scribe_Values.Look(ref toolName, "tool", string.Empty);
        Scribe_Values.Look(ref toolCategory, "category", 0);
        Scribe_Values.Look(ref toolRisk, "toolRisk", 0);
        Scribe_Values.Look(ref arguments, "args", string.Empty);
        Scribe_Values.Look(ref result, "result", string.Empty);
        Scribe_Values.Look(ref failed, "failed", defaultValue: false);
        Scribe_Values.Look(ref cancelled, "cancelled", defaultValue: false);
        Scribe_Values.Look(ref durationMs, "durationMs", 0L);
        Scribe_Values.Look(ref budgetConsumed, "budgetConsumed", defaultValue: false);
        Scribe_Values.Look(ref toolsStripped, "stripped", defaultValue: false);
        Scribe_Values.Look(ref errorKind, "error", 0);
        Scribe_Values.Look(ref riskCheck, "risk", string.Empty);
        Scribe_Values.Look(ref riskCheckSource, "riskSource", string.Empty);
        Scribe_Values.Look(ref autonomous, "autonomous", defaultValue: false);
        Scribe_Values.Look(ref goalRun, "goalRun", defaultValue: false);
        Scribe_Values.Look(ref interjection, "interjection", defaultValue: false);
        Scribe_Values.Look(ref agent, "agent", string.Empty);
        Scribe_Values.Look(ref recap, "recap", string.Empty);
    }

    public TranscriptEntry ToEntry()
    {
        return new TranscriptEntry
        {
            Kind = (TranscriptKind)kind,
            Text = text ?? string.Empty,
            InstructionId = instructionId,
            ToolName = toolName ?? string.Empty,
            ToolCategory = (ToolCategory)toolCategory,
            ToolRisk = (ToolRisk)toolRisk,
            Arguments = arguments ?? string.Empty,
            Result = result ?? string.Empty,
            Failed = failed,
            Cancelled = cancelled,
            DurationMs = durationMs,
            BudgetConsumed = budgetConsumed,
            ToolsStripped = toolsStripped,
            ErrorKind = (AgentErrorKind)errorKind,
            RiskCheck = riskCheck ?? string.Empty,
            RiskCheckSource = riskCheckSource ?? string.Empty,
            Autonomous = autonomous,
            GoalRun = goalRun,
            Interjection = interjection,
            Agent = agent ?? string.Empty,
            Recap = string.IsNullOrEmpty(recap) ? null : recap
        };
    }

    public static List<TranscriptEntryData> FromTranscript(AgentTranscript transcript)
    {
        var data = new List<TranscriptEntryData>();
        if (transcript == null) return data;
        // 思考內容只在當局顯示，不存檔：每步一則會吃掉存檔的筆數上限，讓較早的對話提早被裁掉。
        List<TranscriptEntry> entries = [.. transcript.Snapshot().Where(e => e.Kind != TranscriptKind.Reasoning)];
        int start = entries.Count > MaxSavedEntries ? entries.Count - MaxSavedEntries : 0;
        for (int i = start; i < entries.Count; i++)
        {
            TranscriptEntry e = entries[i];
            data.Add(new TranscriptEntryData
            {
                kind = (int)e.Kind,
                text = Truncate(e.Text),
                instructionId = e.InstructionId,
                toolName = e.ToolName ?? string.Empty,
                toolCategory = (int)e.ToolCategory,
                toolRisk = (int)e.ToolRisk,
                arguments = Truncate(e.Arguments),
                result = Truncate(e.Result),
                failed = e.Failed,
                cancelled = e.Cancelled,
                durationMs = e.DurationMs,
                budgetConsumed = e.BudgetConsumed,
                toolsStripped = e.ToolsStripped,
                errorKind = (int)e.ErrorKind,
                riskCheck = e.RiskCheck ?? string.Empty,
                riskCheckSource = e.RiskCheckSource ?? string.Empty,
                autonomous = e.Autonomous,
                goalRun = e.GoalRun,
                interjection = e.Interjection,
                agent = e.Agent ?? string.Empty,
                recap = Truncate(e.Recap ?? string.Empty)
            });
        }
        return data;
    }

    internal static string Truncate(string value)
    {
        return ToolText.TruncateField(value, MaxFieldChars);
    }
}
