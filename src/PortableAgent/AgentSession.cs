using System.Text.Json;
using PortableAgent.Core;
using PortableAgent.Evolution;
using PortableAgent.Learning;
using PortableAgent.Llm;
using PortableAgent.Mcp;
using PortableAgent.Memory;
using PortableAgent.Skills;
using PortableAgent.Tools;
using PortableAgent.Ui;

namespace PortableAgent;

public sealed class AgentSession : IAsyncDisposable
{
    private readonly AgentPaths _paths;
    private AgentConfig _config;
    private readonly ChatClient _chat = new();
    private readonly EventLogger _log;
    private readonly McpManager _mcp;
    private MemoryOrchestrator _memory;
    private readonly EvolutionStore _evolution;
    private readonly LearningStore _learning;
    private readonly ToolCallDeduper _toolDeduper = new();
    private readonly List<ChatMessage> _messages = new();
    private List<SkillInfo> _skills = new();

    public AgentSession(AgentPaths paths, AgentConfig config)
    {
        _paths = paths;
        _config = config;
        _log = new EventLogger(paths);
        _mcp = new McpManager(paths, config);
        _memory = new MemoryOrchestrator(paths, config, _chat, _log);
        _evolution = new EvolutionStore(paths);
        _learning = new LearningStore(paths);
    }

    private void RefreshMemoryServices()
    {
        _config.Memory ??= new MemorySettings();
        _memory.Reload(_config);
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        _paths.EnsureLayout();
        _skills = SkillLoader.LoadAll(_paths.SkillsDir);
        await _mcp.LoadAndStartAsync(ct).ConfigureAwait(false);
        ResetMessages();
        ConsoleUi.WriteBanner(_paths, _config, _skills.Count, CountMcpServers(), _mcp.Tools.Count);
    }

