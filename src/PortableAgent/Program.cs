using System.Text.Json;
using PortableAgent;
using PortableAgent.Core;
using PortableAgent.Ui;
// JsonDocument used by mcp-smoke

ConsoleEncodingHelper.Apply();

if (args.Any(a => a is "-h" or "--help" or "/?"))
{
    PrintHelp();
    return 0;
}

if (args.Any(a => a is "version" or "--version" or "-v"))
{
    Console.WriteLine("PortableAgent PRO 1.0.0");
    return 0;
}

var rootArg = GetArg(args, "--root") ?? GetArg(args, "-r");
var paths = AgentPaths.Discover(rootArg);
paths.EnsureLayout();

if (args.Any(a => a is "configure" or "--configure"))
{
    return RunConfigure(paths);
}

if (args.Any(a => a is "doctor" or "--doctor" or "health"))
{
    return RunDoctor(paths);
}

if (args.Any(a => a is "mcp-smoke" or "--mcp-smoke"))
{
    return await RunMcpSmokeAsync(paths).ConfigureAwait(false);
}

var config = AgentConfig.LoadOrCreate(paths);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var session = new AgentSession(paths, config);
await session.InitializeAsync(cts.Token).ConfigureAwait(false);

var prompt = GetArg(args, "--prompt") ?? GetArg(args, "-p");
if (!string.IsNullOrWhiteSpace(prompt))
{
    await session.RunTurnAsync(prompt, cts.Token).ConfigureAwait(false);
    return 0;
}

await session.RunReplAsync(cts.Token).ConfigureAwait(false);
return 0;

static void PrintHelp()
{
    Console.WriteLine("""
Portable Agent PRO

Usage:
  PortableAgent.exe                 start interactive chat
  PortableAgent.exe configure       configure API settings
  PortableAgent.exe doctor          health check
  PortableAgent.exe --root <path>   set agent root
  PortableAgent.exe -p "text"       one-shot prompt
  PortableAgent.exe --version

Environment:
  AGENT_FORCE_UTF8=1
  AGENT_FORCE_SYSTEM_CP=1
""");
}

static string? GetArg(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}

static int RunConfigure(AgentPaths paths)
{
    var config = AgentConfig.LoadOrCreate(paths);
    Console.WriteLine("Configure Portable Agent PRO API");
    Console.WriteLine("1. OpenAI-compatible cloud API");
    Console.WriteLine("2. Local Ollama-compatible API");
    Console.Write("Choice [1]: ");
    var choice = Console.ReadLine();
    if (choice == "2")
    {
        config.BaseUrl = "http://127.0.0.1:11434/v1";
        Console.Write($"Model [{config.Model}]: ");
        var model = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(model)) config.Model = model!;
        config.ApiKey = config.ApiKey is { Length: > 0 } ? config.ApiKey : "ollama";
    }
    else
    {
        Console.Write($"Base URL [{config.BaseUrl}]: ");
        var baseUrl = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(baseUrl)) config.BaseUrl = baseUrl!.TrimEnd('/');
        Console.Write($"Model [{config.Model}]: ");
        var model = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(model)) config.Model = model!;
        Console.Write("API Key (leave empty to keep): ");
        var key = Console.ReadLine();
        if (!string.IsNullOrWhiteSpace(key)) config.ApiKey = key!;
        Console.WriteLine("API key is stored in config\\settings.json on this drive.");
    }

    Console.Write($"Enable MCP? [{(config.McpEnabled ? "Y" : "N")}]: ");
    var mcp = Console.ReadLine();
    if (!string.IsNullOrWhiteSpace(mcp))
    {
        config.McpEnabled = mcp.StartsWith("y", StringComparison.OrdinalIgnoreCase) || mcp == "1";
    }

    AgentConfig.Save(paths, config);
    Console.WriteLine("Saved config\\settings.json");
    return 0;
}

static int RunDoctor(AgentPaths paths)
{
    var config = AgentConfig.LoadOrCreate(paths);
    void Check(string name, bool ok, string detail) =>
        Console.WriteLine($"[{(ok ? "OK" : "FAIL")}] {name}: {detail}");

    Console.WriteLine("Portable Agent PRO Health Check");
    Console.WriteLine("Root: " + paths.Root);
    Console.WriteLine();
    Check("layout", Directory.Exists(paths.ConfigDir) && Directory.Exists(paths.WorkspaceDir) && Directory.Exists(paths.McpDir),
        "config, workspace, mcp, skills, logs");
    Check("config", File.Exists(paths.SettingsPath), $"model={config.Model}, base_url={config.BaseUrl}");
    Check("api_key", !string.IsNullOrWhiteSpace(config.ApiKey) || config.BaseUrl.Contains("localhost") || config.BaseUrl.Contains("127.0.0.1"),
        string.IsNullOrWhiteSpace(config.ApiKey) ? "empty" : "configured");
    var skillCount = Directory.Exists(paths.SkillsDir)
        ? Directory.GetDirectories(paths.SkillsDir).Count(d => File.Exists(Path.Combine(d, "SKILL.md")))
        : 0;
    Check("skills", true, skillCount + " installed");
    Check("mcp_config", File.Exists(paths.McpConfigPath) || true, File.Exists(paths.McpConfigPath) ? "present" : "will create on first run");
    Check("encoding", true, $"input={Console.InputEncoding.WebName}, output={Console.OutputEncoding.WebName}");
    Console.WriteLine("encoding sample: 中文测试");
    return 0;
}

static async Task<int> RunMcpSmokeAsync(AgentPaths paths)
{
    var config = AgentConfig.LoadOrCreate(paths);
    config.McpEnabled = true;
    await using var mcp = new PortableAgent.Mcp.McpManager(paths, config);
    await mcp.LoadAndStartAsync(CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine(await mcp.ListServersSummaryAsync(CancellationToken.None).ConfigureAwait(false));
    Console.WriteLine(await mcp.ListToolsSummaryAsync(null, CancellationToken.None).ConfigureAwait(false));
    var tools = mcp.Tools;
    var echo = tools.FirstOrDefault(t => t.ToolName.Equals("echo", StringComparison.OrdinalIgnoreCase));
    if (echo is null)
    {
        Console.WriteLine("MCP smoke FAIL: echo tool not found (is McpEchoServer configured?)");
        return 1;
    }

    using var doc = JsonDocument.Parse("{\"text\":\"hello-mcp\"}");
    var result = await mcp.TryInvokeMcpToolAsync(echo.QualifiedName, doc.RootElement, CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine("call result: " + result);
    if (result is null || !result.Contains("hello-mcp", StringComparison.Ordinal))
    {
        Console.WriteLine("MCP smoke FAIL");
        return 1;
    }

    Console.WriteLine("MCP smoke OK");
    return 0;
}
