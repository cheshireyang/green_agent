using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortableAgent.Core;
using PortableAgent.Evolution;
using PortableAgent.Learning;
using PortableAgent.Llm;
using PortableAgent.Skills;

namespace PortableAgent.Tools;

public static class BuiltinTools
{
    public static List<ToolDefinition> Definitions()
    {
        return new List<ToolDefinition>
        {
            Def("list_directory", "List directory contents. Relative paths start from agent root.", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "Directory path. Default: workspace." },
                    max_items = new { type = "integer", description = "Max items. Default 200." }
                }
            }),
            Def("read_text_file", "Read a text file.", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string" },
                    max_chars = new { type = "integer" }
                },
                required = new[] { "path" }
            }),
            Def("write_text_file", "Write a UTF-8 text file (no BOM).", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string" },
                    content = new { type = "string" }
                },
                required = new[] { "path", "content" }
            }),
            Def("find_files", "Search file/folder names recursively.", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string" },
                    pattern = new { type = "string" },
                    max_results = new { type = "integer" }
                }
            }),
            Def("search_text", "Search literal text inside files (case-insensitive).", new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string" },
                    query = new { type = "string" },
                    file_pattern = new { type = "string" },
                    max_results = new { type = "integer" }
                },
                required = new[] { "query" }
            }),
            Def("run_powershell", "Run a PowerShell command.", new
            {
                type = "object",
                properties = new
                {
                    command = new { type = "string" },
                    working_directory = new { type = "string" },
                    timeout_seconds = new { type = "integer" }
                },
                required = new[] { "command" }
            }),
            Def("get_system_info", "Get basic OS/PowerShell/drive/proxy info.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("web_search", "Search the public web via DuckDuckGo HTML results.", new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string" },
                    max_results = new { type = "integer" }
                },
                required = new[] { "query" }
            }),
            Def("fetch_url", "Fetch a URL and return extracted text.", new
            {
                type = "object",
                properties = new
                {
                    url = new { type = "string" },
                    max_chars = new { type = "integer" }
                },
                required = new[] { "url" }
            }),
            Def("install_skill", "Install a skill from folder, SKILL.md, zip, or URL.", new
            {
                type = "object",
                properties = new
                {
                    source = new { type = "string" },
                    name = new { type = "string" }
                },
                required = new[] { "source" }
            }),
            Def("ask_user", "Ask the user a short free-form question.", new
            {
                type = "object",
                properties = new
                {
                    question = new { type = "string" },
                    @default = new { type = "string" }
                },
                required = new[] { "question" }
            }),
            Def("clarify", "Ask the user to choose one option.", new
            {
                type = "object",
                properties = new
                {
                    question = new { type = "string" },
                    choices = new { type = "array", items = new { type = "string" } },
                    @default = new { type = "string" }
                },
                required = new[] { "question", "choices" }
            }),
            Def("confirm_action", "Ask the user to confirm a risky action.", new
            {
                type = "object",
                properties = new
                {
                    action = new { type = "string" },
                    reason = new { type = "string" },
                    @default = new { type = "boolean" }
                },
                required = new[] { "action" }
            }),
            Def("mcp_list_servers", "List configured MCP servers and their status.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("mcp_list_tools", "List tools exposed by MCP servers.", new
            {
                type = "object",
                properties = new
                {
                    server = new { type = "string", description = "Optional server name filter." }
                }
            }),
            Def("mcp_install_github", "Download and configure an MCP server from a GitHub repo URL or owner/repo.", new
            {
                type = "object",
                properties = new
                {
                    url = new { type = "string", description = "GitHub URL or owner/repo." },
                    name = new { type = "string", description = "Optional local server name." },
                    ref_name = new { type = "string", description = "Optional git ref/branch/tag." }
                },
                required = new[] { "url" }
            }),
            Def("mcp_remove_server", "Remove an MCP server from config and optionally delete its files.", new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string" },
                    delete_files = new { type = "boolean" }
                },
                required = new[] { "name" }
            }),
            Def("mcp_set_enabled", "Enable or disable an MCP server.", new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string" },
                    enabled = new { type = "boolean" }
                },
                required = new[] { "name", "enabled" }
            }),
            Def("memory_search", "Search structured long-term memory (facts + episodes + working memory).", new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string" },
                    top_k = new { type = "integer", description = "Default 8." }
                },
                required = new[] { "query" }
            }),
            Def("memory_write_fact", "Write/update a durable structured fact in long-term memory (no secrets).", new
            {
                type = "object",
                properties = new
                {
                    key = new { type = "string", description = "snake_case key" },
                    value = new { type = "string" },
                    tags = new { type = "string", description = "Optional comma-separated tags" },
                    confidence = new { type = "number", description = "0-1, default 0.85" }
                },
                required = new[] { "key", "value" }
            }),
            Def("memory_delete_fact", "Delete a structured fact by key.", new
            {
                type = "object",
                properties = new { key = new { type = "string" } },
                required = new[] { "key" }
            }),
            Def("memory_set_working", "Update current-task working memory (goal/status/findings/next steps).", new
            {
                type = "object",
                properties = new
                {
                    goal = new { type = "string" },
                    status = new { type = "string", description = "idle|active|blocked|done" },
                    findings = new { type = "string", description = "Newline or semicolon separated" },
                    next_steps = new { type = "string", description = "Newline or semicolon separated" },
                    open_questions = new { type = "string", description = "Newline or semicolon separated" }
                }
            }),
            Def("memory_get_working", "Read current-task working memory.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("memory_list_conflicts", "List pending fact conflicts that need user/agent resolution.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("memory_resolve_conflict", "Resolve a fact conflict: decision = old | new | merge:<text>.", new
            {
                type = "object",
                properties = new
                {
                    id_or_key = new { type = "string" },
                    decision = new { type = "string", description = "old | new | merge:<merged text>" }
                },
                required = new[] { "id_or_key", "decision" }
            }),
            Def("memory_archive_task", "Archive current working memory as an episode (task log).", new
            {
                type = "object",
                properties = new
                {
                    reason = new { type = "string" }
                }
            }),
            Def("tool_create_powershell", "Create a draft local PowerShell tool package. Draft tools cannot run until verified and activated.", new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string", description = "Tool name: letters, digits, _ or -." },
                    description = new { type = "string" },
                    script = new { type = "string", description = "PowerShell script with param([string]$InputJson)." }
                },
                required = new[] { "name", "description", "script" }
            }),
            Def("tool_verify", "Run a draft local tool with JSON input and store its test result. Requires confirmation because it executes code.", new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string" },
                    input_json = new { type = "string", description = "JSON object string. Default {}." }
                },
                required = new[] { "name" }
            }),
            Def("tool_activate", "Activate a verified local tool after explicit confirmation.", new
            {
                type = "object",
                properties = new { name = new { type = "string" } },
                required = new[] { "name" }
            }),
            Def("tool_deactivate", "Retire an active local tool to roll back its availability.", new
            {
                type = "object",
                properties = new { name = new { type = "string" } },
                required = new[] { "name" }
            }),
            Def("tool_run", "Run an active local tool with JSON input.", new
            {
                type = "object",
                properties = new
                {
                    name = new { type = "string" },
                    input_json = new { type = "string", description = "JSON object string. Default {}." }
                },
                required = new[] { "name" }
            }),
            Def("tool_list", "List locally created tool packages and their draft/verified/active state.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("evolution_record_outcome", "Record a verified success, failure, or partial outcome with evidence and a reusable lesson.", new
            {
                type = "object",
                properties = new
                {
                    subject = new { type = "string", description = "Task, tool, or hypothesis name." },
                    outcome = new { type = "string", description = "success | failure | partial" },
                    evidence = new { type = "string" },
                    lesson = new { type = "string" },
                    confidence = new { type = "number", description = "0-1, default 0.8." }
                },
                required = new[] { "subject", "outcome", "evidence", "lesson" }
            }),
            Def("evolution_list_outcomes", "Read recent evidence-backed learning outcomes.", new
            {
                type = "object",
                properties = new { }
            }),
            Def("agent_create_copy", "Create a clean portable copy of this agent. API keys, memory, logs, and MCP downloads are excluded.", new
            {
                type = "object",
                properties = new { target_path = new { type = "string" } },
                required = new[] { "target_path" }
            }),
            Def("learning_start", "Start a structured capability-learning record for a topic and concrete goal.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string", description = "Capability id: letters, digits, _ or -." },
                    topic = new { type = "string" },
                    goal = new { type = "string" }
                },
                required = new[] { "id", "topic", "goal" }
            }),
            Def("learning_record_evidence", "Record a source and the claim it supports for a capability.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string" },
                    source = new { type = "string", description = "URL, document, user observation, or tool result reference." },
                    claim = new { type = "string" }
                },
                required = new[] { "id", "source", "claim" }
            }),
            Def("learning_record_experiment", "Record an experiment, simulation, tool test, or user-observed result and how it was verified.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string" },
                    method = new { type = "string" },
                    result = new { type = "string" },
                    verification = new { type = "string" },
                    verified = new { type = "boolean", description = "True only when evidence or a user-observed result verifies it." }
                },
                required = new[] { "id", "method", "result", "verification", "verified" }
            }),
            Def("learning_record_tool", "Record an existing, downloaded, or locally developed tool used for a capability.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string" },
                    name = new { type = "string" },
                    kind = new { type = "string", description = "builtin | mcp | custom | skill" },
                    status = new { type = "string", description = "available | draft | active | retired" },
                    note = new { type = "string" }
                },
                required = new[] { "id", "name", "kind", "status" }
            }),
            Def("learning_record_application", "Record a real application outcome. A verified partial or failed outcome sends a validated capability back to review.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string" },
                    outcome = new { type = "string", description = "success | partial | failure" },
                    evidence = new { type = "string", description = "Tool output or user-observed result." },
                    lesson = new { type = "string" },
                    verified = new { type = "boolean", description = "True only when the outcome is supported by tool or user evidence." }
                },
                required = new[] { "id", "outcome", "evidence", "lesson", "verified" }
            }),
            Def("learning_finalize", "Validate and store a capability after source-backed evidence and a verified experiment exist.", new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string" },
                    knowledge = new { type = "string" },
                    procedure = new { type = "string" },
                    limitations = new { type = "string" },
                    confidence = new { type = "number", description = "0-1." }
                },
                required = new[] { "id", "knowledge", "procedure", "limitations", "confidence" }
            }),
            Def("learning_recall", "Recall learned capability cards relevant to a topic or problem.", new
            {
                type = "object",
                properties = new
                {
                    query = new { type = "string" },
                    max_results = new { type = "integer", description = "Default 8." }
                },
                required = new[] { "query" }
            }),
            Def("learning_list", "List all durable capability-learning cards and their validation state.", new
            {
                type = "object",
                properties = new { }
            })
        };
    }

    private static ToolDefinition Def(string name, string desc, object parameters) => new()
    {
        Type = "function",
        Function = new ToolFunctionDefinition
        {
            Name = name,
            Description = desc,
            Parameters = parameters
        }
    };

    public static async Task<string> InvokeAsync(string name, JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        try
        {
            return name switch
            {
                "list_directory" => ListDirectory(args, ctx),
                "read_text_file" => ReadTextFile(args, ctx),
                "write_text_file" => WriteTextFile(args, ctx),
                "find_files" => FindFiles(args, ctx),
                "search_text" => SearchText(args, ctx),
                "run_powershell" => await RunPowerShellAsync(args, ctx, ct).ConfigureAwait(false),
                "get_system_info" => GetSystemInfo(ctx),
                "web_search" => await WebSearchAsync(args, ct).ConfigureAwait(false),
                "fetch_url" => await FetchUrlAsync(args, ct).ConfigureAwait(false),
                "install_skill" => InstallSkill(args, ctx),
                "ask_user" => AskUser(args, ctx),
                "clarify" => Clarify(args, ctx),
                "confirm_action" => ConfirmAction(args, ctx),
                "mcp_list_servers" => await ctx.Mcp.ListServersSummaryAsync(ct).ConfigureAwait(false),
                "mcp_list_tools" => await ctx.Mcp.ListToolsSummaryAsync(GetString(args, "server"), ct).ConfigureAwait(false),
                "mcp_install_github" => await InstallGithubMcpAsync(args, ctx, ct).ConfigureAwait(false),
                "mcp_remove_server" => await ctx.Mcp.RemoveServerAsync(GetString(args, "name") ?? "", GetBool(args, "delete_files", false), ct).ConfigureAwait(false),
                "mcp_set_enabled" => await ctx.Mcp.SetEnabledAsync(GetString(args, "name") ?? "", GetBool(args, "enabled", true), ct).ConfigureAwait(false),
                "memory_search" => MemorySearch(args, ctx),
                "memory_write_fact" => MemoryWriteFact(args, ctx),
                "memory_delete_fact" => MemoryDeleteFact(args, ctx),
                "memory_set_working" => MemorySetWorking(args, ctx),
                "memory_get_working" => ctx.Memory?.MemoryGetWorking() ?? "Memory system unavailable.",
                "memory_list_conflicts" => ctx.Memory?.MemoryListConflicts() ?? "Memory system unavailable.",
                "memory_resolve_conflict" => ctx.Memory?.MemoryResolveConflict(
                    GetString(args, "id_or_key") ?? "",
                    GetString(args, "decision") ?? "") ?? "Memory system unavailable.",
                "memory_archive_task" => ctx.Memory?.ArchiveWorkingEpisode(GetString(args, "reason")) ?? "Memory system unavailable.",
                "tool_create_powershell" => CreatePowerShellTool(args, ctx),
                "tool_verify" => await VerifyPowerShellToolAsync(args, ctx, ct).ConfigureAwait(false),
                "tool_activate" => ActivatePowerShellTool(args, ctx),
                "tool_deactivate" => DeactivatePowerShellTool(args, ctx),
                "tool_run" => await RunPowerShellToolAsync(args, ctx, ct).ConfigureAwait(false),
                "tool_list" => Evolution(ctx).ListTools(),
                "evolution_record_outcome" => RecordEvolutionOutcome(args, ctx),
                "evolution_list_outcomes" => Evolution(ctx).ListOutcomes(),
                "agent_create_copy" => CreatePortableCopy(args, ctx),
                "learning_start" => StartLearning(args, ctx),
                "learning_record_evidence" => RecordLearningEvidence(args, ctx),
                "learning_record_experiment" => RecordLearningExperiment(args, ctx),
                "learning_record_tool" => RecordLearningTool(args, ctx),
                "learning_record_application" => RecordLearningApplication(args, ctx),
                "learning_finalize" => FinalizeLearning(args, ctx),
                "learning_recall" => Learning(ctx).Recall(GetString(args, "query") ?? "", GetInt(args, "max_results", 8)),
                "learning_list" => Learning(ctx).List(),
                _ => $"Unknown tool: {name}"
            };
        }
        catch (Exception ex)
        {
            return $"Tool error in {name}: {ex.Message}";
        }
    }

    private static string MemorySearch(JsonElement args, ToolContext ctx)
    {
        if (ctx.Memory is null) return "Memory system unavailable.";
        return ctx.Memory.MemorySearch(GetString(args, "query") ?? "", GetInt(args, "top_k", 8));
    }

    private static string MemoryWriteFact(JsonElement args, ToolContext ctx)
    {
        if (ctx.Memory is null) return "Memory system unavailable.";
        var conf = 0.85;
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("confidence", out var c))
        {
            if (c.ValueKind == JsonValueKind.Number && c.TryGetDouble(out var d)) conf = d;
            else if (c.ValueKind == JsonValueKind.String && double.TryParse(c.GetString(), out d)) conf = d;
        }
        return ctx.Memory.MemoryWriteFact(
            GetString(args, "key") ?? "",
            GetString(args, "value") ?? "",
            GetString(args, "tags"),
            conf);
    }

    private static string MemoryDeleteFact(JsonElement args, ToolContext ctx)
    {
        if (ctx.Memory is null) return "Memory system unavailable.";
        return ctx.Memory.MemoryDeleteFact(GetString(args, "key") ?? "");
    }

    private static string MemorySetWorking(JsonElement args, ToolContext ctx)
    {
        if (ctx.Memory is null) return "Memory system unavailable.";
        return ctx.Memory.MemorySetWorking(
            GetString(args, "goal"),
            GetString(args, "status"),
            GetString(args, "findings"),
            GetString(args, "next_steps"),
            GetString(args, "open_questions"));
    }

    private static EvolutionStore Evolution(ToolContext ctx) => ctx.Evolution ?? new EvolutionStore(ctx.Paths);

    private static string CreatePowerShellTool(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        var name = GetString(args, "name") ?? "";
        var description = GetString(args, "description") ?? "";
        var script = GetString(args, "script") ?? "";
        if (!ctx.Confirm($"Create draft local tool '{name}'", "This writes executable PowerShell code. It will remain inactive until it is verified and explicitly activated.", false))
            return "User declined tool creation.";
        return Evolution(ctx).CreatePowerShellTool(name, description, script);
    }

    private static async Task<string> VerifyPowerShellToolAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var name = GetString(args, "name") ?? "";
        var input = GetString(args, "input_json") ?? "{}";
        if (!ctx.Confirm($"Verify draft local tool '{name}'", "Verification executes the tool's PowerShell code with the supplied test input.", false))
            return "User declined tool verification.";
        return await Evolution(ctx).VerifyToolAsync(name, input, ct).ConfigureAwait(false);
    }

    private static string ActivatePowerShellTool(JsonElement args, ToolContext ctx)
    {
        var name = GetString(args, "name") ?? "";
        if (!ctx.Confirm($"Activate local tool '{name}'", "An active tool can be run by the agent in future tasks.", false))
            return "User declined tool activation.";
        return Evolution(ctx).ActivateTool(name);
    }

    private static string DeactivatePowerShellTool(JsonElement args, ToolContext ctx)
    {
        var name = GetString(args, "name") ?? "";
        if (!ctx.Confirm($"Retire local tool '{name}'", "The tool will no longer be runnable until a new verified version is created.", false))
            return "User declined tool retirement.";
        return Evolution(ctx).DeactivateTool(name);
    }

    private static async Task<string> RunPowerShellToolAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var name = GetString(args, "name") ?? "";
        var input = GetString(args, "input_json") ?? "{}";
        return await Evolution(ctx).RunActiveToolAsync(name, input, ct).ConfigureAwait(false);
    }

    private static string RecordEvolutionOutcome(JsonElement args, ToolContext ctx)
    {
        return Evolution(ctx).RecordOutcome(
            GetString(args, "subject") ?? "",
            GetString(args, "outcome") ?? "",
            GetString(args, "evidence") ?? "",
            GetString(args, "lesson") ?? "",
            GetDouble(args, "confidence", 0.8));
    }

    private static string CreatePortableCopy(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        var target = GetString(args, "target_path") ?? "";
        if (!ctx.Confirm($"Create clean portable agent copy at '{target}'", "The copy excludes API configuration, private memory, logs, MCP downloads, and downloaded package data.", false))
            return "User declined portable copy creation.";
        return Evolution(ctx).CreatePortableCopy(target);
    }

    private static LearningStore Learning(ToolContext ctx) => ctx.Learning ?? new LearningStore(ctx.Paths);

    private static string StartLearning(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).Start(
            GetString(args, "id") ?? "",
            GetString(args, "topic") ?? "",
            GetString(args, "goal") ?? "");
    }

    private static string RecordLearningEvidence(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).RecordEvidence(
            GetString(args, "id") ?? "",
            GetString(args, "source") ?? "",
            GetString(args, "claim") ?? "");
    }

    private static string RecordLearningExperiment(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).RecordExperiment(
            GetString(args, "id") ?? "",
            GetString(args, "method") ?? "",
            GetString(args, "result") ?? "",
            GetString(args, "verification") ?? "",
            GetBool(args, "verified", false));
    }

    private static string RecordLearningTool(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).RecordTool(
            GetString(args, "id") ?? "",
            GetString(args, "name") ?? "",
            GetString(args, "kind") ?? "",
            GetString(args, "status") ?? "",
            GetString(args, "note") ?? "");
    }

    private static string RecordLearningApplication(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).RecordApplication(
            GetString(args, "id") ?? "",
            GetString(args, "outcome") ?? "",
            GetString(args, "evidence") ?? "",
            GetString(args, "lesson") ?? "",
            GetBool(args, "verified", false));
    }

    private static string FinalizeLearning(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        return Learning(ctx).Finalize(
            GetString(args, "id") ?? "",
            GetString(args, "knowledge") ?? "",
            GetString(args, "procedure") ?? "",
            GetString(args, "limitations") ?? "",
            GetDouble(args, "confidence", 0));
    }

    private static async Task<string> InstallGithubMcpAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var url = GetString(args, "url") ?? "";
        var name = GetString(args, "name");
        var refName = GetString(args, "ref_name");
        if (string.IsNullOrWhiteSpace(url)) return "Missing url.";

        if (ctx.Config.McpInstallConfirm)
        {
            var ok = ctx.Confirm(
                $"Install MCP server from GitHub: {url}",
                "This downloads third-party code and may run npm/pip/dotnet installers. Only continue for trusted repos.",
                false);
            if (!ok) return "User declined MCP install.";
        }

        return await ctx.Mcp.InstallFromGithubAsync(url, name, refName, ct).ConfigureAwait(false);
    }

    private static string ListDirectory(JsonElement args, ToolContext ctx)
    {
        var path = ctx.Paths.Resolve(GetString(args, "path"), "workspace");
        var max = GetInt(args, "max_items", 200);
        if (!Directory.Exists(path)) return $"Directory not found: {path}";
        var rows = Directory.EnumerateFileSystemEntries(path)
            .Take(max)
            .Select(p =>
            {
                var name = Path.GetFileName(p);
                if (Directory.Exists(p)) return $"[dir]  {name}";
                var fi = new FileInfo(p);
                return $"[file] {name}  ({fi.Length} bytes)";
            });
        return $"path: {path}\n" + string.Join("\n", rows);
    }

    private static string ReadTextFile(JsonElement args, ToolContext ctx)
    {
        var path = ctx.Paths.Resolve(GetString(args, "path") ?? "", "workspace");
        var max = GetInt(args, "max_chars", 20000);
        if (!File.Exists(path)) return $"File not found: {path}";
        var text = File.ReadAllText(path);
        if (text.Length > max) text = text[..max] + $"\n...[truncated {text.Length - max} chars]";
        return text;
    }

    private static string WriteTextFile(JsonElement args, ToolContext ctx)
    {
        if (!ctx.Config.AllowWrite) return "Writing is disabled (allow_write=false).";
        var path = ctx.Paths.Resolve(GetString(args, "path") ?? "", "workspace");
        var content = GetString(args, "content") ?? "";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var exists = File.Exists(path);
        var oldText = exists ? File.ReadAllText(path) : "";
        if (exists && oldText == content) return $"unchanged {path}";
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return exists ? $"wrote {path} (updated)" : $"wrote {path} (created)";
    }

    private static string FindFiles(JsonElement args, ToolContext ctx)
    {
        var path = ctx.Paths.Resolve(GetString(args, "path"), "workspace");
        var pattern = GetString(args, "pattern") ?? "*";
        var max = GetInt(args, "max_results", 100);
        if (!Directory.Exists(path)) return $"Directory not found: {path}";
        var hits = Directory.EnumerateFileSystemEntries(path, pattern, SearchOption.AllDirectories).Take(max);
        return string.Join("\n", hits.Select(h => h));
    }

    private static string SearchText(JsonElement args, ToolContext ctx)
    {
        var path = ctx.Paths.Resolve(GetString(args, "path"), "workspace");
        var query = GetString(args, "query") ?? "";
        var filePattern = GetString(args, "file_pattern") ?? "*";
        var max = GetInt(args, "max_results", 100);
        if (string.IsNullOrWhiteSpace(query)) return "Missing query.";

        var files = File.Exists(path)
            ? new[] { path }
            : Directory.Exists(path)
                ? Directory.EnumerateFiles(path, filePattern, SearchOption.AllDirectories)
                : Array.Empty<string>();

        var results = new List<string>();
        foreach (var file in files)
        {
            if (results.Count >= max) break;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length > 2 * 1024 * 1024) continue;
                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add($"{file}:{i + 1}: {lines[i].Trim()}");
                        if (results.Count >= max) break;
                    }
                }
            }
            catch
            {
                // skip unreadable
            }
        }

        return results.Count == 0 ? "No matches." : string.Join("\n", results);
    }

    private static async Task<string> RunPowerShellAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var command = GetString(args, "command") ?? "";
        if (string.IsNullOrWhiteSpace(command)) return "Missing command.";
        var timeout = GetInt(args, "timeout_seconds", 60);
        var wd = ctx.Paths.Resolve(GetString(args, "working_directory"), "workspace");
        Directory.CreateDirectory(wd);

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            WorkingDirectory = wd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.Default,
            StandardErrorEncoding = Encoding.Default
        };

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeout)));
        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { /* ignore */ }
            return $"Command timed out after {timeout} seconds.";
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return $"exit_code: {proc.ExitCode}\nstdout:\n{stdout}\nstderr:\n{stderr}";
    }

    private static string GetSystemInfo(ToolContext ctx)
    {
        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady)
            .Select(d => new { d.Name, d.DriveType, total = d.TotalSize, free = d.AvailableFreeSpace });
        var info = new
        {
            computer_name = Environment.MachineName,
            user_name = Environment.UserName,
            os = Environment.OSVersion.VersionString,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            root = ctx.Paths.Root,
            mcp_enabled = ctx.Config.McpEnabled,
            drives,
            proxy = new
            {
                HTTP_PROXY = Environment.GetEnvironmentVariable("HTTP_PROXY"),
                HTTPS_PROXY = Environment.GetEnvironmentVariable("HTTPS_PROXY"),
                ALL_PROXY = Environment.GetEnvironmentVariable("ALL_PROXY")
            }
        };
        return JsonSerializer.Serialize(info, JsonOptions.WriteIndented);
    }

    private static async Task<string> WebSearchAsync(JsonElement args, CancellationToken ct)
    {
        var query = GetString(args, "query") ?? "";
        var max = GetInt(args, "max_results", 5);
        if (string.IsNullOrWhiteSpace(query)) return "Missing query.";

        var url = "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query);
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 PortableAgentPRO/1.0");
        var html = await http.GetStringAsync(url, ct).ConfigureAwait(false);
        var matches = Regex.Matches(html, "class=\"result__a\"[^>]*href=\"(?<href>[^\"]+)\"[^>]*>(?<title>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var lines = new List<string>();
        foreach (Match m in matches)
        {
            if (lines.Count >= max) break;
            var title = WebUtility.HtmlDecode(Regex.Replace(m.Groups["title"].Value, "<.*?>", "")).Trim();
            var href = WebUtility.HtmlDecode(m.Groups["href"].Value);
            // DuckDuckGo wraps redirects
            var uddg = Regex.Match(href, "uddg=(?<u>[^&]+)");
            if (uddg.Success) href = Uri.UnescapeDataString(uddg.Groups["u"].Value);
            lines.Add($"- {title}\n  {href}");
        }

        return lines.Count == 0 ? "No web results." : $"query: {query}\n" + string.Join("\n", lines);
    }

    private static async Task<string> FetchUrlAsync(JsonElement args, CancellationToken ct)
    {
        var url = GetString(args, "url") ?? "";
        var max = GetInt(args, "max_chars", 12000);
        if (string.IsNullOrWhiteSpace(url)) return "Missing url.";
        using var http = new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(25);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 PortableAgentPRO/1.0");
        var html = await http.GetStringAsync(url, ct).ConfigureAwait(false);
        var text = Regex.Replace(html, "(?is)<script.*?</script>", " ");
        text = Regex.Replace(text, "(?is)<style.*?</style>", " ");
        text = Regex.Replace(text, "(?is)<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, "\\s+", " ").Trim();
        if (text.Length > max) text = text[..max] + "\n...[truncated]";
        return text;
    }

    private static string InstallSkill(JsonElement args, ToolContext ctx)
    {
        var source = GetString(args, "source") ?? "";
        var name = GetString(args, "name");
        if (string.IsNullOrWhiteSpace(source)) return "Missing source.";

        source = ctx.Paths.ExpandVars(source);
        string tempRoot = "";
        try
        {
            string skillSourceDir;
            if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                tempRoot = Path.Combine(Path.GetTempPath(), "pa-skill-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);
                var fileName = source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "skill.zip" : "SKILL.md";
                var downloadPath = Path.Combine(tempRoot, fileName);
                using var http = new HttpClient();
                var bytes = http.GetByteArrayAsync(source).GetAwaiter().GetResult();
                File.WriteAllBytes(downloadPath, bytes);
                if (fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var extract = Path.Combine(tempRoot, "extract");
                    System.IO.Compression.ZipFile.ExtractToDirectory(downloadPath, extract);
                    skillSourceDir = FindSkillDir(extract) ?? throw new InvalidOperationException("No SKILL.md in zip.");
                }
                else
                {
                    skillSourceDir = tempRoot;
                }
            }
            else if (Directory.Exists(source))
            {
                skillSourceDir = File.Exists(Path.Combine(source, "SKILL.md"))
                    ? source
                    : FindSkillDir(source) ?? throw new InvalidOperationException("No SKILL.md in folder.");
            }
            else if (File.Exists(source) && source.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                tempRoot = Path.Combine(Path.GetTempPath(), "pa-skill-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);
                File.Copy(source, Path.Combine(tempRoot, "SKILL.md"), true);
                skillSourceDir = tempRoot;
                name ??= Path.GetFileNameWithoutExtension(source);
            }
            else if (File.Exists(source) && source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                tempRoot = Path.Combine(Path.GetTempPath(), "pa-skill-" + Guid.NewGuid().ToString("N"));
                var extract = Path.Combine(tempRoot, "extract");
                System.IO.Compression.ZipFile.ExtractToDirectory(source, extract);
                skillSourceDir = FindSkillDir(extract) ?? throw new InvalidOperationException("No SKILL.md in zip.");
            }
            else
            {
                return $"Unsupported skill source: {source}";
            }

            name ??= new DirectoryInfo(skillSourceDir).Name;
            var safe = Regex.Replace(name, "[^A-Za-z0-9._-]+", "-").Trim('-', '.', ' ');
            if (string.IsNullOrWhiteSpace(safe)) safe = "skill";
            var dest = Path.Combine(ctx.Paths.SkillsDir, safe);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            CopyDir(skillSourceDir, dest);
            return $"installed skill: {safe}";
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempRoot) && Directory.Exists(tempRoot))
            {
                try { Directory.Delete(tempRoot, true); } catch { /* ignore */ }
            }
        }
    }

    private static string? FindSkillDir(string root)
    {
        if (File.Exists(Path.Combine(root, "SKILL.md"))) return root;
        foreach (var dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
        {
            if (File.Exists(Path.Combine(dir, "SKILL.md"))) return dir;
        }
        return null;
    }

    private static void CopyDir(string src, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static string AskUser(JsonElement args, ToolContext ctx)
    {
        var q = GetString(args, "question") ?? "Input required";
        var d = GetString(args, "default");
        var answer = ctx.AskUser(q, d);
        return $"User answered: {answer}";
    }

    private static string Clarify(JsonElement args, ToolContext ctx)
    {
        var q = GetString(args, "question") ?? "Choose one";
        var choices = new List<string>();
        if (args.TryGetProperty("choices", out var c) && c.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in c.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) choices.Add(item.GetString() ?? "");
            }
        }
        var d = GetString(args, "default");
        var selected = ctx.Clarify(q, choices, d);
        return $"User chose: {selected}";
    }

    private static string ConfirmAction(JsonElement args, ToolContext ctx)
    {
        var action = GetString(args, "action") ?? "continue";
        var reason = GetString(args, "reason");
        var def = GetBool(args, "default", false);
        var ok = ctx.Confirm(action, reason, def);
        return $"User approved: {ok}";
    }

    private static string? GetString(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object) return null;
        if (!args.TryGetProperty(name, out var p)) return null;
        return p.ValueKind == JsonValueKind.String ? p.GetString() : p.ToString();
    }

    private static int GetInt(JsonElement args, string name, int fallback)
    {
        if (args.ValueKind != JsonValueKind.Object) return fallback;
        if (!args.TryGetProperty(name, out var p)) return fallback;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i)) return i;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out i)) return i;
        return fallback;
    }

    private static double GetDouble(JsonElement args, string name, double fallback)
    {
        if (args.ValueKind != JsonValueKind.Object) return fallback;
        if (!args.TryGetProperty(name, out var p)) return fallback;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var value)) return value;
        return p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), out value) ? value : fallback;
    }

    private static bool GetBool(JsonElement args, string name, bool fallback)
    {
        if (args.ValueKind != JsonValueKind.Object) return fallback;
        if (!args.TryGetProperty(name, out var p)) return fallback;
        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(p.GetString(), out var b) && b,
            _ => fallback
        };
    }
}