    private int CountMcpServers()
    {
        try
        {
            if (!File.Exists(_paths.McpConfigPath)) return 0;
            var json = File.ReadAllText(_paths.McpConfigPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("servers", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                return s.EnumerateObject().Count();
            }
        }
        catch { /* ignore */ }
        return 0;
    }

    private void ResetMessages()
    {
        RefreshMemoryServices();
        _messages.Clear();
        var system = SkillLoader.FormatSystemPrompt(_config.SystemNote, _paths.Root, _skills, _config.McpEnabled);
        system += _memory.BuildStaticMemoryAppendix();
        _messages.Add(new ChatMessage { Role = "system", Content = system });
    }

    public async Task RunReplAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = ConsoleUi.ReadLine();
            if (line is null) break;
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            if (trimmed.StartsWith('/'))
            {
                var result = await HandleCommandAsync(trimmed, ct).ConfigureAwait(false);
                if (result == CommandResult.Exit) break;
                continue;
            }

            await RunTurnAsync(trimmed, ct).ConfigureAwait(false);
        }
    }

    private enum CommandResult { Continue, Exit }

    private async Task<CommandResult> HandleCommandAsync(string line, CancellationToken ct)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        var cmd = parts[0].ToLowerInvariant();

        switch (cmd)
        {
            case "/exit":
            case "/quit":
                return CommandResult.Exit;
            case "/help":
                Console.WriteLine("""
commands:
  /help              show this help
  /status            model, paths, skills, mcp, memory
  /clear             clear chat session (keeps facts/episodes/memory.md)
  /compress          force layered context compression now
  /memory            show memory overview
  /memory facts      list structured facts
  /memory fact add k=v
  /memory fact del <key>
  /memory recall <q> test retrieval
  /memory working    show current-task working memory
  /memory conflicts  list pending fact conflicts
  /memory resolve <id|key> old|new|merge:text
  /memory archive    archive working task as episode
  /memory episodes   list recent episodes
  /memory notes      show memory.md notebook
  /memory append <t> append notebook note
  /memory clear notes|facts|working|all
  /doctor            local health checks
  /skills            list skills
  /tools             list built-in + MCP tools
  /mcp               MCP status
  /config            show config (key redacted)
  /exit              quit
""");
                return CommandResult.Continue;
            case "/status":
            {
                var mem = _config.Memory ?? new MemorySettings();
                var chars = ContextCompressor.EstimateChars(_messages);
                var turns = ContextCompressor.CountTurns(_messages);
                Console.WriteLine($"model   : {_config.Model}");
                Console.WriteLine($"base_url: {_config.BaseUrl}");
                Console.WriteLine($"root    : {_paths.Root}");
                Console.WriteLine($"skills  : {_skills.Count}");
                var tokens = TokenEstimator.EstimateMessages(_messages);
                Console.WriteLine($"messages: {_messages.Count} (~{chars} chars, ~{tokens} tokens, {turns} turns)");
                Console.WriteLine($"mcp     : enabled={_config.McpEnabled}, tools={_mcp.Tools.Count}");
                Console.WriteLine($"memory  : enabled={mem.Enabled}, strategy={mem.NormalizedStrategy()}, budget={mem.ContextCharBudget}, keep_turns={mem.KeepRecentTurns}");
                Console.WriteLine($"facts   : {_memory.Facts.Count()} @ {_memory.Facts.ResolvePath()}");
                Console.WriteLine($"working : {_memory.Working.State.Status} goal={_memory.Working.State.Goal}");
                Console.WriteLine($"conflicts: {_memory.Conflicts.LoadPending().Count} pending");
                Console.WriteLine($"episodes: {_memory.Episodes.ResolveDir()}");
                Console.WriteLine($"notebook: {_memory.LongTerm.ResolvePath()} exists={_memory.LongTerm.Exists()}");
                if (_memory.LastCompress is not null)
                {
                    var lc = _memory.LastCompress;
                    Console.WriteLine($"last_compress: {lc.Strategy} {lc.MessagesBefore}->{lc.MessagesAfter} msgs, {lc.CharsBefore}->{lc.CharsAfter} chars ({lc.Detail})");
                }
                return CommandResult.Continue;
            }
            case "/clear":
                _config = AgentConfig.LoadOrCreate(_paths);
                _skills = SkillLoader.LoadAll(_paths.SkillsDir);
                _toolDeduper.Clear();
                ResetMessages();
                ConsoleUi.WriteInfo("Chat session cleared. Facts/episodes/notebook/working kept. Use /memory clear all to wipe.");
                return CommandResult.Continue;
            case "/compress":
                _config = AgentConfig.LoadOrCreate(_paths);
                RefreshMemoryServices();
                var cr = await _memory.CompressAsync(_messages, ct, force: true).ConfigureAwait(false);
                if (cr.Compressed)
                    Console.WriteLine($"compressed: {cr.Detail} ({cr.MessagesBefore}->{cr.MessagesAfter} msgs, {cr.CharsBefore}->{cr.CharsAfter} chars)");
                else
                    Console.WriteLine("No compression applied (too short or already compact).");
                return CommandResult.Continue;
            case "/memory":
                return HandleMemoryCommand(parts);
            case "/skills":
                if (_skills.Count == 0) Console.WriteLine("No skills installed.");
                else foreach (var s in _skills) Console.WriteLine("- " + s.Name);
                return CommandResult.Continue;
            case "/tools":
                foreach (var t in GetAllTools()) Console.WriteLine("- " + t.Function.Name);
                return CommandResult.Continue;
            case "/config":
                Console.WriteLine($"base_url: {_config.BaseUrl}");
                Console.WriteLine($"model   : {_config.Model}");
                Console.WriteLine($"api_key : {Redact(_config.ApiKey)}");
                Console.WriteLine($"mcp     : {_config.McpEnabled}");
                return CommandResult.Continue;
            case "/doctor":
                await DoctorAsync(ct).ConfigureAwait(false);
                return CommandResult.Continue;
            case "/mcp":
                return await HandleMcpCommandAsync(parts, ct).ConfigureAwait(false);
            default:
                Console.WriteLine("Unknown command. Type /help.");
                return CommandResult.Continue;
        }
    }

    private CommandResult HandleMemoryCommand(string[] parts)
    {
        RefreshMemoryServices();
        if (parts.Length == 1)
        {
            Console.WriteLine($"strategy : {_memory.Settings.NormalizedStrategy()}");
            Console.WriteLine($"facts    : {_memory.Facts.Count()} @ {_memory.Facts.ResolvePath()}");
            Console.WriteLine($"working  : {_memory.Working.State.Status} | {_memory.Working.State.Goal}");
            Console.WriteLine($"conflicts: {_memory.Conflicts.LoadPending().Count} pending");
            Console.WriteLine($"episodes : {_memory.Episodes.ResolveDir()}");
            Console.WriteLine($"notebook : {_memory.LongTerm.ResolvePath()}");
            Console.WriteLine("Use: /memory facts|working|conflicts|resolve|archive|recall|episodes|notes|append|clear");
            return CommandResult.Continue;
        }

        var sub = parts[1].ToLowerInvariant();
        switch (sub)
        {
            case "working":
                Console.WriteLine(_memory.MemoryGetWorking());
                return CommandResult.Continue;
            case "conflicts":
                Console.WriteLine(_memory.MemoryListConflicts());
                return CommandResult.Continue;
            case "resolve":
            {
                // /memory resolve <id|key> <old|new|merge:...>
                if (parts.Length < 3)
                {
                    Console.WriteLine("Usage: /memory resolve <id|key> old|new|merge:<text>");
                    return CommandResult.Continue;
                }
                var rest = parts[2].Trim();
                var sp = rest.IndexOf(' ');
                if (sp <= 0)
                {
                    Console.WriteLine("Usage: /memory resolve <id|key> old|new|merge:<text>");
                    return CommandResult.Continue;
                }
                var id = rest[..sp].Trim();
                var decision = rest[(sp + 1)..].Trim();
                Console.WriteLine(_memory.MemoryResolveConflict(id, decision));
                return CommandResult.Continue;
            }
            case "archive":
                Console.WriteLine(_memory.ArchiveWorkingEpisode(parts.Length >= 3 ? parts[2] : "manual"));
                return CommandResult.Continue;
            case "facts":
            {
                var all = _memory.Facts.LoadAll();
                if (all.Count == 0) Console.WriteLine("No structured facts yet.");
                else foreach (var f in all.OrderByDescending(x => x.UpdatedAt).Take(50))
                    Console.WriteLine($"{f.DisplayLine()}  conf={f.Confidence:0.00}");
                return CommandResult.Continue;
            }
            case "fact":
            {
                if (parts.Length < 3)
                {
                    Console.WriteLine("Usage: /memory fact add key=value | /memory fact del <key>");
                    return CommandResult.Continue;
                }
                var rest = parts[2].Trim();
                if (rest.StartsWith("add ", StringComparison.OrdinalIgnoreCase))
                {
                    var body = rest[4..].Trim();
                    var eq = body.IndexOf('=');
                    if (eq <= 0)
                    {
                        Console.WriteLine("Usage: /memory fact add key=value");
                        return CommandResult.Continue;
                    }
                    var key = body[..eq].Trim();
                    var val = body[(eq + 1)..].Trim();
                    var ur = _memory.Facts.Upsert(new MemoryFact { Key = key, Value = val, Confidence = 0.95, Source = "user", Tags = new List<string> { "manual" } });
                    Console.WriteLine(ur.Kind == FactUpsertKind.ConflictPending
                        ? $"CONFLICT: {ur.Detail}. Use /memory resolve {ur.Conflict?.Id ?? key} old|new|merge:text"
                        : $"Fact saved ({ur.Kind}): {key}={val}");
                    return CommandResult.Continue;
                }
                if (rest.StartsWith("del ", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("delete ", StringComparison.OrdinalIgnoreCase))
                {
                    var key = rest.Contains(' ') ? rest[(rest.IndexOf(' ') + 1)..].Trim() : "";
                    var ok = _memory.Facts.Delete(key);
                    Console.WriteLine(ok ? "Fact deleted: " + key : "Fact not found: " + key);
                    return CommandResult.Continue;
                }
                Console.WriteLine("Usage: /memory fact add key=value | /memory fact del <key>");
                return CommandResult.Continue;
            }
            case "recall":
            {
                var q = parts.Length >= 3 ? parts[2] : "";
                if (string.IsNullOrWhiteSpace(q))
                {
                    Console.WriteLine("Usage: /memory recall <query>");
                    return CommandResult.Continue;
                }
                Console.WriteLine(_memory.BuildRecallBlock(q));
                return CommandResult.Continue;
            }
            case "episodes":
            {
                var eps = _memory.Episodes.LoadRecent(15);
                if (eps.Count == 0) Console.WriteLine("No episodes yet (created when context is LLM-compressed).");
                else foreach (var e in eps)
                    Console.WriteLine($"- {e.Id}: {e.Title}\n  {Truncate(e.Summary, 160)}");
                return CommandResult.Continue;
            }
            case "notes":
            {
                var text = _memory.LongTerm.Read();
                Console.WriteLine(string.IsNullOrWhiteSpace(text) ? "(notebook empty) " + _memory.LongTerm.ResolvePath() : text);
                return CommandResult.Continue;
            }
            case "append":
                if (parts.Length < 3)
                {
                    Console.WriteLine("Usage: /memory append <text>");
                    return CommandResult.Continue;
                }
                _memory.LongTerm.AppendSection("Manual note " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), parts[2]);
                Console.WriteLine("Appended to notebook.");
                return CommandResult.Continue;
            case "clear":
            {
                var what = parts.Length >= 3 ? parts[2].ToLowerInvariant() : "notes";
                if (what is "notes" or "notebook" or "md")
                {
                    _memory.LongTerm.Clear();
                    Console.WriteLine("Notebook cleared.");
                }
                else if (what is "facts")
                {
                    _memory.Facts.Clear();
                    Console.WriteLine("Facts cleared.");
                }
                else if (what is "working")
                {
                    _memory.Working.Clear();
                    Console.WriteLine("Working memory cleared.");
                }
                else if (what is "all")
                {
                    _memory.LongTerm.Clear();
                    _memory.Facts.Clear();
                    _memory.Working.Clear();
                    try
                    {
                        var dir = _memory.Episodes.ResolveDir();
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    }
                    catch { /* ignore */ }
                    Console.WriteLine("All memory stores cleared (notes/facts/episodes/working).");
                }
                else
                {
                    Console.WriteLine("Usage: /memory clear notes|facts|working|all");
                }
                return CommandResult.Continue;
            }
            case "path":
                Console.WriteLine("notebook: " + _memory.LongTerm.ResolvePath());
                Console.WriteLine("facts   : " + _memory.Facts.ResolvePath());
                Console.WriteLine("episodes: " + _memory.Episodes.ResolveDir());
                return CommandResult.Continue;
            default:
                Console.WriteLine("Unknown /memory subcommand. Type /help.");
                return CommandResult.Continue;
        }
    }

    private async Task<CommandResult> HandleMcpCommandAsync(string[] parts, CancellationToken ct)
    {
        if (parts.Length == 1)
        {
            Console.WriteLine(await _mcp.ListServersSummaryAsync(ct).ConfigureAwait(false));
            return CommandResult.Continue;
        }

        var sub = parts[1].ToLowerInvariant();
        switch (sub)
        {
            case "list":
                Console.WriteLine(await _mcp.ListServersSummaryAsync(ct).ConfigureAwait(false));
                break;
            case "tools":
                Console.WriteLine(await _mcp.ListToolsSummaryAsync(null, ct).ConfigureAwait(false));
                break;
            case "reload":
                await _mcp.ReloadAsync(ct).ConfigureAwait(false);
                ResetMessages();
                Console.WriteLine($"Reloaded. MCP tools: {_mcp.Tools.Count}");
                break;
            case "install":
                if (parts.Length < 3)
                {
                    Console.WriteLine("Usage: /mcp install <github-url-or-owner/repo>");
                    break;
                }
                var url = parts[2];
                if (_config.McpInstallConfirm)
                {
                    var ok = ConsoleUi.Confirm($"Install MCP from {url}", "Downloads third-party code; only use trusted repos.", false);
                    if (!ok)
                    {
                        Console.WriteLine("Cancelled.");
                        break;
                    }
                }
                ConsoleUi.WriteInfo("Installing...");
                var result = await _mcp.InstallFromGithubAsync(url, null, null, ct).ConfigureAwait(false);
                ResetMessages();
                Console.WriteLine(result);
                break;
            case "remove":
                if (parts.Length < 3)
                {
                    Console.WriteLine("Usage: /mcp remove <name>");
                    break;
                }
                Console.WriteLine(await _mcp.RemoveServerAsync(parts[2], true, ct).ConfigureAwait(false));
                ResetMessages();
                break;
            default:
                Console.WriteLine("Usage: /mcp [list|tools|install|remove|reload]");
                break;
        }

        return CommandResult.Continue;
    }

    private async Task DoctorAsync(CancellationToken ct)
    {
        void Ok(string name, bool pass, string detail)
        {
            Console.WriteLine($"[{(pass ? "OK" : "FAIL")}] {name}: {detail}");
        }

        RefreshMemoryServices();
        var mem = _config.Memory ?? new MemorySettings();
        Ok("layout", Directory.Exists(_paths.ConfigDir) && Directory.Exists(_paths.WorkspaceDir), _paths.Root);
        Ok("config", File.Exists(_paths.SettingsPath), $"model={_config.Model}");
        Ok("api_key", !string.IsNullOrWhiteSpace(_config.ApiKey) || _config.BaseUrl.Contains("localhost"),
            string.IsNullOrWhiteSpace(_config.ApiKey) ? "empty" : "configured");
        Ok("skills", true, _skills.Count + " installed");
        Ok("mcp_enabled", true, _config.McpEnabled.ToString());
        Ok("mcp_tools", true, _mcp.Tools.Count.ToString());
        Ok("memory", mem.Enabled, $"strategy={mem.NormalizedStrategy()}, budget={mem.ContextCharBudget}, keep_turns={mem.KeepRecentTurns}");
        Ok("facts", true, _memory.Facts.Count() + " @ " + _memory.Facts.ResolvePath());
        Ok("working", true, $"{_memory.Working.State.Status} @ {_memory.Working.ResolvePath()}");
        Ok("conflicts", true, _memory.Conflicts.LoadPending().Count + " pending");
        Ok("episodes", true, _memory.Episodes.ResolveDir());
        Ok("notebook", true, _memory.LongTerm.Exists() ? _memory.LongTerm.ResolvePath() : "empty (" + _memory.LongTerm.ResolvePath() + ")");
        Ok("quality_gate", _config.Memory?.CompressionQualityGate ?? true, "compression entity preserve");
        Console.WriteLine("encoding sample: 中文测试");
        await Task.CompletedTask;
    }

    private List<ToolDefinition> GetAllTools()
    {
        var tools = BuiltinTools.Definitions();
        if (_config.McpEnabled)
        {
            tools.AddRange(_mcp.ToOpenAiTools());
        }
        return tools;
    }

    private ToolContext CreateToolContext()
    {
        return new ToolContext
        {
            Paths = _paths,
            Config = _config,
            Mcp = _mcp,
            Memory = _memory,
            Evolution = _evolution,
            Learning = _learning,
            AskUser = ConsoleUi.Ask,
            Clarify = ConsoleUi.Clarify,
            Confirm = ConsoleUi.Confirm,
            LogInfo = ConsoleUi.WriteInfo
        };
    }

    public async Task RunTurnAsync(string userText, CancellationToken ct)
    {
        _config = AgentConfig.LoadOrCreate(_paths);
        RefreshMemoryServices();
        ConsoleUi.WriteInfo("thinking");
        _messages.Add(new ChatMessage { Role = "user", Content = userText });

        // Per-turn retrieval injection (facts + episodes).
        try { _memory.UpsertRecallMessage(_messages, userText); }
        catch { /* ignore recall errors */ }
        try { _learning.UpsertRecallMessage(_messages, userText); }
        catch { /* ignore capability recall errors */ }

        var tools = GetAllTools();
        var ctx = CreateToolContext();
        // No user-facing max_tool_rounds. Keep a high internal safety ceiling only.
        var maxRounds = Math.Max(8, _config.InternalToolRoundSafetyLimit);
        var recentToolKeys = new Queue<string>();
        var toolsExecutedThisTurn = 0;

        for (var round = 0; round < maxRounds; round++)
        {
            // Layered compress before each model call when over budget.
            try
            {
                var cr = await _memory.CompressAsync(_messages, ct).ConfigureAwait(false);
                // After compress, refresh recall so it isn't dropped with old system chunks incorrectly ordered.
                if (cr.Compressed)
                {
                    _memory.UpsertRecallMessage(_messages, userText);
                    _learning.UpsertRecallMessage(_messages, userText);
                }
            }
            catch (Exception ex) { ConsoleUi.WriteInfo("memory compress skipped: " + ex.Message); }

            ChatCompletionResponse response;
            try
            {
                response = await _chat.CompleteAsync(_config, _messages, tools, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ConsoleUi.WriteError("API error: " + ex.Message + "\nRun /doctor or edit config\\settings.json.");
                return;
            }

            var choice = response.Choices?.FirstOrDefault();
            var message = choice?.Message;
            if (message is null)
            {
                ConsoleUi.WriteError("API returned no choices.");
                return;
            }

            if (message.ToolCalls is { Count: > 0 })
            {
                // Ensure each tool call has an id (some providers omit it).
                foreach (var call in message.ToolCalls)
                {
                    if (string.IsNullOrWhiteSpace(call.Id))
                    {
                        call.Id = "call_" + Guid.NewGuid().ToString("N")[..12];
                    }
                    if (string.IsNullOrWhiteSpace(call.Type))
                    {
                        call.Type = "function";
                    }
                }

                _messages.Add(new ChatMessage
                {
                    Role = "assistant",
                    Content = message.Content is null ? "" : message.Content,
                    ToolCalls = message.ToolCalls
                });

                foreach (var call in message.ToolCalls)
                {
                    var name = call.Function?.Name ?? "";
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var argsJson = string.IsNullOrWhiteSpace(call.Function?.Arguments) ? "{}" : call.Function!.Arguments!;
                    var toolKey = name + "|" + argsJson;
                    recentToolKeys.Enqueue(toolKey);
                    while (recentToolKeys.Count > 12) recentToolKeys.Dequeue();

                    // Detect tight loops: same tool+args 3 times in recent window.
                    if (recentToolKeys.Count(k => k == toolKey) >= 3)
                    {
                        ConsoleUi.WriteInfo($"tool loop detected on {name}; requesting final answer");
                        await ForceFinalAnswerAsync(ct, toolsExecutedThisTurn, userText).ConfigureAwait(false);
                        return;
                    }

                    // Session-level dedupe: reuse previous evidence card for identical tool+args.
                    string result;
                    if ((_config.Memory?.DedupeTools ?? true) &&
                        _toolDeduper.TryGet(name, argsJson, out var prev, out var hits) &&
                        hits >= 1 &&
                        !name.StartsWith("memory_", StringComparison.Ordinal))
                    {
                        ConsoleUi.WriteInfo($"tool {name} (deduped x{hits + 1})");
                        result = prev + "\n[deduped: identical tool+args reused from earlier in this session]";
                        toolsExecutedThisTurn++;
                        _toolDeduper.Put(name, argsJson, prev);
                        _log.Write(new { type = "tool_dedupe", tool = name, hits });
                        _messages.Add(new ChatMessage
                        {
                            Role = "tool",
                            ToolCallId = call.Id,
                            Name = name,
                            Content = Truncate(result, 8000)
                        });
                        continue;
                    }

                    JsonElement argsEl;
                    try
                    {
                        using var doc = JsonDocument.Parse(argsJson);
                        argsEl = doc.RootElement.Clone();
                    }
                    catch
                    {
                        argsEl = JsonDocument.Parse("{}").RootElement.Clone();
                    }

                    ConsoleUi.WriteInfo($"tool {name}");
                    var mcpResult = await _mcp.TryInvokeMcpToolAsync(name, argsEl, ct).ConfigureAwait(false);
                    if (mcpResult is not null)
                    {
                        result = mcpResult;
                    }
                    else
                    {
                        result = await BuiltinTools.InvokeAsync(name, argsEl, ctx, ct).ConfigureAwait(false);
                    }

                    toolsExecutedThisTurn++;

                    // Immediate tool evidence folding (effect-oriented memory).
                    result = _memory.FoldToolResult(name, argsJson, result);
                    _toolDeduper.Put(name, argsJson, result);

                    // Reload tools if MCP config changed mid-turn
                    if (name is "mcp_install_github" or "mcp_remove_server" or "mcp_set_enabled")
                    {
                        tools = GetAllTools();
                    }

                    _log.Write(new { type = "tool", tool = name, summary = result.Length > 200 ? result[..200] : result });
                    _messages.Add(new ChatMessage
                    {
                        Role = "tool",
                        ToolCallId = call.Id,
                        Name = name,
                        Content = Truncate(result, 8000)
                    });
                }

                continue;
            }

            var text = ContentToString(message.Content);
            // Some models return empty content with finish_reason=stop after tools; force a summary.
            if (string.IsNullOrWhiteSpace(text) && toolsExecutedThisTurn > 0)
            {
                await ForceFinalAnswerAsync(ct, toolsExecutedThisTurn, userText).ConfigureAwait(false);
                return;
            }

            _messages.Add(new ChatMessage { Role = "assistant", Content = text });
            ConsoleUi.WriteAssistant(string.IsNullOrWhiteSpace(text) ? "(empty response)" : text);
            // Best-effort durable fact extraction after a completed turn.
            _ = _memory.ExtractFactsFromTurnAsync(userText, text, ct);
            return;
        }

        // Extreme safety only: force a final summary instead of looping forever.
        ConsoleUi.WriteInfo($"internal tool safety limit ({maxRounds}); requesting final answer");
        await ForceFinalAnswerAsync(ct, toolsExecutedThisTurn, userText).ConfigureAwait(false);
    }

    private async Task ForceFinalAnswerAsync(CancellationToken ct, int toolsExecutedThisTurn, string userText = "")
    {
        _messages.Add(new ChatMessage
        {
            Role = "user",
            Content =
                "Stop calling tools now. Using only the tool results already available above, " +
                "write your final answer to the user in their language. " +
                "Summarize findings, conclusions, and next steps. " +
                (toolsExecutedThisTurn > 0
                    ? $"You already ran {toolsExecutedThisTurn} tool call(s)."
                    : "If evidence is insufficient, say what is missing.")
        });

        try
        {
            var response = await _chat.CompleteAsync(_config, _messages, new List<ToolDefinition>(), ct, allowTools: false)
                .ConfigureAwait(false);
            var message = response.Choices?.FirstOrDefault()?.Message;
            var text = ContentToString(message?.Content);
            if (string.IsNullOrWhiteSpace(text))
            {
                ConsoleUi.WriteError(
                    "Model kept using tools too long and returned no final text. " +
                    "Try a narrower question.");
                return;
            }

            _messages.Add(new ChatMessage { Role = "assistant", Content = text });
            ConsoleUi.WriteAssistant(text);
            if (!string.IsNullOrWhiteSpace(userText))
            {
                _ = _memory.ExtractFactsFromTurnAsync(userText, text, ct);
            }
        }
        catch (Exception ex)
        {
            ConsoleUi.WriteError(
                "Forcing final answer failed: " + ex.Message +
                "\nTry a narrower question or /clear the chat.");
        }
    }

    private static string ContentToString(object? content)
    {
        if (content is null) return "";
        if (content is string s) return s;
        if (content is JsonElement je)
        {
            return je.ValueKind == JsonValueKind.String ? (je.GetString() ?? "") : je.GetRawText();
        }
        return content.ToString() ?? "";
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + $"\n...[truncated {text.Length - max} chars]";

    private static string Redact(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "(empty)";
        if (key.Length <= 8) return "********";
        return key[..4] + "..." + key[^4..];
    }

    public async ValueTask DisposeAsync()
    {
        await _mcp.DisposeAsync().ConfigureAwait(false);
    }
}
