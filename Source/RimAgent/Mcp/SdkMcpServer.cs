using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RimAgent.Tools;

namespace RimAgent.Mcp;

/// <summary>連線是延遲的（第一次 list／call 才建），逾時與取消直接傳給 SDK。</summary>
public sealed class SdkMcpServer : IMcpServer
{
    private const int MaxOutputChars = 64 * 1024;
    private const int MaxSchemaChars = 500;
    private readonly McpServerEntry _entry;
    private readonly int _timeoutMs;
    private readonly Lock _gate = new();
    private McpClient? _client;
    private bool _disposed;

    public SdkMcpServer(McpServerEntry entry)
    {
        _entry = entry ?? throw new ArgumentNullException(nameof(entry));
        _timeoutMs = McpServerConfig.ClampTimeoutSeconds(_entry.TimeoutSeconds) * 1000;
    }

    public string Name => _entry.Name;

    public async Task<IList<McpServerTool>> ListToolsAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = LinkedTimeout(cancellationToken);
        try
        {
            McpClient client = await EnsureConnectedAsync(timeout.Token).ConfigureAwait(false);
            IList<McpClientTool> tools = await client.ListToolsAsync(cancellationToken: timeout.Token).ConfigureAwait(false);
            var result = new List<McpServerTool>(tools.Count);
            foreach (McpClientTool tool in tools)
            {
                result.Add(new McpServerTool(tool.Name, tool.Description, FormatSchema(tool.JsonSchema)));
            }
            return result;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("MCP server \"" + Name + "\" timed out.", ex);
        }
    }

    public async Task<string> CallAsync(string tool, string argsJson, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tool))
        {
            return ToolText.Error("MCP tool name is empty.");
        }

        Dictionary<string, object?> args;
        try
        {
            args = ParseArgs(argsJson);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // 參數 JSON 解析失敗是模型呼叫失誤，子程序本身健康，直接回報錯誤而不中斷連線。
            return ToolText.Error("invalid arguments JSON for MCP tool \"" + tool + "\": " + ex.Message);
        }

        using CancellationTokenSource timeout = LinkedTimeout(cancellationToken);
        try
        {
            McpClient client = await EnsureConnectedAsync(timeout.Token).ConfigureAwait(false);
            CallToolResult result = await client.CallToolAsync(tool, args, cancellationToken: timeout.Token).ConfigureAwait(false);
            return FormatResult(tool, result);
        }
        catch (McpProtocolException ex)
        {
            // MCP JSON-RPC 協議錯誤（例如未知工具或參數不符 schema）代表伺服器正常回覆，不應殺掉健康子程序。
            return ToolText.Error("MCP tool error (untrusted external content): " + ex.Message);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("MCP server \"" + Name + "\" timed out.", ex);
        }
    }

    /// <summary>單次呼叫逾時（timeoutSeconds 管的就是這裡）；外部取消原樣穿透。</summary>
    private CancellationTokenSource LinkedTimeout(CancellationToken cancellationToken)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeoutMs);
        return timeout;
    }

    public void Dispose()
    {
        McpClient? client;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            client = _client;
            _client = null;
        }
        DisposeClientInBackground(client);
    }

    private static void DisposeClientInBackground(McpClient? client)
    {
        if (client == null) return;
        // 遊戲主線程不等待：SDK 的 dispose 會關行程，OS 回收兜底。
        _ = Task.Run(async () =>
        {
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 關閉時的例外不影響遊戲，只求行程被收掉。
            }
        });
    }

    private async Task<McpClient> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, Name);
            if (_client != null) return _client;
        }
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = _entry.Name,
            Command = _entry.Command,
            Arguments = _entry.Args,
            EnvironmentVariables = _entry.Env
        });
        var options = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "RimAgent", Version = "1.0" },
            InitializationTimeout = TimeSpan.FromMilliseconds(_timeoutMs)
        };
        // transport 的生命週期交給建好的 client；建連失敗時沒有可清的東西，直接往上丟。
        McpClient client = await McpClient.CreateAsync(transport, options, cancellationToken: cancellationToken).ConfigureAwait(false);
        McpClient? toDispose = null;
        bool disposed;
        lock (_gate)
        {
            disposed = _disposed;
            if (disposed)
            {
                toDispose = client;
            }
            else if (_client != null)
            {
                toDispose = client;
                client = _client;
            }
            else
            {
                _client = client;
            }
        }
        DisposeClientInBackground(toDispose);
        ObjectDisposedException.ThrowIf(disposed, Name);
        return client;
    }

    internal static Dictionary<string, object?> ParseArgs(string? argsJson)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(argsJson)) return args;
        using (JsonDocument doc = JsonDocument.Parse(argsJson))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("arguments must be a JSON object.");
            }
            foreach (JsonProperty property in doc.RootElement.EnumerateObject())
            {
                args[property.Name] = property.Value.Clone();
            }
        }
        return args;
    }

    internal static string FormatResult(string tool, CallToolResult? result)
    {
        if (result == null) return ToolText.Error("MCP tool " + tool + " returned nothing.");
        var sb = new StringBuilder();
        if (result.Content != null)
        {
            foreach (ContentBlock block in result.Content)
            {
                if (sb.Length >= MaxOutputChars) break;
                AppendContentBlock(sb, block);
            }
        }
        if (sb.Length > MaxOutputChars) sb.Length = MaxOutputChars;
        string output = sb.ToString().Trim();
        if (output.Length == 0) output = "(empty result)";
        if (result.IsError == true)
        {
            return ToolText.Error("MCP tool error (untrusted external content): " + output);
        }
        return output;
    }

    internal static string FormatSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object) return string.Empty;
        if (!schema.TryGetProperty("properties", out JsonElement props)
            || props.ValueKind != JsonValueKind.Object
            || !props.EnumerateObject().MoveNext())
        {
            return string.Empty;
        }
        string raw = schema.GetRawText();
        if (raw.Length <= MaxSchemaChars) return raw;
        return raw[..(MaxSchemaChars - 3)] + "...";
    }

    private static void AppendContentBlock(StringBuilder sb, ContentBlock? block)
    {
        if (block is TextContentBlock text)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(text.Text);
        }
        else if (block != null)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append("[non-text content omitted: ").Append(block.Type).Append(']');
        }
    }
}
