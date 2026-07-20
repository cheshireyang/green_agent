using System.Text;
using PortableAgent.Core;

namespace PortableAgent.Memory;

public sealed class LongTermMemoryStore
{
    private readonly AgentPaths _paths;
    private readonly MemorySettings _settings;

    public LongTermMemoryStore(AgentPaths paths, MemorySettings settings)
    {
        _paths = paths;
        _settings = settings;
    }

    public string ResolvePath()
    {
        var rel = string.IsNullOrWhiteSpace(_settings.LongTermPath)
            ? "workspace/memory.md"
            : _settings.LongTermPath;
        return _paths.Resolve(rel, "workspace/memory.md");
    }

    public bool Exists() => File.Exists(ResolvePath());

    public string Read()
    {
        var path = ResolvePath();
        if (!File.Exists(path)) return "";
        try
        {
            var text = File.ReadAllText(path);
            if (text.Length > _settings.LongTermMaxChars)
            {
                // Keep the tail (newest notes) when file grows too large.
                text = text[^_settings.LongTermMaxChars..];
                var cut = text.IndexOf('\n');
                if (cut > 0 && cut < 200) text = text[(cut + 1)..];
                text = "...[older memory truncated]...\n" + text;
            }
            return text.Trim();
        }
        catch
        {
            return "";
        }
    }

    public void Write(string content)
    {
        var path = ResolvePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var body = content?.TrimEnd() ?? "";
        if (body.Length > _settings.LongTermMaxChars)
        {
            body = body[^_settings.LongTermMaxChars..];
        }
        File.WriteAllText(path, body + Environment.NewLine, new UTF8Encoding(false));
    }

    public void Clear()
    {
        var path = ResolvePath();
        if (File.Exists(path)) File.Delete(path);
    }

    public void AppendSection(string title, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return;
        var path = ResolvePath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var sb = new StringBuilder();
        if (File.Exists(path))
        {
            sb.Append(File.ReadAllText(path).TrimEnd());
            sb.AppendLine();
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("# Agent Long-term Memory");
            sb.AppendLine();
        }

        sb.AppendLine("## " + (string.IsNullOrWhiteSpace(title) ? DateTime.Now.ToString("yyyy-MM-dd HH:mm") : title));
        sb.AppendLine();
        sb.AppendLine(body.Trim());
        sb.AppendLine();

        var text = sb.ToString();
        if (text.Length > _settings.LongTermMaxChars)
        {
            text = text[^_settings.LongTermMaxChars..];
            var cut = text.IndexOf('\n');
            if (cut > 0) text = "...[older memory truncated]...\n" + text[(cut + 1)..];
        }

        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    public string FormatForSystemPrompt()
    {
        if (!_settings.PersistLongTerm) return "";
        var mem = Read();
        if (string.IsNullOrWhiteSpace(mem)) return "";
        return "\n\n## Long-term memory (durable across sessions)\n" +
               "Use these notes when relevant. Do not invent facts not listed here.\n\n" +
               mem;
    }
}
