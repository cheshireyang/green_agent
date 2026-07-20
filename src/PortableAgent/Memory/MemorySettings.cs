using System.Text.Json.Serialization;

namespace PortableAgent.Memory;

/// <summary>
/// Effect-oriented memory profile (v2):
/// strategy:
///   sliding  - drop old turns only
///   summarize- LLM summarize old turns
///   hybrid   - tool fold + summarize/sliding
///   layered  - recommended: turn digests + tool evidence cards + LLM summary + fact/episode recall
/// </summary>
public sealed class MemorySettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>sliding | summarize | hybrid | layered</summary>
    [JsonPropertyName("strategy")]
    public string Strategy { get; set; } = "layered";

    [JsonPropertyName("context_char_budget")]
    public int ContextCharBudget { get; set; } = 80_000;

    /// <summary>Recent complete turns to keep raw (user..next user).</summary>
    [JsonPropertyName("keep_recent_turns")]
    public int KeepRecentTurns { get; set; } = 3;

    /// <summary>Legacy alias used if keep_recent_turns not enough; keep last N messages as floor.</summary>
    [JsonPropertyName("keep_recent_messages")]
    public int KeepRecentMessages { get; set; } = 12;

    [JsonPropertyName("summarize_with_llm")]
    public bool SummarizeWithLlm { get; set; } = true;

    [JsonPropertyName("compact_tool_results")]
    public bool CompactToolResults { get; set; } = true;

    /// <summary>Immediate fold after each tool call (evidence card).</summary>
    [JsonPropertyName("fold_tools_immediately")]
    public bool FoldToolsImmediately { get; set; } = true;

    [JsonPropertyName("tool_result_keep_chars")]
    public int ToolResultKeepChars { get; set; } = 800;

    [JsonPropertyName("tool_evidence_dir")]
    public string ToolEvidenceDir { get; set; } = "logs/tool-evidence";

    [JsonPropertyName("persist_tool_evidence")]
    public bool PersistToolEvidence { get; set; } = true;

    [JsonPropertyName("persist_long_term")]
    public bool PersistLongTerm { get; set; } = true;

    [JsonPropertyName("long_term_path")]
    public string LongTermPath { get; set; } = "workspace/memory.md";

    [JsonPropertyName("facts_path")]
    public string FactsPath { get; set; } = "memory/facts.jsonl";

    [JsonPropertyName("episodes_dir")]
    public string EpisodesDir { get; set; } = "memory/episodes";

    [JsonPropertyName("extract_long_term_on_compress")]
    public bool ExtractLongTermOnCompress { get; set; } = true;

    [JsonPropertyName("extract_facts_with_llm")]
    public bool ExtractFactsWithLlm { get; set; } = true;

    [JsonPropertyName("recall_top_k_facts")]
    public int RecallTopKFacts { get; set; } = 12;

    [JsonPropertyName("recall_top_k_episodes")]
    public int RecallTopKEpisodes { get; set; } = 3;

    [JsonPropertyName("recall_max_chars")]
    public int RecallMaxChars { get; set; } = 3500;

    [JsonPropertyName("long_term_max_chars")]
    public int LongTermMaxChars { get; set; } = 12_000;

    [JsonPropertyName("max_facts")]
    public int MaxFacts { get; set; } = 500;

    [JsonPropertyName("working_memory_path")]
    public string WorkingMemoryPath { get; set; } = "memory/working.json";

    /// <summary>Minimum seconds between LLM fact-extraction calls (debounce).</summary>
    [JsonPropertyName("fact_extract_min_interval_seconds")]
    public int FactExtractMinIntervalSeconds { get; set; } = 45;

    /// <summary>Use token estimate (CJK-aware) in addition to char budget.</summary>
    [JsonPropertyName("use_token_estimate")]
    public bool UseTokenEstimate { get; set; } = true;

    /// <summary>Skip re-running identical tool+args within session; reuse prior evidence card.</summary>
    [JsonPropertyName("dedupe_tools")]
    public bool DedupeTools { get; set; } = true;

    /// <summary>Update working memory (goal/findings) with LLM after turns.</summary>
    [JsonPropertyName("update_working_memory")]
    public bool UpdateWorkingMemory { get; set; } = true;

    /// <summary>When two sources disagree on a fact value with similar confidence, queue for user resolve.</summary>
    [JsonPropertyName("queue_fact_conflicts")]
    public bool QueueFactConflicts { get; set; } = true;

    /// <summary>Auto-archive an episode when working status becomes done.</summary>
    [JsonPropertyName("auto_archive_episode_on_done")]
    public bool AutoArchiveEpisodeOnDone { get; set; } = true;

    /// <summary>After LLM compress, patch summary if critical paths/IPs/errors were dropped.</summary>
    [JsonPropertyName("compression_quality_gate")]
    public bool CompressionQualityGate { get; set; } = true;

    public string NormalizedStrategy()
    {
        var s = (Strategy ?? "layered").Trim().ToLowerInvariant();
        return s is "sliding" or "summarize" or "hybrid" or "layered" ? s : "layered";
    }
}
