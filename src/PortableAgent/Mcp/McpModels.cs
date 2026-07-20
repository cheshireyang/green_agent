using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortableAgent.Mcp;

public sealed class McpRootConfig
{
    [JsonPropertyName("servers")]
    public Dictionary<string, McpServerConfig> Servers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class McpServerConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("transport")]
    public string Transport { get; set; } = "stdio";

    [JsonPropertyName("command")]
    public string Command { get; set; } = "";

    [JsonPropertyName("args")]
    public List<string> Args { get; set; } = new();

    [JsonPropertyName("env")]
    public Dictionary<string, string> Env { get; set; } = new();

    [JsonPropertyName("cwd")]
    public string? Cwd { get; set; }

    [JsonPropertyName("source")]
    public McpSourceInfo? Source { get; set; }
}

public sealed class McpSourceInfo
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "manual";

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("package")]
    public string? Package { get; set; }

    [JsonPropertyName("ref")]
    public string? Ref { get; set; }

    [JsonPropertyName("installed_path")]
    public string? InstalledPath { get; set; }

    [JsonPropertyName("installed_at")]
    public string? InstalledAt { get; set; }
}

public sealed class McpToolInfo
{
    public required string ServerName { get; init; }
    public required string ToolName { get; init; }
    public required string QualifiedName { get; init; }
    public string? Description { get; init; }
    public JsonElement? InputSchema { get; init; }
}

public static class McpNaming
{
    public static string Qualify(string server, string tool)
    {
        var s = Sanitize(server);
        var t = Sanitize(tool);
        return $"mcp__{s}__{t}";
    }

    public static bool TryParse(string qualified, out string server, out string tool)
    {
        server = "";
        tool = "";
        if (!qualified.StartsWith("mcp__", StringComparison.Ordinal)) return false;
        var rest = qualified["mcp__".Length..];
        var idx = rest.IndexOf("__", StringComparison.Ordinal);
        if (idx <= 0) return false;
        server = rest[..idx];
        tool = rest[(idx + 2)..];
        return server.Length > 0 && tool.Length > 0;
    }

    public static string Sanitize(string value)
    {
        var chars = value.Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrWhiteSpace(s) ? "x" : s;
    }
}
