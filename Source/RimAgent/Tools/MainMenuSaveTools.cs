using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using RimAgent.Agent;
using RimAgent.Game;

namespace RimAgent.Tools;

/// <summary>
/// 主選單沒有殖民地可回溯：<see cref="SaveTools"/> 的同名工具綁在殖民地代號與重來次數上，
/// 這裡只登錄給主選單會話，列出全部存檔並直接開檔。
/// </summary>
public sealed class MainMenuSaveTools
{
    private const int MaxListed = 30;

    private readonly IGameWorld _world;
    private readonly ConfirmationGate? _gate;

    public MainMenuSaveTools(IGameWorld world, ConfirmationGate? gate = null)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _gate = gate;
    }

    [AgentTool("list_saves", ToolCategory.Save, ToolRisk.Query, RequiresMap = false)]
    [Description("Lists the player's save files, most recently written first, with the local time each was last written. load_save opens one.")]
    public string ListSaves([Description("Optional: only saves whose name contains this text, to find older ones.")] string filter = "")
    {
        string text = (filter ?? string.Empty).Trim();
        List<SaveSlotInfo> saves = [.. _world.GetAllSaveFiles()
            .Where(s => text.Length == 0 || s.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.WrittenUtcTicks)];
        if (saves.Count == 0) return text.Length == 0 ? "No save files." : $"No save names contain '{text}'.";
        var sb = new StringBuilder("Saves (newest first):");
        foreach (SaveSlotInfo save in saves.Take(MaxListed))
        {
            string written = new DateTime(save.WrittenUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            sb.Append("\n- ").Append(save.Name).Append(": ").Append(written);
        }
        if (saves.Count > MaxListed) sb.Append(CultureInfo.InvariantCulture, $"\n(+{saves.Count - MaxListed} older; pass filter to find one by name)");
        return sb.ToString();
    }

    [AgentTool("load_save", ToolCategory.Save, ToolRisk.Confirm, RequiresMap = false)]
    [Description("Loads a save from list_saves and starts playing it. If that save has no RimAgent conversation yet, this conversation continues into the game; otherwise the save keeps its own conversation.")]
    public string LoadSave([Description("Save name from list_saves.")] string save)
    {
        string name = (save ?? string.Empty).Trim();
        SaveSlotInfo? target = _world.GetAllSaveFiles().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (target == null) return ToolText.Error($"no save named '{save}'. Call list_saves for the names.");

        string? blocked = ToolText.Blocked(_gate, $"would load {target.Name}.");
        if (blocked != null) return blocked;

        CommandResult result = _world.LoadGame(target.Name);
        return result.Success ? $"Loading {target.Name}." : ToolText.Error(result.Message);
    }
}
