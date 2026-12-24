using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using RimAgent.Agent;

namespace RimAgent.Tools;

/// <summary>
/// 每一步都呼叫原本的工具實例，所以權限、模式、確認閘門、分類器、
/// 額度與行動紀錄都照常套用；本身不經 <see cref="LoggingAIFunction"/>，避免閘門的呼叫狀態巢狀。
/// </summary>
internal sealed class ScriptTools
{
    public const string ToolName = "run_script";

    /// <summary>展開 for_each 後一次最多執行的呼叫數；再多就該分批，讓模型看過結果再繼續。</summary>
    internal const int MaxCalls = 30;

    private const int MaxArgsShown = 120;

    /// <summary>工具說明裡的範例；參數必須與實際工具一致，由單元測試核對。</summary>
    internal const string Example =
        "[{\"tool\":\"set_time_speed\",\"args\":{\"speed\":\"Paused\"}}," +
        "{\"tool\":\"place_blueprint\",\"args\":{\"building\":\"wall\",\"shape\":\"single\",\"x2\":0,\"z2\":0,\"rotation\":0,\"stuff\":\"wood\"}," +
        "\"for_each\":[{\"x\":10,\"z\":5},{\"x\":12,\"z\":5}]}]";

    private readonly Func<IList<AITool>> _availableTools;
    private readonly ToolOutputStore? _outputs;
    private readonly PlayerInterjections? _interjections;
    private readonly ConfirmationGate? _gate;
    private readonly IRiskChecker? _classifier;
    private readonly AgentTranscript? _transcript;
    private readonly AgentActivityTracker? _activity;
    private readonly FailureLoopGuard? _loopGuard;

#pragma warning disable S107 // 建構子參數皆為選用相依元件，無需重構
    public ScriptTools(
        Func<IList<AITool>> availableTools,
        ToolOutputStore? outputs = null,
        PlayerInterjections? interjections = null,
        ConfirmationGate? gate = null,
        IRiskChecker? classifier = null,
        AgentTranscript? transcript = null,
        AgentActivityTracker? activity = null,
        FailureLoopGuard? loopGuard = null)
    {
        _availableTools = availableTools ?? throw new ArgumentNullException(nameof(availableTools));
        _outputs = outputs;
        _interjections = interjections;
        _gate = gate;
        _classifier = classifier;
        _transcript = transcript;
        _activity = activity;
        _loopGuard = loopGuard;
    }
#pragma warning restore S107

    internal const int AutoFoldThreshold = 4;

    private sealed class Call
    {
        public required AIFunction Function;
        public required Dictionary<string, object?> Arguments;
        public int ForEachGroup;
        public RiskVerdict? BatchVerdict;
    }

    private sealed class StepOutcome
    {
        public required int Index;
        public required Call Call;
        public required string Text;
        public required bool Failed;
        public required bool Foldable;
    }

    [Description("Runs several tool calls in order in one step and returns all their results, instead of one call per step. " +
                 "steps is a JSON array; each item is {\"tool\": name, \"args\": {...}} and may add \"for_each\": [{...}, ...] " +
                 "to repeat the tool once per object, each merged over args. Example: " +
                 Example + ". " +
                 "Any tool you can call works. Stops at the first error unless continueOnError is true, " +
                 "and always stops when an action needs the player's confirmation or the player sends a message. Max 30 calls. " +
                 "Use it for steps whose arguments you already know; check results before scripting steps that depend on them.")]
    public async Task<string> RunScript(
        [Description("JSON array of steps as described above.")] string steps,
        [Description("true keeps going after a failed call; default stops at the first error.")] bool continueOnError = false,
        [Description("true folds repeated successful action calls into one summary line; large for_each batches (4+) fold automatically.")] bool compact = false,
        CancellationToken cancellationToken = default)
    {
        if (!TryParse(steps, out List<Call> calls, out string? error))
        {
            string errorText = ToolText.Error(error);
            string? redirect = _loopGuard?.Observe(ToolName, errorText);
            return redirect == null ? errorText : errorText + redirect;
        }

        string? batchRejection = await TryBatchClassifyAsync(calls, cancellationToken);
        if (batchRejection != null) return batchRejection;

        (List<StepOutcome> outcomes, int ok, int failed, int ran, string? stopReason) =
            await ExecuteCallsAsync(calls, continueOnError, cancellationToken);

        var sb = new StringBuilder();
        AppendOutcomes(sb, outcomes, compact);
        sb.Append("Ran ").Append(ran).Append(" of ").Append(calls.Count).Append(" calls: ")
          .Append(ok).Append(" ok, ").Append(failed).Append(" failed.");
        if (stopReason != null && ran < calls.Count)
        {
            sb.Append(" Stopped because ").Append(stopReason).Append("; ").Append(calls.Count - ran).Append(" not run.");
        }
        // 單一步驟的結果已由工具自己截斷並存好原文；再截一次會切掉那段註記，還把殘缺版當成完整輸出存起來。
        if (outcomes.Count == 1 && outcomes[0].Call.Function is LoggingAIFunction) return sb.ToString();
        return ToolOutputLimit.Apply(sb.ToString(), store: _outputs);
    }

