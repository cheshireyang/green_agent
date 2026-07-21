using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Learning;

public sealed class LearningEvidence
{
    public string Source { get; set; } = "";
    public string Claim { get; set; } = "";
    public string RecordedAt { get; set; } = "";
}

public sealed class LearningExperiment
{
    public string Method { get; set; } = "";
    public string Result { get; set; } = "";
    public string Verification { get; set; } = "";
    public bool Verified { get; set; }
    public string RecordedAt { get; set; } = "";
}

public sealed class LearningToolUse
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Status { get; set; } = "";
    public string Note { get; set; } = "";
}

public sealed class LearningApplication
{
    public string Outcome { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Lesson { get; set; } = "";
    public bool Verified { get; set; }
    public string RecordedAt { get; set; } = "";
}

public sealed class CapabilityCard
{
    public string Id { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Goal { get; set; } = "";
    public string Status { get; set; } = "learning";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public List<LearningEvidence> Evidence { get; set; } = new();
    public List<LearningExperiment> Experiments { get; set; } = new();
    public List<LearningToolUse> Tools { get; set; } = new();
    public List<LearningApplication> Applications { get; set; } = new();
    public int VerifiedExperimentsAtReview { get; set; }
    public string Knowledge { get; set; } = "";
    public string Procedure { get; set; } = "";
    public string Limitations { get; set; } = "";
    public double Confidence { get; set; }
}

public sealed class LearningStore
{
    private static readonly Regex CapabilityId = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
    private readonly AgentPaths _paths;

    public LearningStore(AgentPaths paths)
    {
        _paths = paths;
        _paths.EnsureLayout();
    }

    public string Start(string id, string topic, string goal)
    {
        if (!TryId(id, out var safeId)) return "Invalid capability id. Use letters, digits, _ or -, starting with a letter.";
        if (string.IsNullOrWhiteSpace(topic) || string.IsNullOrWhiteSpace(goal)) return "topic and goal are required.";
        if (File.Exists(CardPath(safeId))) return $"Capability already exists: {safeId}. Use learning_recall or continue recording evidence.";

        var now = DateTime.UtcNow.ToString("o");
        Save(new CapabilityCard
        {
            Id = safeId,
            Topic = topic.Trim(),
            Goal = goal.Trim(),
            Status = "learning",
            CreatedAt = now,
            UpdatedAt = now
        });
        return $"learning started: {safeId}. Record sources, experiments, and tool use before finalizing.";
    }

    public string RecordEvidence(string id, string source, string claim)
    {
        var card = Load(id, out var error);
        if (card is null) return error;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(claim)) return "source and claim are required.";
        card.Evidence.Add(new LearningEvidence { Source = source.Trim(), Claim = claim.Trim(), RecordedAt = DateTime.UtcNow.ToString("o") });
        TouchAndSave(card);
        return $"evidence recorded: {card.Id}";
    }

    public string RecordExperiment(string id, string method, string result, string verification, bool verified)
    {
        var card = Load(id, out var error);
        if (card is null) return error;
        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(result) || string.IsNullOrWhiteSpace(verification))
            return "method, result, and verification are required.";
        card.Experiments.Add(new LearningExperiment
        {
            Method = method.Trim(),
            Result = result.Trim(),
            Verification = verification.Trim(),
            Verified = verified,
            RecordedAt = DateTime.UtcNow.ToString("o")
        });
        TouchAndSave(card);
        return $"experiment recorded: {card.Id}; verified={verified}";
    }

