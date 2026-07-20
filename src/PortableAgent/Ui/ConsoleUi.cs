using PortableAgent.Core;

namespace PortableAgent.Ui;

public static class ConsoleUi
{
    public static void WriteInfo(string text) => WriteColor(text, ConsoleColor.DarkGray);
    public static void WriteError(string text)
    {
        Console.WriteLine();
        WriteColor("error\n" + text, ConsoleColor.Red);
        Console.WriteLine();
    }

    public static void WriteAssistant(string text)
    {
        Console.WriteLine();
        Console.WriteLine("assistant");
        Console.WriteLine(text.TrimEnd());
        Console.WriteLine();
    }

    public static void WriteBanner(AgentPaths paths, AgentConfig config, int skills, int mcpServers, int mcpTools)
    {
        Console.WriteLine();
        Console.WriteLine($"Portable Agent PRO  {config.Model}");
        Console.WriteLine($"root {paths.Root}");
        Console.WriteLine($"skills {skills}  mcp_servers {mcpServers}  mcp_tools {mcpTools}");
        Console.WriteLine("/help for commands  /mcp for MCP  /exit to quit");
        if (string.IsNullOrWhiteSpace(config.ApiKey) &&
            !config.BaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase) &&
            !config.BaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine();
            WriteColor("API key is empty. Run configure mode or edit config\\settings.json.", ConsoleColor.Yellow);
        }
        Console.WriteLine();
    }

    public static string ReadLine(string prompt = "user > ")
    {
        Console.Write(prompt);
        return Console.ReadLine() ?? "";
    }

    public static string Ask(string question, string? defaultValue)
    {
        Console.WriteLine();
        Console.WriteLine("question");
        Console.WriteLine(question);
        if (!string.IsNullOrWhiteSpace(defaultValue))
        {
            Console.WriteLine("default: " + defaultValue);
        }
        var answer = ReadLine("user > ");
        if (string.IsNullOrWhiteSpace(answer) && defaultValue is not null) return defaultValue;
        return answer;
    }

    public static string Clarify(string question, IReadOnlyList<string> choices, string? defaultValue)
    {
        Console.WriteLine();
        Console.WriteLine("question");
        Console.WriteLine(question);
        for (var i = 0; i < choices.Count; i++)
        {
            Console.WriteLine($"  {i + 1}. {choices[i]}");
        }
        if (!string.IsNullOrWhiteSpace(defaultValue))
        {
            Console.WriteLine("default: " + defaultValue);
        }

        var answer = ReadLine("choice > ");
        if (int.TryParse(answer, out var n) && n >= 1 && n <= choices.Count) return choices[n - 1];
        if (!string.IsNullOrWhiteSpace(answer)) return answer;
        if (!string.IsNullOrWhiteSpace(defaultValue)) return defaultValue!;
        return choices.Count > 0 ? choices[0] : "";
    }

    public static bool Confirm(string action, string? reason, bool defaultValue)
    {
        Console.WriteLine();
        WriteColor("question", ConsoleColor.Yellow);
        Console.WriteLine();
        Console.WriteLine("Confirm: " + action);
        if (!string.IsNullOrWhiteSpace(reason)) Console.WriteLine("Reason: " + reason);
        var suffix = defaultValue ? "Y/n" : "y/N";
        Console.WriteLine("default: " + suffix);
        var answer = ReadLine("approve > ").Trim();
        if (string.IsNullOrWhiteSpace(answer)) return defaultValue;
        return answer.Equals("y", StringComparison.OrdinalIgnoreCase) ||
               answer.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteColor(string text, ConsoleColor color)
    {
        var old = Console.ForegroundColor;
        Console.ForegroundColor = color;
        Console.WriteLine(text);
        Console.ForegroundColor = old;
    }
}
