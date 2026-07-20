using System.Text.Json;
using System.Text.RegularExpressions;
using PortableAgent.Llm;

namespace PortableAgent.Memory;

/// <summary>
/// Lightweight token estimate without external tiktoken dependency.
/// CJK ~1 token/char, latin ~1 token/4 chars, code/JSON denser.
/// </summary>
public static class TokenEstimator
{
    public static int EstimateText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var cjk = 0;
        var other = 0;
        foreach (var ch in text)
        {
            if (ch >= 0x4E00 && ch <= 0x9FFF) cjk++;
            else if (ch >= 0x3400 && ch <= 0x4DBF) cjk++;
            else if (ch >= 0xF900 && ch <= 0xFAFF) cjk++;
            else if (!char.IsWhiteSpace(ch)) other++;
        }
        // whitespace negligible
        return cjk + (int)Math.Ceiling(other / 4.0) + 2;
    }

    public static int EstimateMessages(IReadOnlyList<ChatMessage> messages)
    {
        var total = 0;
        foreach (var m in messages)
        {
            total += 4; // role framing
            total += EstimateText(m.Role);
            total += EstimateContent(m.Content);
            if (m.ToolCalls is { Count: > 0 })
            {
                foreach (var tc in m.ToolCalls)
                {
                    total += EstimateText(tc.Function?.Name);
                    total += EstimateText(tc.Function?.Arguments);
                    total += 8;
                }
            }
            total += EstimateText(m.Name);
            total += EstimateText(m.ToolCallId);
        }
        return total;
    }

    private static int EstimateContent(object? content)
    {
        if (content is null) return 0;
        if (content is string s) return EstimateText(s);
        if (content is JsonElement je)
        {
            return je.ValueKind == JsonValueKind.String
                ? EstimateText(je.GetString())
                : EstimateText(je.GetRawText());
        }
        return EstimateText(content.ToString());
    }

    /// <summary>Convert char budget to approximate token budget and vice versa for mixed text.</summary>
    public static int CharsToTokens(int chars) => Math.Max(1, (int)(chars * 0.55));

    public static bool OverBudget(IReadOnlyList<ChatMessage> messages, int charBudget)
    {
        var tokenBudget = CharsToTokens(charBudget);
        var tokens = EstimateMessages(messages);
        // also soft-check chars for pathological ASCII dumps
        var chars = ContextCompressor.EstimateChars(messages);
        return tokens > tokenBudget || chars > charBudget;
    }
}
