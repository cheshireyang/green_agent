using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public sealed class WorkingMemoryState
{
    [JsonPropertyName("goal")]
    public string Goal { get; set; } = "";

    [JsonPropertyName("status")]
    public string Status { get; set; } = "idle"; // idle|active|blocked|done

    [JsonPropertyName("open_questions")]
    public List<string> OpenQuestions { get; set; } = new();

    [JsonPropertyName("key_findings")]
    public List<string> KeyFindings { get; set; } = new();

    [JsonPropertyName("next_steps")]
    public List<string> NextSteps { get; set; } = new();

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = DateTime.UtcNow.ToString("o");
}

public sealed class WorkingMemoryStore
{
    private readonly AgentPaths _paths;
    private readonly MemorySettings _settings;
    private WorkingMemoryState _state = new();

    public WorkingMemoryStore(AgentPaths paths, MemorySettings settings)
    {
        _paths = paths;
        _settings = settings;
        Load();
    }

    public string ResolvePath() => _paths.Resolve(
        string.IsNullOrWhiteSpace(_settings.WorkingMemoryPath) ? "memory/working.json" : _settings.WorkingMemoryPath,
        "memory/working.json");

    public WorkingMemoryState State => _state;

    public void Load()
    {
        var path = ResolvePath();
        if (!File.Exists(path))
        {
            _state = new WorkingMemoryState();
            return;
        }
        try
        {
            _state = JsonSerializer.Deserialize<WorkingMemoryState>(File.ReadAllText(path), JsonOptions.Default)
                     ?? new WorkingMemoryState();
        }
        catch
        {
            _state = new WorkingMemoryState();
        }
    }

    public void Save()
    {
        _state.UpdatedAt = DateTime.UtcNow.ToString("o");
        var path = ResolvePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(_state, JsonOptions.WriteIndented), new UTF8Encoding(false));
    }

    public void Update(string? goal = null, string? status = null, IEnumerable<string>? findings = null, IEnumerable<string>? next = null, IEnumerable<string>? questions = null)
    {
        if (!string.IsNullOrWhiteSpace(goal)) _state.Goal = goal.Trim();
        if (!string.IsNullOrWhiteSpace(status)) _state.Status = status.Trim();
        if (findings is not null)
        {
            foreach (var f in findings)
            {
                var t = f?.Trim();
                if (string.IsNullOrWhiteSpace(t)) continue;
                if (!_state.KeyFindings.Any(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)))
                    _state.KeyFindings.Add(t);
            }
            if (_state.KeyFindings.Count > 12)
                _state.KeyFindings = _state.KeyFindings.TakeLast(12).ToList();
        }
        if (next is not null)
        {
            _state.NextSteps = next.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Take(8).ToList();
        }
        if (questions is not null)
        {
            _state.OpenQuestions = questions.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Take(8).ToList();
        }
        if (_state.Status == "idle" && !string.IsNullOrWhiteSpace(_state.Goal))
            _state.Status = "active";
        Save();
    }

    public void Clear()
    {
        _state = new WorkingMemoryState();
        var path = ResolvePath();
        if (File.Exists(path)) File.Delete(path);
    }

    public string FormatForPrompt(int maxChars = 1200)
    {
        if (string.IsNullOrWhiteSpace(_state.Goal) &&
            _state.KeyFindings.Count == 0 &&
            _state.OpenQuestions.Count == 0 &&
            _state.NextSteps.Count == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        sb.AppendLine("### Working memory (current task)");
        if (!string.IsNullOrWhiteSpace(_state.Goal)) sb.AppendLine($"- goal: {_state.Goal}");
        sb.AppendLine($"- status: {_state.Status}");
        if (_state.KeyFindings.Count > 0)
        {
            sb.AppendLine("- findings:");
            foreach (var f in _state.KeyFindings.TakeLast(6)) sb.AppendLine("  - " + f);
        }
        if (_state.OpenQuestions.Count > 0)
        {
            sb.AppendLine("- open_questions:");
            foreach (var q in _state.OpenQuestions.Take(5)) sb.AppendLine("  - " + q);
        }
        if (_state.NextSteps.Count > 0)
        {
            sb.AppendLine("- next_steps:");
            foreach (var n in _state.NextSteps.Take(5)) sb.AppendLine("  - " + n);
        }
        var text = sb.ToString();
        return text.Length <= maxChars ? text : text[..maxChars] + "\n...";
    }
}