    /// <summary>steps 的 schema 維持字串，但模型常直接送 JSON 陣列；MEAI 預設會丟 JsonException，整批都不執行。</summary>
    public AIFunction CreateFunction() => AIFunctionFactory.Create(RunScript, new AIFunctionFactoryOptions
    {
        Name = ToolName,
        ConfigureParameterBinding = parameter => string.Equals(parameter.Name, "steps", StringComparison.Ordinal)
            ? new AIFunctionFactoryOptions.ParameterBindingOptions { BindParameter = (_, arguments) => StepsText(arguments) }
            : default
    });

    private static string StepsText(AIFunctionArguments arguments)
    {
        if (!arguments.TryGetValue("steps", out object? value)) return string.Empty;
        if (value is JsonElement { ValueKind: not JsonValueKind.String } json) return json.GetRawText();
        return value?.ToString() ?? string.Empty;
    }

    private async Task<(List<StepOutcome> Outcomes, int Ok, int Failed, int Ran, string? StopReason)> ExecuteCallsAsync(
        List<Call> calls, bool continueOnError, CancellationToken cancellationToken)
    {
        var outcomes = new List<StepOutcome>(calls.Count);
        int ok = 0;
        int failed = 0;
        int ran = 0;
        string? stopReason = null;
        foreach (Call call in calls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ran++;
            int deliveredBefore = _interjections?.Delivered ?? 0;
            string text = await InvokeAsync(call, cancellationToken);
            bool callFailed = text.StartsWith(ToolText.ErrorPrefix, StringComparison.Ordinal);
            bool needsConfirmation = text.StartsWith(ToolText.ConfirmationPrefix, StringComparison.Ordinal);
            bool interjected = (_interjections?.Delivered ?? 0) != deliveredBefore;
            if (callFailed) failed++;
            else ok++;
            bool isAction = call.Function is LoggingAIFunction { Risk: not ToolRisk.Query };
            outcomes.Add(new StepOutcome
            {
                Index = ran,
                Call = call,
                Text = text.Trim(),
                Failed = callFailed,
                Foldable = isAction && !callFailed && !needsConfirmation && !interjected && !HasWarning(text)
            });

            stopReason = GetStopReason(needsConfirmation, interjected, callFailed, continueOnError);
            if (stopReason != null) break;
        }
        return (outcomes, ok, failed, ran, stopReason);
    }

    private static string? GetStopReason(bool needsConfirmation, bool interjected, bool callFailed, bool continueOnError)
    {
        if (needsConfirmation) return "that action waits for the player's confirmation; run the remaining steps after it is confirmed";
        if (interjected) return "the player sent a message; read it before continuing";
        if (callFailed && !continueOnError) return "a call failed";
        return null;
    }

