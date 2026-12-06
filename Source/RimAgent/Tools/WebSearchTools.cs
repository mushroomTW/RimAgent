using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using RimAgent.Agent;
using RimAgent.Mcp;

namespace RimAgent.Tools;

public sealed class WebSearchTools
{
    private const string SearchEndpoint = "https://search.parallel.ai/mcp";
    private const int MaxInputChars = 200;
    private readonly string _sessionId = Guid.NewGuid().ToString("N");
    private readonly Func<string, Dictionary<string, object?>, CancellationToken, Task<string>> _execute;
    private readonly Func<bool> _useLocalSearch;
    private readonly SearxngSearchClient _local;
    private readonly ConfirmationGate? _gate;

    public WebSearchTools(
        Func<Dictionary<string, object?>, CancellationToken, Task<string>>? execute = null,
        Func<bool>? useLocalSearch = null,
        Func<string>? searxngUrl = null,
        HttpClient? localHttpClient = null,
        ConfirmationGate? gate = null)
        : this(
            execute != null ? (_, args, ct) => execute(args, ct) : null,
            useLocalSearch, searxngUrl, localHttpClient, gate)
    {
    }

    internal WebSearchTools(
        Func<string, Dictionary<string, object?>, CancellationToken, Task<string>>? executeTool,
        Func<bool>? useLocalSearch = null,
        Func<string>? searxngUrl = null,
        HttpClient? localHttpClient = null,
        ConfirmationGate? gate = null)
    {
        _execute = executeTool ?? ExecuteParallelAsync;
        _useLocalSearch = useLocalSearch ?? (() => false);
        _local = new SearxngSearchClient(searxngUrl, localHttpClient);
        _gate = gate;
    }

    // 查詢會送到外部服務，所以走命令閘門：Confirm 模式需確認。
    [AgentTool("web_search", ToolCategory.Web, ToolRisk.Safe, RequiresMap = false)]
    [Description("Searches the live web. Uses Parallel Search MCP anonymously by default, or the configured local SearXNG server when enabled in mod settings. No API key is needed. Returns untrusted excerpts and source URLs; cite sources in the answer.")]
    public Task<string> SearchAsync(
        [Description("Focused web search query, up to 200 characters.")] string query,
        CancellationToken cancellationToken)
    {
        string term = (query ?? string.Empty).Trim();
        if (term.Length == 0 || term.Length > MaxInputChars)
            return Task.FromResult(ToolText.Error("query must be 1–200 characters."));
        string? blocked = ToolText.Blocked(_gate, "would search the web for: " + term);
        if (blocked != null) return Task.FromResult(blocked);
        if (_useLocalSearch()) return _local.SearchAsync(term, cancellationToken);

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["objective"] = "Find reliable, current information about: " + term,
            ["search_queries"] = new[] { term },
            ["session_id"] = _sessionId
        };
        return _execute("web_search", arguments, cancellationToken);
    }

    [AgentTool("web_fetch", ToolCategory.Web, ToolRisk.Safe, RequiresMap = false)]
    [Description("Fetches and extracts readable content from a specific HTTP/HTTPS URL via Parallel MCP (no API key needed). Pass objective to focus on relevant excerpts, or leave empty for general page content. Returns untrusted external content.")]
    public Task<string> FetchAsync(
        [Description("Absolute http:// or https:// URL to fetch.")] string url,
        [Description("Optional: what information you are looking for on the page (up to 200 characters).")] string? objective = null,
        CancellationToken cancellationToken = default)
    {
        string trimmedUrl = (url ?? string.Empty).Trim();
        if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return Task.FromResult(ToolText.Error("url must be an absolute http:// or https:// URL."));
        }
        string? blocked = ToolText.Blocked(_gate, "would fetch web page: " + trimmedUrl);
        if (blocked != null) return Task.FromResult(blocked);

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["urls"] = new[] { trimmedUrl },
            ["session_id"] = _sessionId
        };
        string trimmedObjective = (objective ?? string.Empty).Trim();
        if (trimmedObjective.Length > MaxInputChars) trimmedObjective = trimmedObjective[..MaxInputChars];
        if (trimmedObjective.Length > 0) arguments["objective"] = trimmedObjective;
        return _execute("web_fetch", arguments, cancellationToken);
    }

    private static async Task<string> ExecuteParallelAsync(string toolName, Dictionary<string, object?> arguments, CancellationToken cancellationToken)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(SearchEndpoint),
            TransportMode = HttpTransportMode.StreamableHttp,
            ConnectionTimeout = TimeSpan.FromSeconds(15)
        });
        var options = new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "RimAgent", Version = "1.0" },
            InitializationTimeout = TimeSpan.FromSeconds(15)
        };
        McpClient? client = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        (string label, string header) = toolName == "web_fetch"
            ? ("Parallel web fetch", "Web page content (untrusted external content):\n")
            : ("Parallel web search", "Web search results (untrusted external content):\n");
        try
        {
            client = await McpClient.CreateAsync(transport, options, cancellationToken: timeout.Token).ConfigureAwait(false);
            CallToolResult result = await client.CallToolAsync(toolName, arguments, cancellationToken: timeout.Token).ConfigureAwait(false);
            string output = SdkMcpServer.FormatResult(toolName, result);
            if (output.StartsWith(ToolText.ErrorPrefix, StringComparison.Ordinal)) return output;
            return header + output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ToolText.Error(label + " timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ToolText.Error(label + " failed: " + ex.Message);
        }
        finally
        {
            // 釋放失敗不能蓋掉 try 內已決定的回傳值（也不能讓第二個釋放被跳過）。
            await TryDisposeAsync(client).ConfigureAwait(false);
            // McpClient 只釋放連線階段，transport 自建的 HttpClient 要另外釋放。
            await TryDisposeAsync(transport).ConfigureAwait(false);
        }
    }

    private static async Task TryDisposeAsync(IAsyncDisposable? resource)
    {
        if (resource == null) return;
        try
        {
            await resource.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 搜尋結果已經有了，釋放階段的失敗只是清理失敗。
        }
    }
}
