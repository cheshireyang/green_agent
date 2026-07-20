using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public static class ToolEvidenceFolder
{
    public sealed class FoldResult
    {
        public required string Card { get; init; }
        public string? EvidencePath { get; init; }
        public int OriginalChars { get; init; }
    }

    public static FoldResult Fold(
        AgentPaths paths,
        MemorySettings settings,
        string toolName,
        string argsJson,
        string result,
        bool force = false)
    {
        result ??= "";
        var keep = Math.Max(200, settings.ToolResultKeepChars);
        if (!force && !settings.FoldToolsImmediately && result.Length <= keep)
        {
            return new FoldResult { Card = result, OriginalChars = result.Length };
        }

        if (!settings.CompactToolResults && !settings.FoldToolsImmediately && result.Length <= keep * 2)
        {
            return new FoldResult { Card = result, OriginalChars = result.Length };
        }

        string? evidencePath = null;
        if (settings.PersistToolEvidence && result.Length > keep)
        {
            try
            {
                var dir = paths.Resolve(settings.ToolEvidenceDir, "logs/tool-evidence");
                Directory.CreateDirectory(dir);
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(toolName + argsJson + result.Length)))[..10].ToLowerInvariant();
                var file = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Sanitize(toolName)}-{hash}.txt");
                var header = $"tool={toolName}\nargs={argsJson}\n---\n";
                File.WriteAllText(file, header + result, new UTF8Encoding(false));
                evidencePath = file;
            }
            catch
            {
                evidencePath = null;
            }
        }

        var digest = BuildDigest(toolName, result, keep);
        var card = new StringBuilder();
        card.AppendLine($"[tool_evidence] {toolName}");
        card.AppendLine($"status: {(LooksLikeError(result) ? "error_or_nonzero" : "ok")}");
        card.AppendLine($"original_chars: {result.Length}");
        if (evidencePath is not null) card.AppendLine($"full_log: {evidencePath}");
        card.AppendLine("digest:");
        card.AppendLine(digest);
        return new FoldResult
        {
            Card = card.ToString().TrimEnd(),
            EvidencePath = evidencePath,
            OriginalChars = result.Length
        };
    }

    private static string BuildDigest(string toolName, string result, int keep)
    {
        // Prefer error-ish lines and head/tail samples.
        var lines = result.Replace("\r\n", "\n").Split('\n');
        var important = new List<string>();
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (t.Length == 0) continue;
            if (Regex.IsMatch(t, @"error|exception|fail|denied|not found|exit_code:\s*[1-9]", RegexOptions.IgnoreCase))
            {
                important.Add(t);
                if (important.Count >= 8) break;
            }
        }

        var sb = new StringBuilder();
        if (important.Count > 0)
        {
            sb.AppendLine("key_lines:");
            foreach (var l in important) sb.AppendLine("- " + Truncate(l, 220));
        }

        var head = Truncate(string.Join("\n", lines.Take(12)), keep / 2);
        var tail = lines.Length > 20 ? Truncate(string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 8))), keep / 3) : "";
        sb.AppendLine("head:");
        sb.AppendLine(head);
        if (!string.IsNullOrWhiteSpace(tail))
        {
            sb.AppendLine("tail:");
            sb.AppendLine(tail);
        }

        // Paths / IPs light extract
        var paths = Regex.Matches(result, @"[A-Za-z]:\\[^\s""']{3,120}|/[^\s""']{3,120}")
            .Select(m => m.Value).Distinct().Take(6).ToList();
        if (paths.Count > 0)
        {
            sb.AppendLine("paths:");
            foreach (var p in paths) sb.AppendLine("- " + p);
        }

        var text = sb.ToString();
        return text.Length <= keep ? text : text[..keep] + "\n...";
    }

    private static bool LooksLikeError(string result)
        => Regex.IsMatch(result, @"exit_code:\s*[1-9]|Exception|ERROR|Traceback|denied", RegexOptions.IgnoreCase);

    private static string Sanitize(string name)
    {
        var s = Regex.Replace(name, @"[^A-Za-z0-9_-]+", "_");
        return string.IsNullOrWhiteSpace(s) ? "tool" : s.Length > 40 ? s[..40] : s;
    }

    private static string Truncate(string s, int n)
        => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "...");
}
