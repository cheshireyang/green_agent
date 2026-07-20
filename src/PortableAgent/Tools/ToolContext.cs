using PortableAgent.Core;
using PortableAgent.Evolution;
using PortableAgent.Learning;
using PortableAgent.Mcp;
using PortableAgent.Memory;

namespace PortableAgent.Tools;

public sealed class ToolContext
{
    public required AgentPaths Paths { get; init; }
    public required AgentConfig Config { get; init; }
    public required McpManager Mcp { get; init; }
    public MemoryOrchestrator? Memory { get; init; }
    public EvolutionStore? Evolution { get; init; }
    public LearningStore? Learning { get; init; }
    public required Func<string, string?, string> AskUser { get; init; }
    public required Func<string, IReadOnlyList<string>, string?, string> Clarify { get; init; }
    public required Func<string, string?, bool, bool> Confirm { get; init; }
    public Action<string>? LogInfo { get; init; }
}
