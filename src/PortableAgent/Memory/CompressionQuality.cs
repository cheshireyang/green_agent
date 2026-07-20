using System.Text;
using System.Text.RegularExpressions;
using PortableAgent.Llm;

namespace PortableAgent.Memory;

/// <summary>
/// Ensures compressed summaries retain critical entities (paths, IPs, errors).
/// </summary>
public static class CompressionQuality
{
    public sealed class EntitySet
    {
        public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Ips { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Urls { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int Count => Paths.Count + Ips.Count + Errors.Count + Urls.Count + Keys.Count;
    }

    public static EntitySet ExtractEntities(IEnumerable<ChatMessage> messages)
    {
        var set = new EntitySet();
        foreach (var m in messages)
        {
            ExtractFromText(ContentStr(m.Content), set);
            if (m.ToolCalls is { Count: > 0 })
            {
                foreach (var tc in m.ToolCalls)
                {
                    ExtractFromText(tc.Function?.Arguments, set);
                    if (!string.IsNullOrWhiteSpace(tc.Function?.Name))
                        set.Keys.Add(tc.Function!.Name!);
                }
            }
        }
        return set;
    }

    public static EntitySet ExtractFromText(string? text, EntitySet? into = null)
    {
        var set = into ?? new EntitySet();
        if (string.IsNullOrWhiteSpace(text)) return set;

        foreach (Match m in Regex.Matches(text, @"[A-Za-z]:\\[^\s""'<>|*?]{2,120}"))
            set.Paths.Add(TrimPath(m.Value));

        foreach (Match m in Regex.Matches(text, @"/(?:home|Users|var|etc|tmp|opt)/[^\s""']{2,100}"))
            set.Paths.Add(m.Value.TrimEnd('.', ',', ';'));

        foreach (Match m in Regex.Matches(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b"))
            set.Ips.Add(m.Value);

        foreach (Match m in Regex.Matches(text, @"https?://[^\s""']{6,120}"))
            set.Urls.Add(m.Value.TrimEnd('.', ',', ')', ']'));

        foreach (Match m in Regex.Matches(text,
                     @"(?im)^.*\b(error|exception|failed|access denied|not found|exit_code:\s*[1-9][0-9]*)\b.*$"))
        {
            var line = m.Value.Trim();
            if (line.Length > 12) set.Errors.Add(line.Length > 180 ? line[..180] + "..." : line);
        }

        // Config-like keys
        foreach (Match m in Regex.Matches(text, @"\b([a-z][a-z0-9_]{2,30})=(?!=)"))
        {
            if (m.Groups[1].Value is not ("http" or "https" or "true" or "false"))
                set.Keys.Add(m.Groups[1].Value);
        }

        return set;
    }

    public static (string summary, bool patched, string report) Enforce(
        string summary,
        EntitySet required,
        int maxMissingToPatch = 24)
    {
        summary ??= "";
        var missingPaths = required.Paths.Where(p => !ContainsLoose(summary, p)).Take(12).ToList();
        var missingIps = required.Ips.Where(ip => !summary.Contains(ip, StringComparison.Ordinal)).Take(8).ToList();
        var missingUrls = required.Urls.Where(u => !summary.Contains(u, StringComparison.OrdinalIgnoreCase)).Take(6).ToList();
        var missingErrors = required.Errors.Where(e => !ContainsLoose(summary, e.Length > 40 ? e[..40] : e)).Take(6).ToList();

        var missingCount = missingPaths.Count + missingIps.Count + missingUrls.Count + missingErrors.Count;
        if (missingCount == 0)
        {
            return (summary, false, "quality_ok");
        }

        if (missingCount > maxMissingToPatch)
        {
            // Too many missing — append compact entity dump from required set.
            var sb = new StringBuilder(summary.TrimEnd());
            sb.AppendLine();
            sb.AppendLine();
            sb.AppendLine("[quality-gate] critical entities preserved from pre-compression context:");
            foreach (var p in required.Paths.Take(15)) sb.AppendLine("- path: " + p);
            foreach (var ip in required.Ips.Take(8)) sb.AppendLine("- ip: " + ip);
            foreach (var u in required.Urls.Take(6)) sb.AppendLine("- url: " + u);
            foreach (var e in required.Errors.Take(6)) sb.AppendLine("- error: " + e);
            return (sb.ToString(), true, $"quality_patched_full missing={missingCount}");
        }

        var patch = new StringBuilder(summary.TrimEnd());
        patch.AppendLine();
        patch.AppendLine();
        patch.AppendLine("[quality-gate] entities missing from LLM summary — restored:");
        foreach (var p in missingPaths) patch.AppendLine("- path: " + p);
        foreach (var ip in missingIps) patch.AppendLine("- ip: " + ip);
        foreach (var u in missingUrls) patch.AppendLine("- url: " + u);
        foreach (var e in missingErrors) patch.AppendLine("- error: " + e);
        return (patch.ToString(), true, $"quality_patched missing={missingCount}");
    }

    private static bool ContainsLoose(string hay, string needle)
    {
        if (string.IsNullOrWhiteSpace(needle)) return true;
        if (hay.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        // path leaf match
        try
        {
            var leaf = Path.GetFileName(needle.TrimEnd('\\', '/'));
            if (!string.IsNullOrWhiteSpace(leaf) && leaf.Length >= 4 &&
                hay.Contains(leaf, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch { /* ignore */ }
        return false;
    }

    private static string TrimPath(string p)
        => p.TrimEnd('.', ',', ';', ')', ']', '"', '\'');

    private static string ContentStr(object? content)
    {
        if (content is null) return "";
        if (content is string s) return s;
        if (content is System.Text.Json.JsonElement je)
            return je.ValueKind == System.Text.Json.JsonValueKind.String ? (je.GetString() ?? "") : je.GetRawText();
        return content.ToString() ?? "";
    }
}