    public string RecordTool(string id, string name, string kind, string status, string note)
    {
        var card = Load(id, out var error);
        if (card is null) return error;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(status))
            return "name, kind, and status are required.";
        card.Tools.Add(new LearningToolUse { Name = name.Trim(), Kind = kind.Trim(), Status = status.Trim(), Note = note.Trim() });
        TouchAndSave(card);
        return $"tool recorded: {card.Id}/{name.Trim()}";
    }

    public string RecordApplication(string id, string outcome, string evidence, string lesson, bool verified)
    {
        var card = Load(id, out var error);
        if (card is null) return error;
        var safeOutcome = (outcome ?? "").Trim().ToLowerInvariant();
        if (safeOutcome is not ("success" or "partial" or "failure"))
            return "outcome must be success, partial, or failure.";
        if (string.IsNullOrWhiteSpace(evidence) || string.IsNullOrWhiteSpace(lesson))
            return "evidence and lesson are required.";

        card.Applications.Add(new LearningApplication
        {
            Outcome = safeOutcome,
            Evidence = evidence.Trim(),
            Lesson = lesson.Trim(),
            Verified = verified,
            RecordedAt = DateTime.UtcNow.ToString("o")
        });

        if (verified && card.Status == "validated" && safeOutcome is "partial" or "failure")
        {
            card.Status = "needs_review";
            card.VerifiedExperimentsAtReview = card.Experiments.Count(item => item.Verified);
            card.Confidence = Math.Min(card.Confidence, 0.5);
        }

        TouchAndSave(card);
        return $"application recorded: {card.Id}; status={card.Status}; verified={verified}";
    }

    public string Finalize(string id, string knowledge, string procedure, string limitations, double confidence)
    {
        var card = Load(id, out var error);
        if (card is null) return error;
        if (card.Evidence.Count == 0) return "Capability cannot be validated without source-backed evidence.";
        if (!card.Experiments.Any(item => item.Verified)) return "Capability cannot be validated without a verified experiment or user-observed result.";
        if (card.Status == "needs_review" && card.Experiments.Count(item => item.Verified) <= card.VerifiedExperimentsAtReview)
            return "Capability needs a fresh verified experiment after its latest failed or partial application.";
        if (string.IsNullOrWhiteSpace(knowledge) || string.IsNullOrWhiteSpace(procedure)) return "knowledge and procedure are required.";

        card.Knowledge = knowledge.Trim();
        card.Procedure = procedure.Trim();
        card.Limitations = limitations?.Trim() ?? "";
        card.Confidence = Math.Clamp(confidence, 0, 1);
        card.Status = "validated";
        card.VerifiedExperimentsAtReview = 0;
        TouchAndSave(card);
        return $"capability validated: {card.Id}";
    }

    public string Recall(string query, int max = 8)
    {
        var term = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(term)) return "Missing learning query.";
        var matches = LoadAll()
            .Where(card => Contains(card.Id, term) || Contains(card.Topic, term) || Contains(card.Goal, term) || Contains(card.Knowledge, term))
            .OrderByDescending(card => card.Status == "validated")
            .ThenByDescending(card => card.UpdatedAt, StringComparer.Ordinal)
            .Take(Math.Clamp(max, 1, 30))
            .ToList();
        if (matches.Count == 0) return "No learned capability matches.";
        return string.Join("\n\n", matches.Select(card =>
            $"[{card.Status}] {card.Id}: {card.Topic}\ngoal: {card.Goal}\nknowledge: {card.Knowledge}\nprocedure: {card.Procedure}\nlimitations: {card.Limitations}\nconfidence: {card.Confidence:0.00}\nevidence: {card.Evidence.Count}; verified_experiments: {card.Experiments.Count(e => e.Verified)}; tools: {card.Tools.Count}; applications: {card.Applications.Count}"));
    }

    public string List()
    {
        var cards = LoadAll().OrderByDescending(card => card.UpdatedAt, StringComparer.Ordinal).ToList();
        if (cards.Count == 0) return "No capability cards.";
        return string.Join("\n", cards.Select(card => $"- {card.Id}: {card.Status}; {card.Topic}; evidence={card.Evidence.Count}; verified_experiments={card.Experiments.Count(e => e.Verified)}; applications={card.Applications.Count}"));
    }

    private CapabilityCard? Load(string id, out string error)
    {
        error = "";
        if (!TryId(id, out var safeId))
        {
            error = "Invalid capability id.";
            return null;
        }
        var path = CardPath(safeId);
        if (!File.Exists(path))
        {
            error = $"Capability not found: {safeId}. Start it with learning_start.";
            return null;
        }
        try
        {
            var card = JsonSerializer.Deserialize<CapabilityCard>(File.ReadAllText(path), JsonOptions.Default);
            if (card is null || card.Id != safeId)
            {
                error = $"Invalid capability card: {safeId}.";
                return null;
            }
            card.Evidence ??= new();
            card.Experiments ??= new();
            card.Tools ??= new();
            card.Applications ??= new();
            return card;
        }
        catch (Exception ex)
        {
            error = $"Cannot read capability card: {ex.Message}";
            return null;
        }
    }

    private IReadOnlyList<CapabilityCard> LoadAll()
    {
        var cards = new List<CapabilityCard>();
        if (!Directory.Exists(_paths.CapabilitiesDir)) return cards;
        foreach (var path in Directory.EnumerateFiles(_paths.CapabilitiesDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var card = JsonSerializer.Deserialize<CapabilityCard>(File.ReadAllText(path), JsonOptions.Default);
                if (card is not null && !string.IsNullOrWhiteSpace(card.Id))
                {
                    card.Evidence ??= new();
                    card.Experiments ??= new();
                    card.Tools ??= new();
                    card.Applications ??= new();
                    cards.Add(card);
                }
            }
            catch { /* skip malformed cards */ }
        }
        return cards;
    }

    private void TouchAndSave(CapabilityCard card)
    {
        card.UpdatedAt = DateTime.UtcNow.ToString("o");
        Save(card);
    }

    private void Save(CapabilityCard card)
    {
        Directory.CreateDirectory(_paths.CapabilitiesDir);
        File.WriteAllText(CardPath(card.Id), JsonSerializer.Serialize(card, JsonOptions.WriteIndented), new UTF8Encoding(false));
    }

    private string CardPath(string id) => Path.Combine(_paths.CapabilitiesDir, id + ".json");
    private static bool TryId(string id, out string safeId)
    {
        safeId = (id ?? "").Trim().ToLowerInvariant();
        return CapabilityId.IsMatch(safeId);
    }
    private static bool Contains(string text, string term) => text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}
