using System.Text.Json;
using System.Text.Json.Serialization;
using PortableAgent.Memory;

namespace PortableAgent.Core;

public sealed class AgentConfig
{
    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    [JsonPropertyName("api_key")]
    public string ApiKey { get; set; } = "";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "gpt-4.1-mini";

    [JsonPropertyName("temperature")]
    public double Temperature { get; set; } = 0.2;

    [JsonPropertyName("request_timeout_seconds")]
    public int RequestTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Internal safety ceiling only (not a product feature). Prevents runaway tool loops / cost blowups.
    /// Not exposed as a user-facing setting.
    /// </summary>
    [JsonIgnore]
    public int InternalToolRoundSafetyLimit { get; set; } = 64;

    [JsonPropertyName("allow_write")]
    public bool AllowWrite { get; set; } = true;

    [JsonPropertyName("system_note")]
    public string SystemNote { get; set; } =
        "你是一个通用型便携智能体（PRO 闭源版），可从 U 盘免安装运行。用用户的语言回答，帮助完成信息、写作、学习、代码、文件和本地系统等任务。先理解目标并给出清晰、务实的结果；危险操作前必须说明风险并等待确认。支持 Skills 与 MCP。";

    [JsonPropertyName("mcp_enabled")]
    public bool McpEnabled { get; set; } = true;

    [JsonPropertyName("mcp_tool_result_max_chars")]
    public int McpToolResultMaxChars { get; set; } = 12000;

    [JsonPropertyName("mcp_install_confirm")]
    public bool McpInstallConfirm { get; set; } = true;

    /// <summary>Context memory compression + long-term notes.</summary>
    [JsonPropertyName("memory")]
    public MemorySettings Memory { get; set; } = new();

    public static AgentConfig LoadOrCreate(AgentPaths paths)
    {
        paths.EnsureLayout();
        if (!File.Exists(paths.SettingsPath))
        {
            var created = new AgentConfig();
            Save(paths, created);
            return created;
        }

        var json = File.ReadAllText(paths.SettingsPath);
        var loaded = JsonSerializer.Deserialize<AgentConfig>(json, JsonOptions.Default) ?? new AgentConfig();
        loaded.Memory ??= new MemorySettings();
        return loaded;
    }

    public static void Save(AgentPaths paths, AgentConfig config)
    {
        paths.EnsureLayout();
        var json = JsonSerializer.Serialize(config, JsonOptions.WriteIndented);
        AtomicFile.WriteAllText(paths.SettingsPath, json);
    }
}

public static class JsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static readonly JsonSerializerOptions WriteIndented = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
