using System.Text;
using System.Text.Json;
using PortableAgent.Core;
using PortableAgent.Llm;
using PortableAgent.Ui;

namespace PortableAgent.Memory;

public sealed class CompressionResult
{
    public bool Compressed { get; init; }
    public string Strategy { get; init; } = "";
    public int CharsBefore { get; init; }
    public int CharsAfter { get; init; }
    public int MessagesBefore { get; init; }
    public int MessagesAfter { get; init; }
    public string Detail { get; init; } = "";
}

public sealed class ContextCompressor
{
    private readonly AgentConfig _config;
    private readonly MemorySettings _settings;
    private readonly ChatClient _chat;
    private readonly LongTermMemoryStore _longTerm;
    private readonly FactStore _facts;
    private readonly EpisodeStore _episodes;
    private readonly EventLogger? _log;

    public ContextCompressor(
        AgentConfig config,
        ChatClient chat,
        LongTermMemoryStore longTerm,
        FactStore facts,
        EpisodeStore episodes,
        EventLogger? log = null)
    {
        _config = config;
        _settings = config.Memory ?? new MemorySettings();
        _chat = chat;
        _longTerm = longTerm;
        _facts = facts;
        _episodes = episodes;
        _log = log;
    }

    public static int EstimateChars(IReadOnlyList<ChatMessage> messages)
    {
        var total = 0;
        foreach (var m in messages)
        {
            total += (m.Role?.Length ?? 0) + 8;
            total += ContentLen(m.Content);
            if (m.ToolCalls is { Count: > 0 })
            {
                foreach (var tc in m.ToolCalls)
                    total += (tc.Function?.Name?.Length ?? 0) + (tc.Function?.Arguments?.Length ?? 0) + 32;
            }
        }
        return total;
    }

    private static int ContentLen(object? content)
    {
        if (content is null) return 0;
        if (content is string s) return s.Length;
        if (content is JsonElement je) return je.GetRawText().Length;
        return content.ToString()?.Length ?? 0;
    }

    private static string ContentStr(object? content)
    {
        if (content is null) return "";
        if (content is string s) return s;
        if (content is JsonElement je)
            return je.ValueKind == JsonValueKind.String ? (je.GetString() ?? "") : je.GetRawText();
        return content.ToString() ?? "";
    }

    public async Task<CompressionResult> MaybeCompressAsync(List<ChatMessage> messages, CancellationToken ct, bool force = false)
    {
        if (!_settings.Enabled || messages.Count <= 2)
            return new CompressionResult { Compressed = false, Strategy = "none", Detail = "disabled or too short" };

        var beforeChars = EstimateChars(messages);
        var beforeCount = messages.Count;
        var strategy = _settings.NormalizedStrategy();
        var budget = Math.Max(8_000, _settings.ContextCharBudget);
        var detail = new StringBuilder();
        var changed = false;

        // Phase A: fold bulky tool results outside recent open window.
        if (_settings.CompactToolResults)
        {
            var keepMsgs = Math.Max(6, _settings.KeepRecentMessages);
            if (CompactOldToolResults(messages, keepMsgs, _settings.ToolResultKeepChars))
            {
                changed = true;
                detail.Append("tool-compact; ");
            }
        }

        var overBudget = force
                         || CountTurns(messages) > _settings.KeepRecentTurns + 4
                         || (_settings.UseTokenEstimate
                             ? TokenEstimator.OverBudget(messages, budget)
                             : EstimateChars(messages) > budget);
        if (!overBudget)
        {
            return Finish(changed, strategy, beforeChars, beforeCount, messages, detail, force ? "forced-check" : "within budget");
        }

        switch (strategy)
        {
            case "sliding":
                if (ApplyTurnWindow(messages, _settings.KeepRecentTurns, extractiveOnly: true))
                {
                    changed = true;
                    detail.Append("turn-sliding; ");
                }
                break;

            case "summarize":
                if (await ApplyTurnSummarizeAsync(messages, _settings.KeepRecentTurns, true, ct).ConfigureAwait(false))
                {
                    changed = true;
                    detail.Append("turn-summarize; ");
                }
                else if (ApplyTurnWindow(messages, _settings.KeepRecentTurns, extractiveOnly: true))
                {
                    changed = true;
                    detail.Append("summarize-fallback; ");
                }
                break;

            case "hybrid":
                if (CountTurns(messages) > _settings.KeepRecentTurns * 3 &&
                    ApplyTurnWindow(messages, _settings.KeepRecentTurns * 2, extractiveOnly: true))
                {
                    changed = true;
                    detail.Append("hybrid-pre-slide; ");
                }
                var hybridOver = _settings.UseTokenEstimate
                    ? TokenEstimator.OverBudget(messages, budget)
                    : EstimateChars(messages) > budget;
                if (hybridOver)
                {
                    if (_settings.SummarizeWithLlm &&
                        await ApplyTurnSummarizeAsync(messages, _settings.KeepRecentTurns, true, ct).ConfigureAwait(false))
                    {
                        changed = true;
                        detail.Append("hybrid-llm; ");
                    }
                    else if (ApplyTurnWindow(messages, _settings.KeepRecentTurns, extractiveOnly: true))
                    {
                        changed = true;
                        detail.Append("hybrid-slide; ");
                    }
                }
                break;

            default: // layered
                // 1) Ensure older completed tool chains are evidence-sized.
                if (CompactOldToolResults(messages, Math.Max(4, _settings.KeepRecentMessages / 2), Math.Min(600, _settings.ToolResultKeepChars)))
                {
                    changed = true;
                    detail.Append("layered-tool; ");
                }

                // 2) LLM turn digest + fact/episode extraction when still large.
                var stillOver = force
                                || CountTurns(messages) > _settings.KeepRecentTurns + 1
                                || (_settings.UseTokenEstimate
                                    ? TokenEstimator.OverBudget(messages, budget)
                                    : EstimateChars(messages) > budget);
                if (stillOver)
                {
                    if (_settings.SummarizeWithLlm &&
                        await ApplyTurnSummarizeAsync(messages, _settings.KeepRecentTurns, true, ct).ConfigureAwait(false))
                    {
                        changed = true;
                        detail.Append("layered-llm-digest; ");
                    }
                    else if (ApplyTurnWindow(messages, _settings.KeepRecentTurns, extractiveOnly: true))
                    {
                        changed = true;
                        detail.Append("layered-extractive; ");
                    }
                }
                break;
        }

        var tok = TokenEstimator.EstimateMessages(messages);
        if (changed) detail.Append($" tokens~{tok};");
        return Finish(changed, strategy, beforeChars, beforeCount, messages, detail, "");
    }