    /// <summary>自動模式下有多筆變更步驟時，合併為單次分類器呼叫，將串列審查壓成 1/N。</summary>
    private async Task<string?> TryBatchClassifyAsync(List<Call> calls, CancellationToken cancellationToken)
    {
        if (_gate == null || _classifier == null || _gate.Mode != AgentMode.Auto) return null;
        List<Call> actionCalls = [.. calls.Where(c => c.Function is LoggingAIFunction fn && _gate.Decide(fn.Risk, fn.Name, LoggingAIFunction.CallKey(c.Arguments), c.Arguments, hasClassifier: true) == GateAction.Classify)];
        if (actionCalls.Count < 2) return null;
        // 含動態目標、刪單、切圖或外部 MCP 呼叫的腳本退回逐一審查，避免預覽與執行間 TOCTOU。
        if (actionCalls.Any(c => AgentToolRegistry.IsUnsafeForBatchClassification(c.Function.Name))) return null;

        var previewed = new List<(Call Call, string Preview)>(actionCalls.Count);
        foreach (Call call in actionCalls)
        {
            var fn = (LoggingAIFunction)call.Function;
            string? preview = await fn.PreviewForBatchAsync(call.Arguments, cancellationToken);
            if (preview != null) previewed.Add((call, preview.Trim()));
        }
        if (previewed.Count < 2) return null;
        return await ClassifyPreviewedBatchAsync(previewed, cancellationToken);
    }

    private async Task<string?> ClassifyPreviewedBatchAsync(List<(Call Call, string Preview)> previewed, CancellationToken cancellationToken)
    {
        var argsSummary = new StringBuilder();
        var previewSummary = new StringBuilder();
        for (int i = 0; i < previewed.Count; i++)
        {
            (Call call, string preview) = previewed[i];
            argsSummary.Append(i + 1).Append(". ").Append(call.Function.Name).Append('(').Append(Describe(call.Arguments)).AppendLine(")");
            previewSummary.Append(i + 1).Append(". ").AppendLine(preview);
        }

        string rawArgs = argsSummary.ToString().TrimEnd();
        string rawPreview = previewSummary.ToString().TrimEnd();
        // 合併摘要若超過截斷上限，退回逐一審查，避免中段呼叫落入截斷盲區。
        if (rawArgs.Length > ToolOutputLimit.MaxResultChars || rawPreview.Length > ToolOutputLimit.MaxResultChars) return null;

        RiskVerdict verdict;
        using (_activity?.Begin(AgentActivityKind.Checking, ToolName))
        {
            verdict = await _classifier!.ClassifyAsync(new RiskQuestion
            {
                Instruction = _transcript?.CurrentInstructionText ?? string.Empty,
                ToolName = ToolName,
                Arguments = rawArgs,
                Preview = rawPreview
            }, cancellationToken);
        }

        if (_gate!.Mode != AgentMode.Auto) return null;

        if (verdict.Failed)
        {
            string riskCheck = LoggingAIFunction.RiskCheckLabel(verdict);
            string reason = string.IsNullOrEmpty(verdict.Reason) ? riskCheck : verdict.Reason;
            return ToolText.Error("safety review failed for " + ToolName + " (" + riskCheck + "): " + reason);
        }
        if (verdict.NeedsConfirmation)
        {
            // 批次內含需確認的高風險操作：不套用整批核可，交給各步驟逐一判斷並把高風險項目排入玩家確認列。
            return null;
        }

        foreach ((Call call, _) in previewed) call.BatchVerdict = verdict;
        return null;
    }

    private static bool HasWarning(string text)
    {
        return text.Contains("Game errors logged", StringComparison.OrdinalIgnoreCase)
            || text.Contains("warning", StringComparison.OrdinalIgnoreCase);
    }

