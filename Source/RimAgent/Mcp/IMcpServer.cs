using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RimAgent.Mcp;

public sealed class McpServerTool
{
    public McpServerTool(string name, string description, string? inputSchema = null)
    {
        Name = name ?? string.Empty;
        Description = description ?? string.Empty;
        InputSchema = inputSchema ?? string.Empty;
    }

    public string Name { get; }
    public string Description { get; }
    public string InputSchema { get; }
}

public sealed record McpServerListing(string Name, string State, IReadOnlyList<McpServerTool> Tools, string? Error)
{
    public const string Disabled = "disabled";
    public const string Running = "running";
    public const string Idle = "idle";
    public const string Failed = "failed";
}

public interface IMcpServer : IDisposable
{
    string Name { get; }
    Task<IList<McpServerTool>> ListToolsAsync(CancellationToken cancellationToken);
    /// <summary>呼叫工具並回傳純文字結果；失敗丟例外（由呼叫端轉成錯誤訊息）。</summary>
    Task<string> CallAsync(string tool, string argsJson, CancellationToken cancellationToken);
}