    private CompressionResult Finish(bool changed, string strategy, int beforeChars, int beforeCount, List<ChatMessage> messages, StringBuilder detail, string suffix)
    {
        var afterChars = EstimateChars(messages);
        var result = new CompressionResult
        {
            Compressed = changed,
            Strategy = strategy,
            CharsBefore = beforeChars,
            CharsAfter = afterChars,
            MessagesBefore = beforeCount,
            MessagesAfter = messages.Count,
            Detail = (detail + suffix).Trim().TrimEnd(';')
        };
        if (changed)
        {
            ConsoleUi.WriteInfo(
                $"memory compress [{result.Strategy}] {result.MessagesBefore}->{result.MessagesAfter} msgs, {result.CharsBefore}->{result.CharsAfter} chars");
            _log?.Write(new
            {
                type = "memory_compress",
                strategy = result.Strategy,
                chars_before = result.CharsBefore,
                chars_after = result.CharsAfter,
                messages_before = result.MessagesBefore,
                messages_after = result.MessagesAfter,
                detail = result.Detail
            });
        }
        return result;
    }

    private static int CountSystemPrefix(List<ChatMessage> messages)
    {
        var n = 0;
        foreach (var m in messages)
        {
            if (m.Role == "system") n++;
            else break;
        }
        return n;
    }