    private static void AppendOutcomes(StringBuilder sb, List<StepOutcome> outcomes, bool compact)
    {
        HashSet<int> brokenGroups = [.. outcomes.Where(o => o.Call.ForEachGroup > 0 && !o.Foldable).Select(o => o.Call.ForEachGroup)];
        int minFold = compact ? 2 : AutoFoldThreshold;
        int i = 0;
        while (i < outcomes.Count)
        {
            StepOutcome first = outcomes[i];
            bool groupBroken = first.Call.ForEachGroup > 0 && brokenGroups.Contains(first.Call.ForEachGroup);
            if (first.Foldable && !groupBroken && (compact || first.Call.ForEachGroup > 0))
            {
                int j = i + 1;
                while (j < outcomes.Count && CanFoldTogether(first, outcomes[j], compact, brokenGroups)) j++;
                int count = j - i;
                if (count >= minFold)
                {
                    sb.Append(first.Index).Append('-').Append(outcomes[j - 1].Index)
                      .Append(". ").Append(first.Call.Function.Name)
                      .Append(" x").Append(count).AppendLine(": all ok");
                    i = j;
                    continue;
                }
            }
            sb.Append(first.Index).Append(". ").Append(first.Call.Function.Name).Append('(')
              .Append(LoggingAIFunction.NeutralizeTrustedTags(Describe(first.Call.Arguments))).Append("): ")
              .Append(first.Text).AppendLine();
            i++;
        }
    }

    private static bool CanFoldTogether(StepOutcome first, StepOutcome next, bool compact, HashSet<int> brokenGroups)
    {
        if (!next.Foldable) return false;
        if (next.Call.ForEachGroup > 0 && brokenGroups.Contains(next.Call.ForEachGroup)) return false;
        if (!string.Equals(first.Call.Function.Name, next.Call.Function.Name, StringComparison.Ordinal)) return false;
        return compact || (first.Call.ForEachGroup > 0 && first.Call.ForEachGroup == next.Call.ForEachGroup);
    }

    private static async Task<string> InvokeAsync(Call call, CancellationToken cancellationToken)
    {
        try
        {
            var args = new AIFunctionArguments(call.Arguments, StringComparer.Ordinal);
            object? result = call.BatchVerdict != null && call.Function is LoggingAIFunction logging
                ? await logging.InvokeWithBatchApprovalAsync(args, call.BatchVerdict, cancellationToken)
                : await call.Function.InvokeAsync(args, cancellationToken);
            return result?.ToString() ?? string.Empty;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 參數綁定錯誤等例外只算這一步失敗，與模型直接呼叫時收到的訊息一致。
            return ToolText.Error(ex.GetType().Name + ": " + ex.Message);
        }
    }

    private bool TryParse(string steps, out List<Call> calls, [NotNullWhen(false)] out string? error)
    {
        calls = [];
        error = null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(string.IsNullOrWhiteSpace(steps) ? "[]" : steps);
        }
        catch (JsonException ex)
        {
            error = "steps is not valid JSON: " + ex.Message;
            return false;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
            {
                error = "steps must be a non-empty JSON array of {\"tool\": name, \"args\": {...}} objects.";
                return false;
            }

            Dictionary<string, AIFunction> tools = _availableTools()
                .OfType<AIFunction>()
                .GroupBy(t => t.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            int index = 0;
            foreach (JsonElement step in document.RootElement.EnumerateArray())
            {
                index++;
                if (!TryExpandStep(step, index, tools, calls, out error)) return false;
                if (calls.Count > MaxCalls)
                {
                    error = $"the script expands to more than {MaxCalls} calls. Split it and check results between parts.";
                    return false;
                }
            }
        }
        return true;
    }

