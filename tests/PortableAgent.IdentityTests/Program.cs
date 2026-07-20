using System.Text.Json;
using PortableAgent.Core;
using PortableAgent.Skills;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

var config = new AgentConfig();
Assert(config.SystemNote.Contains("通用", StringComparison.Ordinal),
    "default identity should describe a general-purpose agent");
Assert(!config.SystemNote.Contains("排障", StringComparison.Ordinal),
    "default identity should not define the agent as troubleshooting-only");

var prompt = SkillLoader.FormatSystemPrompt(config.SystemNote, "C:\\agent", Array.Empty<SkillInfo>(), true);
Assert(prompt.Contains("general user tasks", StringComparison.Ordinal),
    "system prompt should support general user tasks");
Assert(!prompt.Contains("Troubleshoot in small steps", StringComparison.Ordinal),
    "system prompt should not constrain the agent to troubleshooting");

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var templatePath = Path.Combine(root, "assets", "config", "settings.json.example");
var template = JsonDocument.Parse(File.ReadAllText(templatePath));
var templateNote = template.RootElement.GetProperty("system_note").GetString() ?? "";
Assert(templateNote.Contains("通用", StringComparison.Ordinal),
    "release configuration template should describe a general-purpose agent");
Assert(!templateNote.Contains("排障", StringComparison.Ordinal),
    "release configuration template should not define the agent as troubleshooting-only");

foreach (var sourceFile in new[]
         {
             Path.Combine(root, "src", "PortableAgent", "Memory", "ContextCompressor.cs"),
             Path.Combine(root, "src", "PortableAgent", "Memory", "MemoryOrchestrator.cs")
         })
{
    var source = File.ReadAllText(sourceFile);
    Assert(!source.Contains("portable Windows troubleshooting agent", StringComparison.Ordinal),
        $"{Path.GetFileName(sourceFile)} should keep the memory subsystem product-neutral");
}

Console.WriteLine("Portable Agent identity tests passed.");