    /// <summary>A turn starts at each user message and includes following assistant/tool until next user.</summary>
    public static List<List<ChatMessage>> SplitTurns(List<ChatMessage> messages)
    {
        var sys = CountSystemPrefix(messages);
        var turns = new List<List<ChatMessage>>();
        List<ChatMessage>? cur = null;
        for (var i = sys; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m.Role == "user")
            {
                cur = new List<ChatMessage> { m };
                turns.Add(cur);
            }
            else
            {
                if (cur is null)
                {
                    cur = new List<ChatMessage>();
                    turns.Add(cur);
                }
                cur.Add(m);
            }
        }
        return turns;
    }

    public static int CountTurns(List<ChatMessage> messages) => SplitTurns(messages).Count;

    private static bool CompactOldToolResults(List<ChatMessage> messages, int keepRecentMessages, int keepChars)
    {
        keepChars = Math.Max(200, keepChars);
        var start = CountSystemPrefix(messages);
        var compactUntil = Math.Max(start, messages.Count - keepRecentMessages);
        var changed = false;
        for (var i = start; i < compactUntil; i++)
        {
            var m = messages[i];
            if (m.Role != "tool") continue;
            var text = ContentStr(m.Content);
            if (text.StartsWith("[tool_evidence]", StringComparison.Ordinal) || text.Length <= keepChars) continue;
            m.Content = text[..keepChars] + $"\n...[compressed tool result, original {text.Length} chars]";
            changed = true;
        }
        return changed;
    }

    private bool ApplyTurnWindow(List<ChatMessage> messages, int keepRecentTurns, bool extractiveOnly)
    {
        keepRecentTurns = Math.Max(1, keepRecentTurns);
        var sysCount = CountSystemPrefix(messages);
        var turns = SplitTurns(messages);
        if (turns.Count <= keepRecentTurns) return false;

        var oldTurns = turns.Take(turns.Count - keepRecentTurns).SelectMany(t => t).ToList();
        var recent = turns.Skip(turns.Count - keepRecentTurns).SelectMany(t => t).ToList();
        var summary = BuildExtractiveSummary(oldTurns);
        if (_settings.CompressionQualityGate)
        {
            var required = CompressionQuality.ExtractEntities(oldTurns);
            (summary, _, _) = CompressionQuality.Enforce(summary, required);
        }

        messages.RemoveRange(sysCount, messages.Count - sysCount);
        messages.Insert(sysCount, new ChatMessage
        {
            Role = "system",
            Content = "[Compressed earlier turns — extractive]\n" + summary
        });
        messages.AddRange(recent);
        return true;
    }

    private async Task<bool> ApplyTurnSummarizeAsync(List<ChatMessage> messages, int keepRecentTurns, bool useLlm, CancellationToken ct)
    {
        keepRecentTurns = Math.Max(1, keepRecentTurns);
        var sysCount = CountSystemPrefix(messages);
        var turns = SplitTurns(messages);
        if (turns.Count <= keepRecentTurns) return false;

        var oldTurns = turns.Take(turns.Count - keepRecentTurns).SelectMany(t => t).ToList();
        var recent = turns.Skip(turns.Count - keepRecentTurns).SelectMany(t => t).ToList();

        string summary;
        List<MemoryFact> facts = new();
        MemoryEpisode? episode = null;

        if (useLlm && _settings.SummarizeWithLlm && !string.IsNullOrWhiteSpace(_config.ApiKey))
        {
            try
            {
                (summary, facts, episode) = await SummarizeLayeredWithLlmAsync(oldTurns, ct).ConfigureAwait(false);
            }
            catch
            {
                summary = BuildExtractiveSummary(oldTurns);
            }
        }
        else
        {
            summary = BuildExtractiveSummary(oldTurns);
        }

        if (string.IsNullOrWhiteSpace(summary))
            summary = BuildExtractiveSummary(oldTurns);

        // Quality gate: restore critical entities dropped by LLM summary.
        if (_settings.CompressionQualityGate)
        {
            var required = CompressionQuality.ExtractEntities(oldTurns);
            var (patched, didPatch, report) = CompressionQuality.Enforce(summary, required);
            summary = patched;
            if (didPatch)
            {
                // keep report in summary footer already; no throw
                _ = report;
            }
        }

        messages.RemoveRange(sysCount, messages.Count - sysCount);
        messages.Insert(sysCount, new ChatMessage
        {
            Role = "system",
            Content = "[Compressed earlier turns — layered digest]\n" + summary.Trim()
        });
        messages.AddRange(recent);

        if (facts.Count > 0) _facts.UpsertMany(facts);
        if (episode is not null)
        {
            // Tag compress-time episode; task linkage may be filled by orchestrator later.
            if (episode.Tags.All(t => !string.Equals(t, "compress", StringComparison.OrdinalIgnoreCase)))
                episode.Tags.Add("compress");
            _episodes.Save(episode);
        }

        if (_settings.PersistLongTerm && _settings.ExtractLongTermOnCompress && facts.Count > 0)
        {
            var bullets = string.Join("\n", facts.Select(f => f.DisplayLine()));
            _longTerm.AppendSection("Facts " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"), bullets);
        }

        return true;
    }

    private async Task<(string summary, List<MemoryFact> facts, MemoryEpisode? episode)> SummarizeLayeredWithLlmAsync(
        List<ChatMessage> oldMessages, CancellationToken ct)
    {
        var transcript = BuildTranscript(oldMessages, 24_000);
        var prompt =
            "You are the memory compressor for a general-purpose portable Windows agent.\n" +
            "Compress the transcript into STRICT JSON with keys:\n" +
            "{\n" +
            "  \"summary\": \"continuity notes: user goals, findings, decisions, open questions, important paths/errors\",\n" +
            "  \"facts\": [ {\"key\":\"snake_case\", \"value\":\"short fact\", \"tags\":[\"t\"], \"confidence\":0.0-1.0} ],\n" +
            "  \"episode\": {\"title\":\"short title\", \"summary\":\"1-2 paragraph episode\", \"tags\":[\"t\"] }\n" +
            "}\n" +
            "Rules: facts must be durable (machine, project paths, API endpoints, user prefs), not ephemeral chat fluff.\n" +
            "confidence < 0.5 if uncertain. JSON only, no markdown fences.\n\n" +
            "TRANSCRIPT:\n" + transcript;

        var req = new List<ChatMessage>
        {
            new() { Role = "system", Content = "Memory compression module. Output JSON only." },
            new() { Role = "user", Content = prompt }
        };

        var resp = await _chat.CompleteAsync(_config, req, new List<ToolDefinition>(), ct, allowTools: false)
            .ConfigureAwait(false);
        var text = StripFence(ContentStr(resp.Choices?.FirstOrDefault()?.Message?.Content));

        var facts = new List<MemoryFact>();
        MemoryEpisode? episode = null;
        string summary;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            summary = root.TryGetProperty("summary", out var s) ? (s.GetString() ?? "") : "";
            if (root.TryGetProperty("facts", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var key = item.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
                    var value = item.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value)) continue;
                    var conf = 0.7;
                    if (item.TryGetProperty("confidence", out var c) && c.TryGetDouble(out var cd)) conf = cd;
                    var tags = new List<string>();
                    if (item.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tg.EnumerateArray())
                            if (t.ValueKind == JsonValueKind.String) tags.Add(t.GetString() ?? "");
                    }
                    facts.Add(new MemoryFact
                    {
                        Key = key,
                        Value = value,
                        Tags = tags,
                        Confidence = conf,
                        Source = "compress_llm"
                    });
                }
            }
            if (root.TryGetProperty("episode", out var ep) && ep.ValueKind == JsonValueKind.Object)
            {
                var title = ep.TryGetProperty("title", out var et) ? et.GetString() ?? "Episode" : "Episode";
                var esum = ep.TryGetProperty("summary", out var es) ? es.GetString() ?? "" : "";
                var etags = new List<string>();
                if (ep.TryGetProperty("tags", out var tg2) && tg2.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in tg2.EnumerateArray())
                        if (t.ValueKind == JsonValueKind.String) etags.Add(t.GetString() ?? "");
                }
                if (!string.IsNullOrWhiteSpace(esum))
                {
                    episode = new MemoryEpisode { Title = title, Summary = esum, Tags = etags };
                }
            }
        }
        catch
        {
            summary = string.IsNullOrWhiteSpace(text) ? BuildExtractiveSummary(oldMessages) : text;
        }

        if (string.IsNullOrWhiteSpace(summary))
            summary = BuildExtractiveSummary(oldMessages);

        return (summary, facts, episode);
    }

    private static string StripFence(string text)
    {
        text = text.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal)) return text;
        var firstNl = text.IndexOf('\n');
        if (firstNl < 0) return text;
        text = text[(firstNl + 1)..];
        var end = text.LastIndexOf("```", StringComparison.Ordinal);
        if (end >= 0) text = text[..end];
        return text.Trim();
    }

    private static string BuildTranscript(List<ChatMessage> messages, int maxChars)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            if (m.Role == "assistant" && m.ToolCalls is { Count: > 0 })
            {
                var names = string.Join(", ", m.ToolCalls.Select(t => t.Function?.Name ?? "?"));
                sb.AppendLine($"assistant: [tool_calls: {names}]");
                continue;
            }
            if (m.Role == "tool")
            {
                sb.AppendLine($"tool({m.Name}): {Truncate(ContentStr(m.Content), 450)}");
                continue;
            }
            sb.AppendLine($"{m.Role}: {Truncate(ContentStr(m.Content), 1200)}");
            if (sb.Length >= maxChars) break;
        }
        var t = sb.ToString();
        return t.Length <= maxChars ? t : t[..maxChars] + "\n...[transcript truncated]";
    }

    private static string BuildExtractiveSummary(List<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Extractive turn digest:");
        foreach (var m in messages)
        {
            if (m.Role == "user")
                sb.AppendLine("- User: " + Truncate(ContentStr(m.Content), 280));
            else if (m.Role == "assistant" && m.ToolCalls is null or { Count: 0 })
            {
                var c = ContentStr(m.Content);
                if (!string.IsNullOrWhiteSpace(c)) sb.AppendLine("- Assistant: " + Truncate(c, 280));
            }
            else if (m.Role == "assistant" && m.ToolCalls is { Count: > 0 })
            {
                var names = string.Join(", ", m.ToolCalls.Select(t => t.Function?.Name ?? "?"));
                sb.AppendLine("- Tools: " + names);
            }
            else if (m.Role == "tool" && ContentStr(m.Content).StartsWith("[tool_evidence]", StringComparison.Ordinal))
            {
                sb.AppendLine("- Evidence: " + Truncate(ContentStr(m.Content), 200));
            }
        }
        return Truncate(sb.ToString(), 4000);
    }

    private static string Truncate(string s, int n)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "...");
}
