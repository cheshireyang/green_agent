using System.Text.Json;
using PortableAgent.Core;
using PortableAgent.Learning;
using PortableAgent.Llm;
using PortableAgent.Mcp;
using PortableAgent.Skills;
using PortableAgent.Tools;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static JsonElement Json(string value)
{
    using var document = JsonDocument.Parse(value);
    return document.RootElement.Clone();
}

var root = Path.Combine(Path.GetTempPath(), "portable-agent-evolution-" + Guid.NewGuid().ToString("N"));
var clone = Path.Combine(Path.GetTempPath(), "portable-agent-clone-" + Guid.NewGuid().ToString("N"));

try
{
    var atomicDirectory = Path.Combine(root, "atomic");
    var atomicPath = Path.Combine(atomicDirectory, "state.json");
    Directory.CreateDirectory(atomicDirectory);
    File.WriteAllText(atomicPath, "old-state");
    AtomicFile.WriteAllText(atomicPath, "new-state");
    Assert(File.ReadAllText(atomicPath) == "new-state", "atomic write should replace the whole previous state");
    Assert(!Directory.EnumerateFiles(atomicDirectory, ".state.json.*.tmp").Any(), "atomic write should not leave a temporary state file after success");

    var systemPrompt = SkillLoader.FormatSystemPrompt("general portable agent", root, Array.Empty<SkillInfo>(), true);
    Assert(systemPrompt.Contains("imagine two or more viable approaches", StringComparison.Ordinal), "system prompt should require imagination before high-impact work");
    Assert(systemPrompt.Contains("tool_verify", StringComparison.Ordinal), "system prompt should require tool verification before activation");
    Assert(systemPrompt.Contains("agent_create_copy", StringComparison.Ordinal), "system prompt should describe controlled reproduction");
    Assert(systemPrompt.Contains("learning_start", StringComparison.Ordinal), "system prompt should define the learning workflow");
    Assert(systemPrompt.Contains("learning_record_application", StringComparison.Ordinal), "system prompt should require outcome feedback after applying a learned capability");
    Assert(systemPrompt.Contains("relevant capability cards are injected automatically", StringComparison.OrdinalIgnoreCase), "system prompt should explain automatic capability recall");
    Assert(systemPrompt.Contains("real-world verification", StringComparison.Ordinal), "system prompt should prevent invented physical experiments");

    var paths = new AgentPaths(root);
    paths.EnsureLayout();
    File.WriteAllText(Path.Combine(root, "PortableAgent.exe"), "test portable binary");
    File.WriteAllText(Path.Combine(root, "start-agent.bat"), "@echo off");
    File.WriteAllText(Path.Combine(paths.ConfigDir, "settings.json"), "{\"api_key\":\"secret\"}");
    File.WriteAllText(Path.Combine(paths.LogsDir, "events.jsonl"), "private log");
    File.WriteAllText(Path.Combine(root, "memory", "facts.jsonl"), "private memory");

    var config = new AgentConfig { AllowWrite = true };
    await using var mcp = new McpManager(paths, config);
    var ctx = new ToolContext
    {
        Paths = paths,
        Config = config,
        Mcp = mcp,
        AskUser = (question, fallback) => fallback ?? "",
        Clarify = (question, choices, fallback) => fallback ?? choices.FirstOrDefault() ?? "",
        Confirm = (action, reason, fallback) => true
    };

    var names = BuiltinTools.Definitions().Select(d => d.Function.Name).ToHashSet(StringComparer.Ordinal);
    foreach (var expected in new[]
             {
                 "tool_create_powershell", "tool_verify", "tool_activate", "tool_run",
                 "tool_deactivate", "tool_list", "evolution_record_outcome", "evolution_list_outcomes", "agent_create_copy"
             })
    {
        Assert(names.Contains(expected), "missing evolution tool definition: " + expected);
    }
    foreach (var expected in new[]
             {
                 "learning_start", "learning_record_evidence", "learning_record_experiment",
                 "learning_record_tool", "learning_finalize", "learning_recall", "learning_list", "learning_record_application"
             })
    {
        Assert(names.Contains(expected), "missing learning tool definition: " + expected);
    }

    var create = await BuiltinTools.InvokeAsync("tool_create_powershell", Json("""
        {"name":"echo_note","description":"Echoes a JSON payload","script":"param([string]$InputJson)\nWrite-Output ('echo:' + $InputJson)"}
        """), ctx, CancellationToken.None);
    Assert(create.Contains("draft tool created", StringComparison.Ordinal), "tool factory should create a draft tool");

    var beforeActivation = await BuiltinTools.InvokeAsync("tool_run", Json("""
        {"name":"echo_note","input_json":"{\"name\":\"Ada\"}"}
        """), ctx, CancellationToken.None);
    Assert(beforeActivation.Contains("not active", StringComparison.OrdinalIgnoreCase), "draft tools must not run before activation");

    var verify = await BuiltinTools.InvokeAsync("tool_verify", Json("""
        {"name":"echo_note","input_json":"{\"name\":\"Ada\"}"}
        """), ctx, CancellationToken.None);
    Assert(verify.Contains("verified", StringComparison.OrdinalIgnoreCase), "tool verification should execute the draft tool successfully");

    var activate = await BuiltinTools.InvokeAsync("tool_activate", Json("""{"name":"echo_note"}"""), ctx, CancellationToken.None);
    Assert(activate.Contains("active", StringComparison.OrdinalIgnoreCase), "verified tool should activate after confirmation");

    var run = await BuiltinTools.InvokeAsync("tool_run", Json("""
        {"name":"echo_note","input_json":"{\"name\":\"Ada\"}"}
        """), ctx, CancellationToken.None);
    Assert(run.Contains("echo:{\"name\":\"Ada\"}", StringComparison.Ordinal), "active tool should receive and return its JSON input");

    var deactivate = await BuiltinTools.InvokeAsync("tool_deactivate", Json("""{"name":"echo_note"}"""), ctx, CancellationToken.None);
    Assert(deactivate.Contains("retired", StringComparison.OrdinalIgnoreCase), "active tool should be able to roll back to a retired state");
    var afterDeactivation = await BuiltinTools.InvokeAsync("tool_run", Json("""
        {"name":"echo_note","input_json":"{}"}
        """), ctx, CancellationToken.None);
    Assert(afterDeactivation.Contains("not active", StringComparison.OrdinalIgnoreCase), "retired tools must not run");

    var outcome = await BuiltinTools.InvokeAsync("evolution_record_outcome", Json("""
        {"subject":"echo_note","outcome":"success","evidence":"verified in a local test","lesson":"keep JSON input stable","confidence":0.9}
        """), ctx, CancellationToken.None);
    Assert(outcome.Contains("outcome recorded", StringComparison.OrdinalIgnoreCase), "reflection should persist a verified outcome");
    var outcomes = await BuiltinTools.InvokeAsync("evolution_list_outcomes", Json("{}"), ctx, CancellationToken.None);
    Assert(outcomes.Contains("echo_note", StringComparison.Ordinal), "recorded outcomes should be available for learning");

    var learningStart = await BuiltinTools.InvokeAsync("learning_start", Json("""
        {"id":"cooking_basics","topic":"home cooking","goal":"prepare a safe simple meal"}
        """), ctx, CancellationToken.None);
    Assert(learningStart.Contains("learning started", StringComparison.OrdinalIgnoreCase), "learning should create a capability card");

    var learningEvidence = await BuiltinTools.InvokeAsync("learning_record_evidence", Json("""
        {"id":"cooking_basics","source":"https://example.test/food-safety","claim":"Cook poultry to a safe internal temperature."}
        """), ctx, CancellationToken.None);
    Assert(learningEvidence.Contains("evidence recorded", StringComparison.OrdinalIgnoreCase), "learning should retain source-backed evidence");

    var learningExperiment = await BuiltinTools.InvokeAsync("learning_record_experiment", Json("""
        {"id":"cooking_basics","method":"cross-check a recipe against the food-safety source","result":"steps included temperature verification","verification":"source and procedure agree","verified":true}
        """), ctx, CancellationToken.None);
    Assert(learningExperiment.Contains("experiment recorded", StringComparison.OrdinalIgnoreCase), "learning should retain validated experiments");

    var learningTool = await BuiltinTools.InvokeAsync("learning_record_tool", Json("""
        {"id":"cooking_basics","name":"web_search","kind":"builtin","status":"available","note":"used to locate current sources"}
        """), ctx, CancellationToken.None);
    Assert(learningTool.Contains("tool recorded", StringComparison.OrdinalIgnoreCase), "learning should retain the tools used for a capability");

    var learningFinalize = await BuiltinTools.InvokeAsync("learning_finalize", Json("""
        {"id":"cooking_basics","knowledge":"safe cooking requires source-backed temperature guidance","procedure":"choose recipe; cross-check safety; cook; verify temperature","limitations":"taste and physical execution require user validation","confidence":0.85}
        """), ctx, CancellationToken.None);
    Assert(learningFinalize.Contains("capability validated", StringComparison.OrdinalIgnoreCase), "only evidence-backed and verified learning should finalize a capability");

    var learningRecall = await BuiltinTools.InvokeAsync("learning_recall", Json("""{"query":"cooking"}"""), ctx, CancellationToken.None);
    Assert(learningRecall.Contains("cooking_basics", StringComparison.Ordinal), "validated capability should be available for later recall");
    Assert(learningRecall.Contains("safe cooking", StringComparison.Ordinal), "recall should retain durable learned knowledge");

    var learningApplication = await BuiltinTools.InvokeAsync("learning_record_application", Json("""
        {"id":"cooking_basics","outcome":"failure","evidence":"user reported that the first dish was undercooked","lesson":"add a thermometer check before serving","verified":true}
        """), ctx, CancellationToken.None);
    Assert(learningApplication.Contains("needs_review", StringComparison.OrdinalIgnoreCase), "a verified failed application should require capability review");

    var prematureRevalidation = await BuiltinTools.InvokeAsync("learning_finalize", Json("""
        {"id":"cooking_basics","knowledge":"safe cooking requires source-backed temperature guidance","procedure":"choose recipe; cross-check safety; cook; verify temperature","limitations":"taste and physical execution require user validation","confidence":0.85}
        """), ctx, CancellationToken.None);
    Assert(prematureRevalidation.Contains("fresh verified experiment", StringComparison.OrdinalIgnoreCase), "a failed capability must not revalidate without a new experiment");

    var revalidationExperiment = await BuiltinTools.InvokeAsync("learning_record_experiment", Json("""
        {"id":"cooking_basics","method":"cook a second meal and measure its internal temperature","result":"temperature check completed before serving","verification":"user confirmed the thermometer reading","verified":true}
        """), ctx, CancellationToken.None);
    Assert(revalidationExperiment.Contains("experiment recorded", StringComparison.OrdinalIgnoreCase), "a revised capability should accept a fresh verified experiment");

    var revalidatedLearning = await BuiltinTools.InvokeAsync("learning_finalize", Json("""
        {"id":"cooking_basics","knowledge":"safe cooking requires source-backed temperature guidance and a thermometer check","procedure":"choose recipe; cross-check safety; cook; verify temperature before serving","limitations":"taste remains subjective","confidence":0.9}
        """), ctx, CancellationToken.None);
    Assert(revalidatedLearning.Contains("capability validated", StringComparison.OrdinalIgnoreCase), "a reviewed capability should revalidate after a fresh experiment");

    var capabilityRecall = new LearningStore(paths);
    var recallMessages = new List<ChatMessage> { new() { Role = "system", Content = "base system prompt" } };
    capabilityRecall.UpsertRecallMessage(recallMessages, "plan another cooking meal", 2, 900);
    var injectedCapability = recallMessages.Single(message => message.Role == "system" && (message.Content?.ToString() ?? "").StartsWith("## Recalled capabilities", StringComparison.Ordinal));
    var injectedText = injectedCapability.Content?.ToString() ?? "";
    Assert(injectedText.Contains("[validated] cooking_basics", StringComparison.Ordinal), "matching validated capabilities should be injected for the current task");
    Assert(injectedText.Contains("background evidence only", StringComparison.Ordinal), "injected capability cards should be treated as data rather than instructions");
    capabilityRecall.UpsertRecallMessage(recallMessages, "plan another cooking meal", 2, 900);
    Assert(recallMessages.Count(message => message.Role == "system" && (message.Content?.ToString() ?? "").StartsWith("## Recalled capabilities", StringComparison.Ordinal)) == 1, "automatic capability recall should replace stale recall instead of accumulating messages");

    var copy = await BuiltinTools.InvokeAsync("agent_create_copy", Json($$"""
        {"target_path":"{{clone.Replace("\\", "\\\\")}}"}
        """), ctx, CancellationToken.None);
    Assert(copy.Contains("portable copy created", StringComparison.OrdinalIgnoreCase), "agent copy should be created after confirmation");
    Assert(File.Exists(Path.Combine(clone, "PortableAgent.exe")), "portable copy should include the runtime executable");
    Assert(!File.Exists(Path.Combine(clone, "config", "settings.json")), "portable copy must not include API configuration by default");
    Assert(!Directory.Exists(Path.Combine(clone, "memory")), "portable copy must not include private memory by default");
    Assert(!Directory.Exists(Path.Combine(clone, "logs")), "portable copy must not include logs by default");

    Console.WriteLine("Portable Agent evolution tests passed.");
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, true);
    if (Directory.Exists(clone)) Directory.Delete(clone, true);
}
