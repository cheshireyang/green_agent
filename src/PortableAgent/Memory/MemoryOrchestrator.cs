using System.Text;
using System.Text.Json;
using PortableAgent.Core;
using PortableAgent.Llm;

namespace PortableAgent.Memory;

/// <summary>
/// Coordinates recall injection, fact extraction, working memory, and compression.
/// </summary>
public sealed class MemoryOrchestrator
{
    private readonly AgentPaths _paths;
    private AgentConfig _config;
    private readonly ChatClient _chat;
    private LongTermMemoryStore _longTerm;
    private FactConflictStore _conflicts;
    private FactStore _facts;
    private EpisodeStore _episodes;
    private WorkingMemoryStore _working;
    private ContextCompressor _compressor;
    private readonly EventLogger? _log;
    private DateTime _lastFactExtractUtc = DateTime.MinValue;
    private DateTime _lastWorkingUpdateUtc = DateTime.MinValue;
    private string _lastArchivedGoal = "";

    public MemoryOrchestrator(AgentPaths paths, AgentConfig config, ChatClient chat, EventLogger? log = null)
    {
        _paths = paths;
        _config = config;
        _chat = chat;
        _log = log;
        _config.Memory ??= new MemorySettings();
        _longTerm = new LongTermMemoryStore(paths, _config.Memory);
        _conflicts = new FactConflictStore(paths);
        _facts = new FactStore(paths, _config.Memory, _conflicts);
        _episodes = new EpisodeStore(paths, _config.Memory);
        _working = new WorkingMemoryStore(paths, _config.Memory);
        _compressor = new ContextCompressor(config, chat, _longTerm, _facts, _episodes, log);
    }

    public MemorySettings Settings => _config.Memory ?? new MemorySettings();
    public LongTermMemoryStore LongTerm => _longTerm;
    public FactStore Facts => _facts;
    public FactConflictStore Conflicts => _conflicts;
    public EpisodeStore Episodes => _episodes;
    public WorkingMemoryStore Working => _working;
    public ContextCompressor Compressor => _compressor;
    public CompressionResult? LastCompress { get; private set; }

    public void Reload(AgentConfig config)
    {
        _config = config;
        _config.Memory ??= new MemorySettings();
        _longTerm = new LongTermMemoryStore(_paths, _config.Memory);
        _conflicts = new FactConflictStore(_paths);
        _facts = new FactStore(_paths, _config.Memory, _conflicts);
        _episodes = new EpisodeStore(_paths, _config.Memory);
        _working = new WorkingMemoryStore(_paths, _config.Memory);
        _compressor = new ContextCompressor(config, _chat, _longTerm, _facts, _episodes, _log);
    }

