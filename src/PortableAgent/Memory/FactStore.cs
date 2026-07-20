using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public sealed class MemoryFact
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("source")]
    public string Source { get; set; } = "agent";

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; } = 0.7;

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = DateTime.UtcNow.ToString("o");

    public string DisplayLine() => $"- [{Key}] {Value}" + (Tags.Count > 0 ? $" (tags: {string.Join(",", Tags)})" : "");
}

public sealed class FactStore
{
    private readonly AgentPaths _paths;
    private readonly MemorySettings _settings;
    private readonly FactConflictStore _conflicts;
    private readonly object _gate = new();
    private List<MemoryFact>? _cache;

    public FactStore(AgentPaths paths, MemorySettings settings, FactConflictStore? conflicts = null)
    {
        _paths = paths;
        _settings = settings;
        _conflicts = conflicts ?? new FactConflictStore(paths);
    }

    public FactConflictStore Conflicts => _conflicts;

    public string ResolvePath() => _paths.Resolve(_settings.FactsPath, "memory/facts.jsonl");

    public List<MemoryFact> LoadAll()
    {
        lock (_gate)
        {
            if (_cache is not null) return _cache;
            var path = ResolvePath();
            var list = new List<MemoryFact>();
            if (File.Exists(path))
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var f = JsonSerializer.Deserialize<MemoryFact>(line, JsonOptions.Default);
                        if (f is not null && !string.IsNullOrWhiteSpace(f.Key)) list.Add(f);
                    }
                    catch { /* skip bad line */ }
                }
            }
            _cache = list;
            return list;
        }
    }

    public FactUpsertResult Upsert(MemoryFact fact, bool allowConflictQueue = true)
    {
        if (string.IsNullOrWhiteSpace(fact.Key) || string.IsNullOrWhiteSpace(fact.Value))
        {
            return new FactUpsertResult { Kind = FactUpsertKind.RejectedLowConfidence, Detail = "empty key/value" };
        }

        fact.Key = NormalizeKey(fact.Key);
        fact.Value = fact.Value.Trim();
        fact.UpdatedAt = DateTime.UtcNow.ToString("o");

        lock (_gate)
        {
            var all = LoadAll();
            var existing = all.FirstOrDefault(f =>
                string.Equals(f.Key, fact.Key, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                all.Add(fact);
                CapAndPersist(all);
                return new FactUpsertResult { Kind = FactUpsertKind.Inserted, Key = fact.Key };
            }

            // Same value (normalize whitespace): reinforce confidence.
            if (ValuesEquivalent(existing.Value, fact.Value))
            {
                existing.Confidence = Math.Max(existing.Confidence, fact.Confidence);
                existing.UpdatedAt = fact.UpdatedAt;
                if (fact.Tags is { Count: > 0 })
                {
                    foreach (var t in fact.Tags)
                        if (!existing.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))
                            existing.Tags.Add(t);
                }
                CapAndPersist(all);
                return new FactUpsertResult { Kind = FactUpsertKind.UpdatedSame, Key = fact.Key };
            }

            // Conflict: different values for same key.
            var confDelta = fact.Confidence - existing.Confidence;
            var clearlyStronger = confDelta >= 0.2 ||
                                  (fact.Confidence >= 0.9 && existing.Confidence < 0.75) ||
                                  string.Equals(fact.Source, "user", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(fact.Source, "conflict_take_new", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(fact.Source, "conflict_merge", StringComparison.OrdinalIgnoreCase);

            if (clearlyStronger || !allowConflictQueue || !_settings.QueueFactConflicts)
            {
                var oldVal = existing.Value;
                existing.Value = fact.Value;
                existing.Tags = fact.Tags?.Count > 0 ? fact.Tags : existing.Tags;
                existing.Source = fact.Source;
                existing.Confidence = Math.Max(existing.Confidence, fact.Confidence);
                existing.UpdatedAt = fact.UpdatedAt;
                CapAndPersist(all);
                return new FactUpsertResult
                {
                    Kind = FactUpsertKind.UpdatedReplaced,
                    Key = fact.Key,
                    Detail = $"replaced '{oldVal}' -> '{fact.Value}'"
                };
            }

            // Ambiguous conflict: keep old, queue for user resolution.
            if (Math.Abs(confDelta) < 0.2 && !ValuesEquivalent(existing.Value, fact.Value))
            {
                var conflict = new FactConflict
                {
                    Key = fact.Key,
                    OldValue = existing.Value,
                    NewValue = fact.Value,
                    OldConfidence = existing.Confidence,
                    NewConfidence = fact.Confidence,
                    OldSource = existing.Source,
                    NewSource = fact.Source
                };
                _conflicts.Add(conflict);
                // lightly bump old confidence so it doesn't thrash
                existing.UpdatedAt = fact.UpdatedAt;
                CapAndPersist(all);
                return new FactUpsertResult
                {
                    Kind = FactUpsertKind.ConflictPending,
                    Key = fact.Key,
                    Detail = $"conflict queued id={conflict.Id}",
                    Conflict = conflict
                };
            }

            // New slightly stronger: replace but still record history as resolved auto.
            var prev = existing.Value;
            existing.Value = fact.Value;
            existing.Source = fact.Source;
            existing.Confidence = Math.Max(existing.Confidence, fact.Confidence);
            existing.UpdatedAt = fact.UpdatedAt;
            CapAndPersist(all);
            return new FactUpsertResult
            {
                Kind = FactUpsertKind.UpdatedReplaced,
                Key = fact.Key,
                Detail = $"auto-replaced '{prev}' -> '{fact.Value}'"
            };
        }
    }

    public void ForceSet(string key, string value, double confidence, string source, List<string>? tags = null)
    {
        Upsert(new MemoryFact
        {
            Key = key,
            Value = value,
            Confidence = confidence,
            Source = source,
            Tags = tags ?? new List<string>()
        }, allowConflictQueue: false);
    }

    public void UpsertMany(IEnumerable<MemoryFact> facts)
    {
        foreach (var f in facts) Upsert(f);
    }

    private void CapAndPersist(List<MemoryFact> all)
    {
        if (all.Count > _settings.MaxFacts)
        {
            all = all
                .OrderByDescending(f => f.Confidence)
                .ThenByDescending(f => f.UpdatedAt)
                .Take(_settings.MaxFacts)
                .ToList();
        }
        _cache = all;
        Persist(all);
    }

    private static bool ValuesEquivalent(string a, string b)
    {
        static string N(string s) => Regex.Replace((s ?? "").Trim(), @"\s+", " ");
        return string.Equals(N(a), N(b), StringComparison.OrdinalIgnoreCase);
    }

    public int Count() => LoadAll().Count;

    public void Clear()
    {
        lock (_gate)
        {
            _cache = new List<MemoryFact>();
            var path = ResolvePath();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public bool Delete(string key)
    {
        key = NormalizeKey(key);
        lock (_gate)
        {
            var all = LoadAll();
            var n = all.RemoveAll(f => string.Equals(f.Key, key, StringComparison.OrdinalIgnoreCase));
            if (n == 0) return false;
            _cache = all;
            Persist(all);
            return true;
        }
    }

    public IReadOnlyList<(MemoryFact fact, double score)> Recall(string query, int topK)
    {
        var all = LoadAll();
        if (all.Count == 0) return Array.Empty<(MemoryFact, double)>();
        var terms = Tokenize(query);
        if (terms.Count == 0)
        {
            return all
                .OrderByDescending(f => f.UpdatedAt)
                .Take(topK)
                .Select(f => (f, 0.1))
                .ToList();
        }

        var scored = new List<(MemoryFact fact, double score)>();
        foreach (var f in all)
        {
            var hay = (f.Key + " " + f.Value + " " + string.Join(' ', f.Tags)).ToLowerInvariant();
            double score = 0;
            foreach (var t in terms)
            {
                if (hay.Contains(t, StringComparison.Ordinal))
                {
                    // Longer matches (paths, phrases) weigh more.
                    var w = t.Length >= 6 ? 1.6 : t.Length >= 3 ? 1.15 : 0.85;
                    score += w;
                    if (f.Key.Contains(t, StringComparison.OrdinalIgnoreCase)) score += 1.8;
                    if (f.Value.Contains(t, StringComparison.OrdinalIgnoreCase) && t.Length >= 4) score += 0.4;
                    if (f.Tags.Any(tag => tag.Contains(t, StringComparison.OrdinalIgnoreCase))) score += 0.6;
                }
            }
            // mild recency boost
            if (DateTime.TryParse(f.UpdatedAt, out var dt))
            {
                var ageDays = Math.Max(0, (DateTime.UtcNow - dt.ToUniversalTime()).TotalDays);
                score += Math.Max(0, 0.5 - ageDays * 0.01);
            }
            score *= Math.Clamp(f.Confidence, 0.2, 1.0);
            if (score > 0) scored.Add((f, score));
        }

        return scored
            .OrderByDescending(x => x.score)
            .Take(Math.Max(1, topK))
            .ToList();
    }

    public string FormatRecalled(string query, int topK, int maxChars)
    {
        var hits = Recall(query, topK);
        if (hits.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine("### Recalled facts");
        foreach (var (f, score) in hits)
        {
            sb.AppendLine($"{f.DisplayLine()}  <!--score={score:0.00}-->");
            if (sb.Length >= maxChars) break;
        }
        var text = sb.ToString();
        return text.Length <= maxChars ? text : text[..maxChars] + "\n...";
    }

    private void Persist(List<MemoryFact> all)
    {
        var path = ResolvePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var sb = new StringBuilder();
        foreach (var f in all)
        {
            sb.AppendLine(JsonSerializer.Serialize(f, JsonOptions.Compact));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    public static string NormalizeKey(string key)
    {
        key = key.Trim().ToLowerInvariant();
        key = Regex.Replace(key, @"\s+", "_");
        key = Regex.Replace(key, @"[^a-z0-9_\-\.]+", "");
        return string.IsNullOrWhiteSpace(key) ? "fact" : key;
    }

    public static List<string> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Latin / path-like tokens
        foreach (Match m in Regex.Matches(text.ToLowerInvariant(), @"[a-z0-9_./\\:-]{2,}"))
        {
            set.Add(m.Value);
        }

        // CJK runs: add whole run (if short) + bigrams for better Chinese recall
        foreach (Match m in Regex.Matches(text, @"[\u4e00-\u9fff]{2,}"))
        {
            var run = m.Value;
            if (run.Length <= 6) set.Add(run);
            for (var i = 0; i < run.Length - 1; i++)
            {
                set.Add(run.Substring(i, 2));
            }
            if (run.Length >= 3)
            {
                for (var i = 0; i < run.Length - 2; i++)
                    set.Add(run.Substring(i, 3));
            }
        }

        // Drive paths
        foreach (Match m in Regex.Matches(text, @"[A-Za-z]:\\[^\s""']{2,80}"))
        {
            set.Add(m.Value.ToLowerInvariant());
            var leaf = Path.GetFileName(m.Value.TrimEnd('\\'));
            if (!string.IsNullOrWhiteSpace(leaf)) set.Add(leaf.ToLowerInvariant());
        }

        return set.Where(v => v.Length >= 2).Take(64).ToList();
    }
}
