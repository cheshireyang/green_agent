using System.Text;
using System.Text.Json;

namespace PortableAgent.Core;

public sealed class EventLogger
{
    private readonly string _path;
    private readonly object _gate = new();

    public EventLogger(AgentPaths paths)
    {
        _path = paths.EventsLogPath;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    public void Write(object payload)
    {
        try
        {
            var dict = new Dictionary<string, object?>();
            foreach (var prop in payload.GetType().GetProperties())
            {
                dict[prop.Name] = prop.GetValue(payload);
            }

            // Prefer anonymous / dictionary-like via serialize directly.
            var json = JsonSerializer.Serialize(payload, JsonOptions.Compact);
            // Attach time if not present.
            if (!json.Contains("\"time\"", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(json);
                var map = new Dictionary<string, JsonElement>();
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    map[p.Name] = p.Value.Clone();
                }

                var envelope = new Dictionary<string, object?>();
                foreach (var kv in map)
                {
                    envelope[kv.Key] = kv.Value;
                }

                envelope["time"] = DateTime.UtcNow.ToString("o");
                json = JsonSerializer.Serialize(envelope, JsonOptions.Compact);
            }

            lock (_gate)
            {
                File.AppendAllText(_path, json + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch
        {
            // logging must never crash the agent
        }
    }
}