    private static bool TryExpandStep(JsonElement step, int index, Dictionary<string, AIFunction> tools, List<Call> calls, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (step.ValueKind != JsonValueKind.Object
            || !step.TryGetProperty("tool", out JsonElement toolElement)
            || toolElement.ValueKind != JsonValueKind.String)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"step {index} needs a \"tool\" name.");
            return false;
        }

        string? name = toolElement.GetString();
        if (string.Equals(name, ToolName, StringComparison.Ordinal))
        {
            error = string.Create(CultureInfo.InvariantCulture, $"step {index}: {ToolName} cannot call itself.");
            return false;
        }
        if (!tools.TryGetValue(name ?? string.Empty, out AIFunction? function))
        {
            error = string.Create(CultureInfo.InvariantCulture, $"step {index}: tool \"{name}\" is not available. Use the exact name of a tool you can call.");
            return false;
        }

        // 與 AIFunctionArguments 使用相同的比較子，呼叫時直接沿用這個字典，不必再複製一份。
        Dictionary<string, object?> baseArgs = new(StringComparer.Ordinal);
        if (step.TryGetProperty("args", out JsonElement args))
        {
            if (args.ValueKind != JsonValueKind.Object)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"step {index}: \"args\" must be an object.");
                return false;
            }
            Merge(baseArgs, args);
        }

        if (!step.TryGetProperty("for_each", out JsonElement forEach))
        {
            if (!TryValidateCall(function, baseArgs, index, out error)) return false;
            calls.Add(new Call { Function = function, Arguments = baseArgs });
            return true;
        }
        return TryExpandForEach(forEach, function, baseArgs, index, calls, out error);
    }

    private static bool TryExpandForEach(
        JsonElement forEach, AIFunction function, Dictionary<string, object?> baseArgs,
        int index, List<Call> calls, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (forEach.ValueKind != JsonValueKind.Array || forEach.GetArrayLength() == 0)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"step {index}: \"for_each\" must be a non-empty array of objects.");
            return false;
        }
        foreach (JsonElement item in forEach.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = string.Create(CultureInfo.InvariantCulture, $"step {index}: every \"for_each\" item must be an object of arguments.");
                return false;
            }
            var merged = new Dictionary<string, object?>(baseArgs, StringComparer.Ordinal);
            Merge(merged, item);
            if (!TryValidateCall(function, merged, index, out error)) return false;
            calls.Add(new Call { Function = function, Arguments = merged, ForEachGroup = index });
            if (calls.Count > MaxCalls) return true;
        }
        return true;
    }

    private static bool TryValidateCall(AIFunction function, Dictionary<string, object?> arguments, int stepIndex, [NotNullWhen(false)] out string? error)
    {
        if (LoggingAIFunction.ValidateArguments(function, arguments) is { } validationError)
        {
            string detail = validationError.StartsWith(ToolText.ErrorPrefix, StringComparison.Ordinal)
                ? validationError[ToolText.ErrorPrefix.Length..]
                : validationError;
            error = string.Create(CultureInfo.InvariantCulture, $"step {stepIndex}: {detail}");
            return false;
        }
        // MEAI 會默默略過 schema 沒有的參數；拼錯的選填參數必須說出來。
        if (UnknownArguments(function, arguments) is { Count: > 0 } unknown)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"step {stepIndex}: unknown argument(s): {string.Join(", ", unknown)}. {function.Name} accepts: {AcceptedArguments(function)}.");
            return false;
        }
        error = null;
        return true;
    }

    private static string AcceptedArguments(AIFunction function) =>
        function.JsonSchema.TryGetProperty("properties", out JsonElement properties)
            ? string.Join(", ", properties.EnumerateObject().Select(p => p.Name))
            : "no arguments";

    private static List<string> UnknownArguments(AIFunction function, Dictionary<string, object?> arguments)
    {
        bool hasProperties = function.JsonSchema.TryGetProperty("properties", out JsonElement properties);
        return [.. arguments.Keys.Where(name => !hasProperties || !properties.TryGetProperty(name, out _))];
    }

    /// <summary>引數保留 JsonElement（與模型直接呼叫時相同），交給 AIFunctionFactory 依參數型別轉換。</summary>
    private static void Merge(Dictionary<string, object?> target, JsonElement source)
    {
        foreach (JsonProperty property in source.EnumerateObject())
        {
            target[property.Name] = property.Value.Clone();
        }
    }

    private static string Describe(Dictionary<string, object?> arguments)
    {
        string text = string.Join(", ", arguments.Select(a => a.Key + "=" + (a.Value is JsonElement e && e.ValueKind == JsonValueKind.String ? e.GetString() : a.Value?.ToString())));
        return ToolText.TruncateField(text, MaxArgsShown);
    }
}
