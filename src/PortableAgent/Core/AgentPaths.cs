namespace PortableAgent.Core;

public sealed class AgentPaths
{
    public string Root { get; }
    public string ConfigDir => Path.Combine(Root, "config");
    public string SettingsPath => Path.Combine(ConfigDir, "settings.json");
    public string McpConfigPath => Path.Combine(ConfigDir, "mcp.json");
    public string SkillsDir => Path.Combine(Root, "skills");
    public string WorkspaceDir => Path.Combine(Root, "workspace");
    public string LogsDir => Path.Combine(Root, "logs");
    public string McpDir => Path.Combine(Root, "mcp");
    public string EventsLogPath => Path.Combine(LogsDir, "events.jsonl");
    public string EvolutionDir => Path.Combine(Root, "evolution");
    public string CustomToolsDir => Path.Combine(EvolutionDir, "tools");
    public string EvolutionOutcomesPath => Path.Combine(EvolutionDir, "outcomes.jsonl");
    public string LearningDir => Path.Combine(Root, "learning");
    public string CapabilitiesDir => Path.Combine(LearningDir, "capabilities");

    public AgentPaths(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public static AgentPaths Discover(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return new AgentPaths(explicitRoot);
        }

        // Prefer the directory containing the executable (release layout).
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = baseDir;

        // When running from bin/Debug/net8.0/win-x64, walk up to find config/.
        for (var i = 0; i < 8; i++)
        {
            if (Directory.Exists(Path.Combine(candidate, "config")) ||
                File.Exists(Path.Combine(candidate, "config", "settings.json")) ||
                Directory.Exists(Path.Combine(candidate, "workspace")))
            {
                return new AgentPaths(candidate);
            }

            var parent = Directory.GetParent(candidate);
            if (parent is null) break;
            candidate = parent.FullName;
        }

        return new AgentPaths(baseDir);
    }

    public void EnsureLayout()
    {
        foreach (var dir in new[]
                 {
                     ConfigDir, SkillsDir, WorkspaceDir, LogsDir, McpDir,
                     Path.Combine(Root, "memory"),
                     Path.Combine(Root, "memory", "episodes"),
                     Path.Combine(Root, "logs", "tool-evidence"),
                     EvolutionDir, CustomToolsDir, LearningDir, CapabilitiesDir
                 })
        {
            Directory.CreateDirectory(dir);
        }
    }

    public string Resolve(string? path, string defaultRelative = "workspace")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            path = defaultRelative;
        }

        path = ExpandVars(path);
        if (Path.IsPathRooted(path))
        {
            return Path.GetFullPath(path);
        }

        return Path.GetFullPath(Path.Combine(Root, path));
    }

    public string ExpandVars(string value)
    {
        return value
            .Replace("${AGENT_ROOT}", Root, StringComparison.OrdinalIgnoreCase)
            .Replace("${MCP_DIR}", McpDir, StringComparison.OrdinalIgnoreCase)
            .Replace("${WORKSPACE}", WorkspaceDir, StringComparison.OrdinalIgnoreCase)
            .Replace("${ROOT}", Root, StringComparison.OrdinalIgnoreCase);
    }
}
