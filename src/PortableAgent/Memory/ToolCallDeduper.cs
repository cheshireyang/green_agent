using System.Security.Cryptography;
using System.Text;

namespace PortableAgent.Memory;

/// <summary>
/// Detect repeated tool+args within a turn/session and return a short reference
/// instead of re-executing or re-injecting large results.
/// </summary>
public sealed class ToolCallDeduper
{
    private readonly Dictionary<string, (string result, int count, DateTime at)> _map = new(StringComparer.Ordinal);
    private readonly int _maxEntries;

    public ToolCallDeduper(int maxEntries = 64)
    {
        _maxEntries = Math.Max(16, maxEntries);
    }

    public static string Key(string toolName, string argsJson)
    {
        var raw = (toolName ?? "") + "\n" + (argsJson ?? "{}");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();
        return toolName + ":" + hash;
    }

    public bool TryGet(string toolName, string argsJson, out string previousResult, out int hitCount)
    {
        previousResult = "";
        hitCount = 0;
        var k = Key(toolName, argsJson);
        if (!_map.TryGetValue(k, out var v)) return false;
        previousResult = v.result;
        hitCount = v.count;
        return true;
    }

    public void Put(string toolName, string argsJson, string result)
    {
        var k = Key(toolName, argsJson);
        if (_map.TryGetValue(k, out var v))
        {
            _map[k] = (result, v.count + 1, DateTime.UtcNow);
        }
        else
        {
            _map[k] = (result, 1, DateTime.UtcNow);
        }

        if (_map.Count > _maxEntries)
        {
            foreach (var old in _map.OrderBy(kv => kv.Value.at).Take(_map.Count - _maxEntries).Select(kv => kv.Key).ToList())
            {
                _map.Remove(old);
            }
        }
    }

    public void Clear() => _map.Clear();
}
