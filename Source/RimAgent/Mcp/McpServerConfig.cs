using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace RimAgent.Mcp;

public sealed class McpServerEntry
{
    public string Name { get; set; } = string.Empty;
    public string Command { get; set; } = string.Empty;
    public List<string> Args { get; set; } = [];
    public Dictionary<string, string?> Env { get; set; } = new(StringComparer.Ordinal);
    public bool Enabled { get; set; } = true;
    public int TimeoutSeconds { get; set; } = McpServerConfig.DefaultTimeoutSeconds;
}

/// <summary>
/// 讀 AgentPack/MCP/servers.json，格式同 Claude 的 <c>mcpServers</c>（以名稱為 key，欄位 command／args／env），
/// 另接受選用的 <c>disabled</c> 與 <c>timeoutSeconds</c>。缺檔、壞檔一律回報原因而不丟例外，
/// 缺命令的條目（含只有 url 的遠端伺服器）直接跳過。
/// </summary>
public static class McpServerConfig
{
    public const int DefaultTimeoutSeconds = 30;
    public const int MaxTimeoutSeconds = 300;

    internal static int ClampTimeoutSeconds(int seconds)
    {
        return seconds > 0 ? Math.Min(seconds, MaxTimeoutSeconds) : DefaultTimeoutSeconds;
    }

    private static readonly JsonSerializerOptions DtoOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    #pragma warning disable S1144, S3459 // 由 System.Text.Json 反序列化賦值
    private sealed class ServerDto
    {
        public string? Command { get; set; }
        public List<JsonElement>? Args { get; set; }
        public Dictionary<string, JsonElement>? Env { get; set; }
        public bool Disabled { get; set; }
        public int TimeoutSeconds { get; set; }
    }
    #pragma warning restore S1144, S3459

    public static bool TryLoad(string? path, out List<McpServerEntry> servers, out string error)
    {
        servers = [];
        error = string.Empty;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            error = "no MCP servers configured (missing servers.json)";
            return false;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path) ?? string.Empty);
            JsonElement root = doc.RootElement;
            JsonElement map;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("mcpServers", out map)
                || map.ValueKind != JsonValueKind.Object)
            {
                error = "servers.json has no \"mcpServers\" object";
                return false;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in map.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object) continue;
                McpServerEntry? entry = ParseServerEntry(property.Name, property.Value);
                if (entry != null && seen.Add(entry.Name)) servers.Add(entry);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
        {
            error = "cannot read servers.json: " + ex.Message;
            return false;
        }
        return true;
    }

    /// <summary>單條反序列化失敗（型別不合等）視同壞條目跳過，不連累整檔。</summary>
    private static McpServerEntry? ParseServerEntry(string rawName, JsonElement element)
    {
        ServerDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ServerDto>(element.GetRawText(), DtoOptions);
        }
        catch (JsonException)
        {
            return null;
        }
        if (dto == null) return null;
        string name = rawName.Trim();
        string command = (dto.Command ?? string.Empty).Trim();
        if (name.Length == 0 || command.Length == 0) return null;

        var entry = new McpServerEntry { Name = name, Command = command, Enabled = !dto.Disabled };
        PopulateArgsAndEnv(entry, dto);
        entry.TimeoutSeconds = ClampTimeoutSeconds(dto.TimeoutSeconds);
        return entry;
    }

    private static void PopulateArgsAndEnv(McpServerEntry entry, ServerDto dto)
    {
        foreach (JsonElement arg in (dto.Args ?? []).Where(static a => a.ValueKind == JsonValueKind.String))
        {
            entry.Args.Add(arg.GetString() ?? string.Empty);
        }
        if (dto.Env == null) return;
        foreach (KeyValuePair<string, JsonElement> variable in dto.Env.Where(static v => v.Value.ValueKind == JsonValueKind.String))
        {
            entry.Env[variable.Key] = variable.Value.GetString();
        }
    }
}
