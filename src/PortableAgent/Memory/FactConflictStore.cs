using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public sealed class FactConflict
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

    [JsonPropertyName("key")]
    public string Key { get; set; } = "";

    [JsonPropertyName("old_value")]
    public string OldValue { get; set; } = "";

    [JsonPropertyName("new_value")]
    public string NewValue { get; set; } = "";

    [JsonPropertyName("old_confidence")]
    public double OldConfidence { get; set; }

    [JsonPropertyName("new_confidence")]
    public double NewConfidence { get; set; }

    [JsonPropertyName("old_source")]
    public string OldSource { get; set; } = "";

    [JsonPropertyName("new_source")]
    public string NewSource { get; set; } = "";

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = DateTime.UtcNow.ToString("o");

    [JsonPropertyName("status")]
    public string Status { get; set; } = "pending"; // pending|resolved_keep_old|resolved_take_new|resolved_merged
}

public enum FactUpsertKind
{
    Inserted,
    UpdatedSame,
    UpdatedReplaced,
    ConflictPending,
    RejectedLowConfidence
}

public sealed class FactUpsertResult
{
    public FactUpsertKind Kind { get; init; }
    public string Key { get; init; } = "";
    public string? Detail { get; init; }
    public FactConflict? Conflict { get; init; }
}

public sealed class FactConflictStore
{
    private readonly AgentPaths _paths;
    private readonly object _gate = new();

    public FactConflictStore(AgentPaths paths)
    {
        _paths = paths;
    }

    public string ResolvePath() => _paths.Resolve("memory/conflicts.jsonl", "memory/conflicts.jsonl");

    public List<FactConflict> LoadPending()
    {
        return LoadAll().Where(c => c.Status == "pending").OrderByDescending(c => c.CreatedAt).ToList();
    }

    public List<FactConflict> LoadAll()
    {
        lock (_gate)
        {
            var path = ResolvePath();
            var list = new List<FactConflict>();
            if (!File.Exists(path)) return list;
            foreach (var line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var c = JsonSerializer.Deserialize<FactConflict>(line, JsonOptions.Default);
                    if (c is not null) list.Add(c);
                }
                catch { /* skip */ }
            }
            return list;
        }
    }

    public void Add(FactConflict conflict)
    {
        lock (_gate)
        {
            var all = LoadAllUnlocked();
            // One pending conflict per key: replace older pending.
            all.RemoveAll(c =>
                c.Status == "pending" &&
                string.Equals(c.Key, conflict.Key, StringComparison.OrdinalIgnoreCase));
            all.Add(conflict);
            Persist(all);
        }
    }

    public FactConflict? Get(string idOrKey)
    {
        var all = LoadAll();
        return all.FirstOrDefault(c =>
                   string.Equals(c.Id, idOrKey, StringComparison.OrdinalIgnoreCase))
               ?? all.LastOrDefault(c =>
                   c.Status == "pending" &&
                   string.Equals(c.Key, FactStore.NormalizeKey(idOrKey), StringComparison.OrdinalIgnoreCase));
    }

    public bool Resolve(string idOrKey, string decision, FactStore facts, out string message)
    {
        // decision: old | new | merge:<text>
        message = "";
        lock (_gate)
        {
            var all = LoadAllUnlocked();
            var c = all.FirstOrDefault(x =>
                        string.Equals(x.Id, idOrKey, StringComparison.OrdinalIgnoreCase) && x.Status == "pending")
                    ?? all.LastOrDefault(x =>
                        x.Status == "pending" &&
                        string.Equals(x.Key, FactStore.NormalizeKey(idOrKey), StringComparison.OrdinalIgnoreCase));
            if (c is null)
            {
                message = "No pending conflict for: " + idOrKey;
                return false;
            }

            var d = (decision ?? "").Trim();
            if (d.Equals("old", StringComparison.OrdinalIgnoreCase) ||
                d.Equals("keep", StringComparison.OrdinalIgnoreCase) ||
                d.Equals("keep_old", StringComparison.OrdinalIgnoreCase))
            {
                c.Status = "resolved_keep_old";
                // ensure old remains
                facts.ForceSet(c.Key, c.OldValue, c.OldConfidence, c.OldSource, new List<string> { "conflict_keep_old" });
                message = $"Kept old value for [{c.Key}]: {c.OldValue}";
            }
            else if (d.Equals("new", StringComparison.OrdinalIgnoreCase) ||
                     d.Equals("take_new", StringComparison.OrdinalIgnoreCase))
            {
                c.Status = "resolved_take_new";
                facts.ForceSet(c.Key, c.NewValue, c.NewConfidence, c.NewSource, new List<string> { "conflict_take_new" });
                message = $"Took new value for [{c.Key}]: {c.NewValue}";
            }
            else if (d.StartsWith("merge:", StringComparison.OrdinalIgnoreCase))
            {
                var merged = d["merge:".Length..].Trim();
                if (string.IsNullOrWhiteSpace(merged))
                {
                    message = "Usage: resolve <id|key> merge:<text>";
                    return false;
                }
                c.Status = "resolved_merged";
                facts.ForceSet(c.Key, merged, Math.Max(c.OldConfidence, c.NewConfidence), "conflict_merge",
                    new List<string> { "conflict_merged" });
                message = $"Merged [{c.Key}] => {merged}";
            }
            else
            {
                message = "decision must be: old | new | merge:<text>";
                return false;
            }

            Persist(all);
            return true;
        }
    }

    public void ClearResolved()
    {
        lock (_gate)
        {
            var all = LoadAllUnlocked().Where(c => c.Status == "pending").ToList();
            Persist(all);
        }
    }

    private List<FactConflict> LoadAllUnlocked()
    {
        var path = ResolvePath();
        var list = new List<FactConflict>();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var c = JsonSerializer.Deserialize<FactConflict>(line, JsonOptions.Default);
                if (c is not null) list.Add(c);
            }
            catch { /* skip */ }
        }
        return list;
    }

    private void Persist(List<FactConflict> all)
    {
        var path = ResolvePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Keep last 200 records
        if (all.Count > 200)
            all = all.OrderByDescending(c => c.CreatedAt).Take(200).ToList();
        var sb = new StringBuilder();
        foreach (var c in all)
            sb.AppendLine(JsonSerializer.Serialize(c, JsonOptions.Compact));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
