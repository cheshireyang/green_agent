using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public sealed class MemoryEpisode
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = "";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonPropertyName("task_id")]
    public string? TaskId { get; set; }

    [JsonPropertyName("goal")]
    public string? Goal { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "archived"; // active|archived|done

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = DateTime.UtcNow.ToString("o");
}

public sealed class EpisodeStore
{
    private readonly AgentPaths _paths;
    private readonly MemorySettings _settings;

    public EpisodeStore(AgentPaths paths, MemorySettings settings)
    {
        _paths = paths;
        _settings = settings;
    }

    public string ResolveDir() => _paths.Resolve(_settings.EpisodesDir, "memory/episodes");

    public void Save(MemoryEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.Summary)) return;
        var dir = ResolveDir();
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, episode.Id + ".json");
        var json = JsonSerializer.Serialize(episode, JsonOptions.WriteIndented);
        File.WriteAllText(path, json, new UTF8Encoding(false));

        // Also keep a readable markdown twin.
        var md = Path.Combine(dir, episode.Id + ".md");
        var body =
            $"# {episode.Title}\n\n" +
            (string.IsNullOrWhiteSpace(episode.Goal) ? "" : $"Goal: {episode.Goal}\n\n") +
            (string.IsNullOrWhiteSpace(episode.TaskId) ? "" : $"TaskId: {episode.TaskId}\n\n") +
            $"{episode.Summary}\n\n" +
            $"Status: {episode.Status}\n" +
            $"Tags: {string.Join(", ", episode.Tags)}\n";
        File.WriteAllText(md, body, new UTF8Encoding(false));

        PruneOld(40);
    }

    /// <summary>Archive current working-memory task as a durable episode.</summary>
    public MemoryEpisode? ArchiveFromWorking(WorkingMemoryState working, string? reason = null)
    {
        if (working is null) return null;
        if (string.IsNullOrWhiteSpace(working.Goal) &&
            working.KeyFindings.Count == 0 &&
            working.NextSteps.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Task archive (" + (reason ?? working.Status) + ")");
        if (!string.IsNullOrWhiteSpace(working.Goal)) sb.AppendLine("Goal: " + working.Goal);
        sb.AppendLine("Status: " + working.Status);
        if (working.KeyFindings.Count > 0)
        {
            sb.AppendLine("Findings:");
            foreach (var f in working.KeyFindings) sb.AppendLine("- " + f);
        }
        if (working.OpenQuestions.Count > 0)
        {
            sb.AppendLine("Open questions:");
            foreach (var q in working.OpenQuestions) sb.AppendLine("- " + q);
        }
        if (working.NextSteps.Count > 0)
        {
            sb.AppendLine("Next steps:");
            foreach (var n in working.NextSteps) sb.AppendLine("- " + n);
        }

        var title = string.IsNullOrWhiteSpace(working.Goal)
            ? "Task " + DateTime.Now.ToString("MM-dd HH:mm")
            : (working.Goal.Length > 60 ? working.Goal[..60] + "..." : working.Goal);

        var ep = new MemoryEpisode
        {
            Title = title,
            Summary = sb.ToString().Trim(),
            Goal = working.Goal,
            TaskId = "task-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"),
            Status = working.Status is "done" or "blocked" ? working.Status : "archived",
            Tags = new List<string> { "task", "auto_archive", working.Status }
        };
        Save(ep);
        return ep;
    }

    public List<MemoryEpisode> LoadRecent(int max = 50)
    {
        var dir = ResolveDir();
        if (!Directory.Exists(dir)) return new List<MemoryEpisode>();
        var list = new List<MemoryEpisode>();
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderByDescending(f => f).Take(max))
        {
            try
            {
                var ep = JsonSerializer.Deserialize<MemoryEpisode>(File.ReadAllText(file), JsonOptions.Default);
                if (ep is not null) list.Add(ep);
            }
            catch { /* skip */ }
        }
        return list;
    }

    public IReadOnlyList<(MemoryEpisode ep, double score)> Recall(string query, int topK)
    {
        var all = LoadRecent(80);
        if (all.Count == 0) return Array.Empty<(MemoryEpisode, double)>();
        var terms = FactStore.Tokenize(query);
        var scored = new List<(MemoryEpisode ep, double score)>();
        foreach (var ep in all)
        {
            var hay = (ep.Title + " " + ep.Summary + " " + string.Join(' ', ep.Tags)).ToLowerInvariant();
            double score = 0.05; // slight base so recent items can surface
            foreach (var t in terms)
            {
                if (hay.Contains(t, StringComparison.Ordinal)) score += 1.0;
            }
            if (score > 0.05) scored.Add((ep, score));
        }

        if (scored.Count == 0)
        {
            return all.Take(Math.Min(topK, 2)).Select(e => (e, 0.05)).ToList();
        }

        return scored.OrderByDescending(x => x.score).Take(Math.Max(1, topK)).ToList();
    }

    public string FormatRecalled(string query, int topK, int maxChars)
    {
        var hits = Recall(query, topK);
        if (hits.Count == 0) return "";
        var sb = new StringBuilder();
        sb.AppendLine("### Recalled episodes");
        foreach (var (ep, score) in hits)
        {
            sb.AppendLine($"- **{ep.Title}** (score={score:0.00})");
            sb.AppendLine(Truncate(ep.Summary, 500));
            if (sb.Length >= maxChars) break;
        }
        var text = sb.ToString();
        return text.Length <= maxChars ? text : text[..maxChars] + "\n...";
    }

    private void PruneOld(int keep)
    {
        var dir = ResolveDir();
        if (!Directory.Exists(dir)) return;
        var files = Directory.GetFiles(dir, "*.json").OrderByDescending(f => f).Skip(keep).ToList();
        foreach (var f in files)
        {
            try
            {
                File.Delete(f);
                var md = Path.ChangeExtension(f, ".md");
                if (File.Exists(md)) File.Delete(md);
            }
            catch { /* ignore */ }
        }
    }

    private static string Truncate(string s, int n)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "...");
}
