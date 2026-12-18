using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RimAgent.Agent;
using RimLLM;
using RimWorld;
using Verse;

namespace RimAgent.UI;

public partial class Window_Agent
{
    /// <summary>舊 CTS 若還有未完成的工作握著，就先收進 _retiredCts（停止時一併取消）而不 Dispose；工作已結束才安全釋放。</summary>
    private CancellationTokenSource BeginRunCts()
    {
        CancellationTokenSource? old = _cts;
        if (old != null)
        {
            if (_observedTask == null || _observedTask.IsCompleted) old.Dispose();
            else _retiredCts.Add((old, _observedTask));
        }
        DisposeFinishedRetiredCts();
        _cts = new CancellationTokenSource();
        return _cts;
    }

    private void CancelRunCts()
    {
        _cts?.Cancel();
        foreach ((CancellationTokenSource cts, Task _) in _retiredCts) cts.Cancel();
        DisposeFinishedRetiredCts();
    }

    private void DisposeFinishedRetiredCts()
    {
        _retiredCts.RemoveAll(r =>
        {
            if (!r.Work.IsCompleted) return false;
            r.Cts.Dispose();
            return true;
        });
    }

    private void Observe(ColonyAgentSession session, Task task)
    {
        _observedSession = session;
        _observedTask = task;
    }

    private void DrainObservedTask()
    {
        Task? task = _observedTask;
        if (task == null || !task.IsCompleted) return;
        _observedTask = null;
        ColonyAgentSession? session = _observedSession;
        _observedSession = null;
        if (task.IsFaulted && session != null)
        {
            // 只有「同幀被自主任務搶先」的忙碌衝突才提示忙碌；其他失敗留下紀錄並顯示一般錯誤。
            Exception? error = task.Exception?.GetBaseException();
            if (error is AgentBusyException)
            {
                Notice(session, "RimAgent.Slash.Busy".Translate());
            }
            else
            {
                Log.Warning("RimAgent request failed: " + error);
                Notice(session, "RimAgent.Error.Unknown".Translate(error?.Message ?? string.Empty));
            }
        }
    }

    private void Send(ColonyAgentSession session)
    {
        string text = _input.Trim();
        if (text.Length == 0 && _pastedImages.Count == 0) return;
        bool isSlash = text.StartsWith('/');
        // 執行中插話；確認、壓縮等非指令的忙碌不收，輸入框內容留著等忙完再送。
        // 剛好在這瞬間跑完的照一般指令送出。
        bool interjected = text.Length > 0 && !isSlash && TryInterject(session, text);
        if (!interjected && !isSlash && !ProbeAndValidateImages(session)) return;
        _input = string.Empty;
        if (text.Length > 0) RememberInput(text);
        _historyIndex = -1;
        _scrollToBottom = true;
        if (interjected) return;

        List<byte[]> images = TakePastedImages();
        if (isSlash && SlashCommands.TryParse(text, out SlashCommand? command, out string args))
        {
            if (command != null) RunSlash(session, command, args);
            else Notice(session, "RimAgent.Slash.Unknown".Translate(text));
            return;
        }
        Observe(session, session.SendAsync(text, images: images, interactiveConfirmation: true, cancellationToken: BeginRunCts().Token));
    }

    private void SendQuickPrompt(ColonyAgentSession session, string rawText)
    {
        string text = rawText.Trim();
        if (text.Length == 0) return;
        bool interjected = TryInterject(session, text);
        if (!interjected)
        {
            ProbeCapabilities();
            if (_capabilityWarning != null) return;
        }
        RememberInput(text);
        _scrollToBottom = true;
        if (interjected) return;
        Observe(session, session.SendAsync(text, images: null, interactiveConfirmation: true, cancellationToken: BeginRunCts().Token));
    }

    private static bool TryInterject(ColonyAgentSession session, string text)
    {
        if (!session.IsBusy) return false;
        bool interjected = session.Interject(text);
        if (!interjected && session.IsBusy)
        {
            Notice(session, "RimAgent.Slash.Busy".Translate());
            return true;
        }
        return interjected;
    }

    private bool ProbeAndValidateImages(ColonyAgentSession session)
    {
        ProbeCapabilities();
        if (_capabilityWarning != null) return false;
        // 貼圖後換成不支援圖片的模型：圖片送出時會被丟掉，先擋下並保留輸入與圖片，讓玩家移除圖片或換回模型。
        if (_pastedImages.Count > 0 && !session.ImageInputEnabled)
        {
            Notice(session, "RimAgent.ImagesUnsupported".Translate());
            return false;
        }
        return true;
    }

    private void ProbeCapabilities()
    {
        _nextCapabilityProbe = DateTime.UtcNow.AddSeconds(2);
        // 框架換掉模型後，清掉 RimAgent 殘留的舊指定，免得繼續打不存在的模型。
        RimAgentSettings? settings = RimAgentMod.Settings;
        try
        {
            if (settings != null && settings.ClearMissingModels(ModelSlots.ConfiguredModels())) TryWriteSettings(settings);
            _capabilityWarning = CheckFunctionCalling() ? null : "RimAgent.NoFunctionCalling".Translate().ToString();
        }
        catch (RimLLMException ex)
        {
            _capabilityWarning = "RimAgent.NoProvider".Translate(ex.Message);
        }
        catch (InvalidOperationException)
        {
            _capabilityWarning = "RimAgent.FrameworkNotInitialized".Translate();
        }
        catch (Exception ex) when (ex is MissingMethodException || ex is TypeLoadException)
        {
            _capabilityWarning = "RimAgent.FrameworkTooOld".Translate();
        }
        catch (Exception ex)
        {
            // 其他未預期的例外：不冒到 UI 繪製迴圈，也不誤報成「沒有供應商」；記一次警告留下原因（每兩秒重探，不洗版）。
            Log.WarningOnce("RimAgent: capability probe failed: " + ex, StringComparer.Ordinal.GetHashCode("RimAgent.ProbeCapabilities"));
            _capabilityWarning = "RimAgent.Error.Unknown".Translate(ex.Message);
        }
    }

    private static void TryWriteSettings(RimAgentSettings settings)
    {
        try
        {
            settings.Write();
        }
        catch (Exception ex)
        {
            Log.WarningOnce("RimAgent: could not save settings: " + ex.Message, StringComparer.Ordinal.GetHashCode("RimAgent.SettingsWrite"));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CheckFunctionCalling()
    {
        // StrictModel 自框架 2026.11.24.2 起才有：先碰一次，太舊時由 ProbeCapabilities 顯示提示。
        _ = new RimLLMChatOptions { StrictModel = true };
        string? model = RimAgentMod.Settings?.agentModel;
        return RimLLMProvider.GetEffectiveCapabilities(string.IsNullOrWhiteSpace(model) ? null : model.Trim()).SupportsFunctionCalling;
    }
}
