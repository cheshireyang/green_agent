using System.Text.Json;
using System.Text.Json.Nodes;
using PortableAgent.Core;
using PortableAgent.Llm;

namespace PortableAgent.Mcp;

public sealed class McpManager : IAsyncDisposable
{
    private readonly AgentPaths _paths;
    private readonly AgentConfig _config;
    private McpRootConfig _root = new();
    private readonly Dictionary<string, McpStdioClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private List<McpToolInfo> _tools = new();
    private readonly object _gate = new();

    public McpManager(AgentPaths paths, AgentConfig config)
    {
        _paths = paths;
        _config = config;
    }

    public IReadOnlyList<McpToolInfo> Tools
    {
        get { lock (_gate) return _tools.ToList(); }
    }

    public async Task LoadAndStartAsync(CancellationToken ct)
    {
        _paths.EnsureLayout();
        if (!File.Exists(_paths.McpConfigPath))
        {
            _root = new McpRootConfig();
            SaveConfig();
        }
        else
        {
            var json = await File.ReadAllTextAsync(_paths.McpConfigPath, ct).ConfigureAwait(false);
            _root = JsonSerializer.Deserialize<McpRootConfig>(json, JsonOptions.Default) ?? new McpRootConfig();
        }

        await ReloadAsync(ct).ConfigureAwait(false);
    }

    public async Task ReloadAsync(CancellationToken ct)
    {
        await DisposeClientsAsync().ConfigureAwait(false);
        var tools = new List<McpToolInfo>();

        if (!_config.McpEnabled)
        {
            lock (_gate) _tools = tools;
            return;
        }

        foreach (var (name, cfg) in _root.Servers)
        {
            if (!cfg.Enabled) continue;
            try
            {
                var client = await McpStdioClient.StartAsync(name, cfg, _paths, ct).ConfigureAwait(false);
                _clients[name] = client;
                var listed = await client.ListToolsAsync(ct).ConfigureAwait(false);
                tools.AddRange(listed);
            }
            catch (Exception ex)
            {
                tools.Add(new McpToolInfo
                {
                    ServerName = name,
                    ToolName = "__error__",
                    QualifiedName = McpNaming.Qualify(name, "error"),
                    Description = $"Failed to start: {ex.Message}"
                });
            }
        }

        lock (_gate) _tools = tools.Where(t => t.ToolName != "__error__").ToList();
        // Keep error markers only for list_servers summary via clients dict
        _startupErrors = tools.Where(t => t.ToolName == "__error__").ToList();
    }

    private List<McpToolInfo> _startupErrors = new();

    public List<ToolDefinition> ToOpenAiTools()
    {
        var list = new List<ToolDefinition>();
        foreach (var t in Tools)
        {
            object parameters = t.InputSchema.HasValue
                ? JsonSerializer.Deserialize<object>(t.InputSchema.Value.GetRawText()) ?? new { type = "object", properties = new { } }
                : new { type = "object", properties = new { } };

            list.Add(new ToolDefinition
            {
                Type = "function",
                Function = new ToolFunctionDefinition
                {
                    Name = t.QualifiedName,
                    Description = $"[MCP:{t.ServerName}] {t.Description ?? t.ToolName}",
                    Parameters = parameters
                }
            });
        }
        return list;
    }

    public async Task<string?> TryInvokeMcpToolAsync(string qualifiedName, JsonElement args, CancellationToken ct)
    {
        if (!McpNaming.TryParse(qualifiedName, out var server, out var tool))
        {
            return null;
        }

        if (!_clients.TryGetValue(server, out var client))
        {
            return $"MCP server not running: {server}";
        }

        JsonNode? node = args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? new JsonObject()
            : JsonNode.Parse(args.GetRawText());

        return await client.CallToolAsync(tool, node, _config.McpToolResultMaxChars, ct).ConfigureAwait(false);
    }

    public Task<string> ListServersSummaryAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var (name, cfg) in _root.Servers.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var running = _clients.ContainsKey(name) && _clients[name].IsRunning;
            var err = _startupErrors.FirstOrDefault(e => e.ServerName.Equals(name, StringComparison.OrdinalIgnoreCase));
            var status = !cfg.Enabled ? "disabled" : running ? "running" : err is not null ? "error" : "stopped";
            var src = cfg.Source?.Url ?? cfg.Source?.Package ?? cfg.Command;
            lines.Add($"- {name}: {status}; transport={cfg.Transport}; cmd={cfg.Command}; source={src}");
            if (err is not null) lines.Add($"  error: {err.Description}");
        }

        if (lines.Count == 0) return Task.FromResult("No MCP servers configured. Use /mcp install <github-url>.");
        return Task.FromResult(string.Join("\n", lines));
    }

    public Task<string> ListToolsSummaryAsync(string? serverFilter, CancellationToken ct)
    {
        var tools = Tools.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(serverFilter))
        {
            tools = tools.Where(t => t.ServerName.Equals(serverFilter, StringComparison.OrdinalIgnoreCase));
        }

        var arr = tools.ToList();
        if (arr.Count == 0) return Task.FromResult("No MCP tools available.");
        return Task.FromResult(string.Join("\n", arr.Select(t => $"- {t.QualifiedName}: {t.Description}")));
    }

    public async Task<string> InstallFromGithubAsync(string url, string? name, string? refName, CancellationToken ct)
    {
        if (!McpGithubInstaller.TryParse(url, out var repo))
        {
            return "Invalid GitHub URL or owner/repo.";
        }

        var serverName = string.IsNullOrWhiteSpace(name)
            ? McpNaming.Sanitize(repo.Repo)
            : McpNaming.Sanitize(name!);

        var (_, config, notes) = await McpGithubInstaller.InstallAsync(_paths, repo, serverName, refName, ct).ConfigureAwait(false);
        _root.Servers[serverName] = config;
        SaveConfig();
        await ReloadAsync(ct).ConfigureAwait(false);

        var toolSummary = await ListToolsSummaryAsync(serverName, ct).ConfigureAwait(false);
        return $"Installed MCP server '{serverName}' from {repo.Url}@{config.Source?.Ref}.\n" +
               $"Launch: {config.Command} {string.Join(" ", config.Args)}\n" +
               $"Notes: {notes}\n" +
               $"Tools:\n{toolSummary}";
    }

    public async Task<string> RemoveServerAsync(string name, bool deleteFiles, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Missing server name.";
        if (!_root.Servers.Remove(name))
        {
            // try sanitized
            var key = _root.Servers.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (key is null) return $"Server not found: {name}";
            name = key;
            _root.Servers.Remove(name);
        }

        SaveConfig();
        if (deleteFiles)
        {
            var dir = Path.Combine(_paths.McpDir, name);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        await ReloadAsync(ct).ConfigureAwait(false);
        return $"Removed MCP server: {name}";
    }

    public async Task<string> SetEnabledAsync(string name, bool enabled, CancellationToken ct)
    {
        var key = _root.Servers.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (key is null) return $"Server not found: {name}";
        _root.Servers[key].Enabled = enabled;
        SaveConfig();
        await ReloadAsync(ct).ConfigureAwait(false);
        return $"Server '{key}' enabled={enabled}";
    }

    private void SaveConfig()
    {
        Directory.CreateDirectory(_paths.ConfigDir);
        var json = JsonSerializer.Serialize(_root, JsonOptions.WriteIndented);
        AtomicFile.WriteAllText(_paths.McpConfigPath, json);
    }

    private async Task DisposeClientsAsync()
    {
        foreach (var c in _clients.Values)
        {
            try { await c.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }
        _clients.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeClientsAsync().ConfigureAwait(false);
    }
}