    public string BuildStaticMemoryAppendix()
    {
        var sb = new StringBuilder();
        if (Settings.PersistLongTerm)
        {
            var notes = _longTerm.Read();
            if (!string.IsNullOrWhiteSpace(notes))
            {
                sb.AppendLine();
                sb.AppendLine("## Long-term notebook (memory.md)");
                // Keep notebook short in system prompt; full file still on disk.
                sb.AppendLine(notes.Length > 2500 ? notes[^2500..] : notes);
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Memory system");
        sb.AppendLine($"- Structured facts: {_facts.Count()} @ `{_facts.ResolvePath()}`");
        sb.AppendLine($"- Episodes: `{_episodes.ResolveDir()}`");
        sb.AppendLine($"- Working memory: `{_working.ResolvePath()}`");
        sb.AppendLine("- Per-turn: Recalled memory (facts/episodes) + working memory are injected automatically.");
        sb.AppendLine("- Tools: memory_search, memory_write_fact, memory_delete_fact, memory_set_working, memory_get_working, memory_list_conflicts, memory_resolve_conflict.");
        sb.AppendLine("- Prefer writing durable facts via memory_write_fact; do not dump secrets.");
        var pending = _conflicts.LoadPending().Count;
        if (pending > 0)
            sb.AppendLine($"- WARNING: {pending} pending fact conflict(s). Resolve via /memory conflicts or memory_resolve_conflict.");
        return sb.ToString();
    }

    public string BuildRecallBlock(string userText)
    {
        if (!Settings.Enabled) return "";
        var max = Math.Max(500, Settings.RecallMaxChars);
        var sb = new StringBuilder();
        sb.AppendLine("## Recalled memory (retrieved for this turn — use only if relevant)");

        var working = _working.FormatForPrompt(Math.Min(1000, max / 3));
        if (!string.IsNullOrWhiteSpace(working))
        {
            sb.AppendLine(working.TrimEnd());
        }

        var factsBudget = max * 2 / 3;
        var facts = _facts.FormatRecalled(userText, Settings.RecallTopKFacts, factsBudget);
        if (!string.IsNullOrWhiteSpace(facts)) sb.AppendLine(facts.TrimEnd());

        var eps = _episodes.FormatRecalled(userText, Settings.RecallTopKEpisodes, max / 4);
        if (!string.IsNullOrWhiteSpace(eps)) sb.AppendLine(eps.TrimEnd());

        // If nothing except empty header
        if (string.IsNullOrWhiteSpace(working) && string.IsNullOrWhiteSpace(facts) && string.IsNullOrWhiteSpace(eps))
            return "";

        var text = sb.ToString();
        return text.Length <= max + 400 ? text : text[..(max + 400)] + "\n...";
    }

    public void UpsertRecallMessage(List<ChatMessage> messages, string userText)
    {
        var block = BuildRecallBlock(userText);
        messages.RemoveAll(m =>
            m.Role == "system" &&
            ContentStr(m.Content).StartsWith("## Recalled memory", StringComparison.Ordinal));

        if (string.IsNullOrWhiteSpace(block)) return;

        var idx = 0;
        while (idx < messages.Count && messages[idx].Role == "system")
        {
            var c = ContentStr(messages[idx].Content);
            if (c.StartsWith("[Compressed", StringComparison.Ordinal)) break;
            if (c.StartsWith("## Recalled memory", StringComparison.Ordinal)) break;
            idx++;
        }
        messages.Insert(idx, new ChatMessage { Role = "system", Content = block.Trim() });
    }

    public async Task<CompressionResult> CompressAsync(List<ChatMessage> messages, CancellationToken ct, bool force = false)
    {
        var result = await _compressor.MaybeCompressAsync(messages, ct, force).ConfigureAwait(false);
        if (result.Compressed) LastCompress = result;
        return result;
    }

    public string FoldToolResult(string toolName, string argsJson, string result)
    {
        if (!Settings.Enabled) return result;
        if (!Settings.FoldToolsImmediately && !Settings.CompactToolResults) return result;
        var fold = ToolEvidenceFolder.Fold(_paths, Settings, toolName, argsJson, result);
        return fold.Card;
    }

    public string MemorySearch(string query, int topK = 8)
    {
        if (string.IsNullOrWhiteSpace(query)) return "Missing query.";
        topK = Math.Clamp(topK, 1, 30);
        var facts = _facts.Recall(query, topK);
        var eps = _episodes.Recall(query, Math.Min(5, topK));
        var sb = new StringBuilder();
        sb.AppendLine($"query: {query}");
        sb.AppendLine("facts:");
        if (facts.Count == 0) sb.AppendLine("  (none)");
        else foreach (var (f, s) in facts) sb.AppendLine($"  {f.DisplayLine()} score={s:0.00} conf={f.Confidence:0.00}");
        sb.AppendLine("episodes:");
        if (eps.Count == 0) sb.AppendLine("  (none)");
        else foreach (var (e, s) in eps) sb.AppendLine($"  - {e.Title} score={s:0.00}: {Truncate(e.Summary, 180)}");
        var working = _working.FormatForPrompt(600);
        if (!string.IsNullOrWhiteSpace(working))
        {
            sb.AppendLine("working:");
            sb.AppendLine(working);
        }
        return sb.ToString();
    }

    public string MemoryWriteFact(string key, string value, string? tagsCsv = null, double confidence = 0.85)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
            return "Missing key or value.";
        if (LooksLikeSecret(key, value))
            return "Refused: looks like a secret/credential. Do not store API keys or passwords in memory.";

        var tags = string.IsNullOrWhiteSpace(tagsCsv)
            ? new List<string> { "agent" }
            : tagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        var result = _facts.Upsert(new MemoryFact
        {
            Key = key,
            Value = value.Trim(),
            Tags = tags,
            Confidence = Math.Clamp(confidence, 0.1, 1.0),
            Source = "memory_write_fact"
        });

        return result.Kind switch
        {
            FactUpsertKind.Inserted => $"saved fact (new): {result.Key}={value.Trim()}",
            FactUpsertKind.UpdatedSame => $"fact unchanged (reinforced): {result.Key}={value.Trim()}",
            FactUpsertKind.UpdatedReplaced => $"fact updated: {result.Detail}",
            FactUpsertKind.ConflictPending =>
                $"CONFLICT pending for [{result.Key}]: old vs new values differ. " +
                $"Use /memory resolve {result.Conflict?.Id ?? result.Key} old|new|merge:<text>. Detail: {result.Detail}",
            _ => $"fact write: {result.Kind} {result.Detail}"
        };
    }

    public string MemoryListConflicts()
    {
        var pending = _conflicts.LoadPending();
        if (pending.Count == 0) return "No pending fact conflicts.";
        var sb = new StringBuilder();
        sb.AppendLine($"pending conflicts: {pending.Count}");
        foreach (var c in pending.Take(20))
        {
            sb.AppendLine($"- id={c.Id} key={c.Key}");
            sb.AppendLine($"  old[{c.OldConfidence:0.00}/{c.OldSource}]: {c.OldValue}");
            sb.AppendLine($"  new[{c.NewConfidence:0.00}/{c.NewSource}]: {c.NewValue}");
        }
        sb.AppendLine("Resolve: /memory resolve <id|key> old|new|merge:<text>");
        return sb.ToString();
    }

    public string MemoryResolveConflict(string idOrKey, string decision)
    {
        if (_conflicts.Resolve(idOrKey, decision, _facts, out var msg))
            return msg;
        return "resolve failed: " + msg;
    }

    public string ArchiveWorkingEpisode(string? reason = null)
    {
        var ep = _episodes.ArchiveFromWorking(_working.State, reason);
        if (ep is null) return "Nothing to archive (working memory empty).";
        _lastArchivedGoal = _working.State.Goal ?? "";
        return $"archived episode: {ep.Id} — {ep.Title}";
    }

    private void MaybeAutoArchiveOnDone(string? previousStatus, string? newStatus)
    {
        if (!Settings.AutoArchiveEpisodeOnDone) return;
        if (!string.Equals(newStatus, "done", StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(previousStatus, "done", StringComparison.OrdinalIgnoreCase)) return;
        // Avoid duplicate archive for same goal
        if (!string.IsNullOrWhiteSpace(_working.State.Goal) &&
            string.Equals(_lastArchivedGoal, _working.State.Goal, StringComparison.OrdinalIgnoreCase))
            return;
        var ep = _episodes.ArchiveFromWorking(_working.State, "status_done");
        if (ep is not null)
        {
            _lastArchivedGoal = _working.State.Goal ?? "";
            _log?.Write(new { type = "episode_auto_archive", id = ep.Id, title = ep.Title });
        }
    }

    public string MemoryDeleteFact(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "Missing key.";
        return _facts.Delete(key) ? $"deleted fact: {key}" : $"fact not found: {key}";
    }

    public string MemorySetWorking(string? goal, string? status, string? findingsCsv, string? nextCsv, string? questionsCsv)
    {
        IEnumerable<string>? split(string? s) =>
            string.IsNullOrWhiteSpace(s)
                ? null
                : s.Split(new[] { '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var prevStatus = _working.State.Status;
        var prevGoal = _working.State.Goal;
        // If goal changes substantially while previous task had content, archive previous episode first.
        if (!string.IsNullOrWhiteSpace(goal) &&
            !string.IsNullOrWhiteSpace(prevGoal) &&
            !string.Equals(goal.Trim(), prevGoal, StringComparison.OrdinalIgnoreCase) &&
            (_working.State.KeyFindings.Count > 0 || prevStatus is "active" or "blocked"))
        {
            _episodes.ArchiveFromWorking(_working.State, "goal_changed");
            _lastArchivedGoal = prevGoal;
        }

        _working.Update(goal, status, split(findingsCsv), split(nextCsv), split(questionsCsv));
        MaybeAutoArchiveOnDone(prevStatus, status ?? _working.State.Status);
        return "working memory updated:\n" + _working.FormatForPrompt(1500);
    }

    public string MemoryGetWorking()
    {
        var t = _working.FormatForPrompt(2000);
        return string.IsNullOrWhiteSpace(t) ? "(working memory empty)" : t;
    }

    public async Task ExtractFactsFromTurnAsync(string userText, string assistantText, CancellationToken ct)
    {
        if (!Settings.Enabled || !Settings.ExtractFactsWithLlm) return;
        if (string.IsNullOrWhiteSpace(assistantText) || assistantText.Length < 40) return;
        if (string.IsNullOrWhiteSpace(_config.ApiKey)) return;

        var minInterval = Math.Max(10, Settings.FactExtractMinIntervalSeconds);
        if ((DateTime.UtcNow - _lastFactExtractUtc).TotalSeconds < minInterval) return;

        // Heuristic: only extract when turn looks factual / investigative.
        if (!ShouldExtract(userText, assistantText)) return;

        try
        {
            _lastFactExtractUtc = DateTime.UtcNow;
            var prompt =
                "Extract durable facts for a general-purpose portable Windows agent.\n" +
                "Return JSON only: {\"facts\":[{\"key\":\"snake_case\",\"value\":\"...\",\"tags\":[],\"confidence\":0-1}]," +
                "\"working\":{\"goal\":\"\",\"status\":\"active|blocked|done|idle\",\"findings\":[],\"next_steps\":[],\"open_questions\":[]}}\n" +
                "Rules:\n" +
                "- facts: stable prefs/paths/endpoints/hostnames only; no secrets; confidence>=0.7 to keep.\n" +
                "- working: update current task state; empty strings if unknown.\n" +
                "- If nothing durable, facts=[].\n\n" +
                "USER:\n" + Truncate(userText, 1500) + "\n\nASSISTANT:\n" + Truncate(assistantText, 2500);

            var req = new List<ChatMessage>
            {
                new() { Role = "system", Content = "Memory extraction module. JSON only." },
                new() { Role = "user", Content = prompt }
            };
            var resp = await _chat.CompleteAsync(_config, req, new List<ToolDefinition>(), ct, allowTools: false)
                .ConfigureAwait(false);
            var text = StripFence(ContentStr(resp.Choices?.FirstOrDefault()?.Message?.Content));
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;

            var n = 0;
            if (root.TryGetProperty("facts", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var key = item.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
                    var value = item.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value)) continue;
                    if (LooksLikeSecret(key, value)) continue;
                    var conf = 0.65;
                    if (item.TryGetProperty("confidence", out var c) && c.TryGetDouble(out var cd)) conf = cd;
                    if (conf < 0.7) continue;
                    var tags = new List<string>();
                    if (item.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tg.EnumerateArray())
                            if (t.ValueKind == JsonValueKind.String) tags.Add(t.GetString() ?? "");
                    }
                    _facts.Upsert(new MemoryFact
                    {
                        Key = key,
                        Value = value,
                        Tags = tags,
                        Confidence = conf,
                        Source = "turn_extract"
                    });
                    n++;
                }
            }

            if (Settings.UpdateWorkingMemory &&
                root.TryGetProperty("working", out var w) &&
                w.ValueKind == JsonValueKind.Object &&
                (DateTime.UtcNow - _lastWorkingUpdateUtc).TotalSeconds >= 20)
            {
                _lastWorkingUpdateUtc = DateTime.UtcNow;
                string? goal = w.TryGetProperty("goal", out var g) ? g.GetString() : null;
                string? status = w.TryGetProperty("status", out var st) ? st.GetString() : null;
                List<string>? findings = ReadStringArray(w, "findings");
                List<string>? next = ReadStringArray(w, "next_steps");
                List<string>? qs = ReadStringArray(w, "open_questions");
                if (!string.IsNullOrWhiteSpace(goal) || findings is { Count: > 0 } || next is { Count: > 0 } || !string.IsNullOrWhiteSpace(status))
                {
                    var prev = _working.State.Status;
                    _working.Update(goal, status, findings, next, qs);
                    MaybeAutoArchiveOnDone(prev, status ?? _working.State.Status);
                }
            }

            if (n > 0) _log?.Write(new { type = "memory_facts_extracted", count = n });
        }
        catch
        {
            // best-effort
        }
    }

    private static List<string>? ReadStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<string>();
        foreach (var i in arr.EnumerateArray())
        {
            if (i.ValueKind == JsonValueKind.String)
            {
                var s = i.GetString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s!);
            }
        }
        return list;
    }

    private static bool ShouldExtract(string user, string assistant)
    {
        var blob = (user + "\n" + assistant);
        if (blob.Length < 80) return false;
        // Skip pure chitchat
        if (System.Text.RegularExpressions.Regex.IsMatch(user, @"^(你好|hi|hello|谢谢|thanks)\s*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return false;
        // Prefer turns with paths, configs, errors, network, or explicit remember
        if (System.Text.RegularExpressions.Regex.IsMatch(blob,
                @"[A-Za-z]:\\|记忆|记住|配置|路径|报错|error|exception|proxy|api|endpoint|IP|端口|gateway|moonshot|AGENT",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return true;
        return assistant.Length > 200;
    }

    private static bool LooksLikeSecret(string key, string value)
    {
        var k = (key ?? "").ToLowerInvariant();
        var v = value ?? "";
        if (k.Contains("api_key") || k.Contains("apikey") || k.Contains("password") || k.Contains("secret") || k.Contains("token"))
            return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(v, @"sk-[A-Za-z0-9]{10,}|Bearer\s+[A-Za-z0-9\._\-]{10,}", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return true;
        if (v.Length > 80 && System.Text.RegularExpressions.Regex.IsMatch(v, @"^[A-Za-z0-9+/=_\-\.]{40,}$"))
            return true;
        return false;
    }

    private static string ContentStr(object? content)
    {
        if (content is null) return "";
        if (content is string s) return s;
        if (content is JsonElement je)
            return je.ValueKind == JsonValueKind.String ? (je.GetString() ?? "") : je.GetRawText();
        return content.ToString() ?? "";
    }

    private static string StripFence(string text)
    {
        text = text.Trim();
        if (!text.StartsWith("```")) return text;
        var nl = text.IndexOf('\n');
        if (nl < 0) return text;
        text = text[(nl + 1)..];
        var end = text.LastIndexOf("```", StringComparison.Ordinal);
        if (end >= 0) text = text[..end];
        return text.Trim();
    }

    private static string Truncate(string s, int n)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "...");
}
