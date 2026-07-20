using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Minimal MCP stdio echo server for offline PRO validation.
Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);

var stdin = Console.OpenStandardInput();
var stdout = Console.OpenStandardOutput();
var buffer = new List<byte>();
var tmp = new byte[4096];

while (true)
{
    var read = stdin.Read(tmp, 0, tmp.Length);
    if (read <= 0) break;
    for (var i = 0; i < read; i++) buffer.Add(tmp[i]);

    while (TryExtractMessage(buffer, out var json))
    {
        Handle(json, stdout);
    }
}

static bool TryExtractMessage(List<byte> buffer, out string json)
{
    json = "";
    var headerEnd = IndexOf(buffer, "\r\n\r\n"u8.ToArray());
    if (headerEnd < 0)
    {
        // newline fallback
        var nl = buffer.IndexOf((byte)'\n');
        if (nl < 0) return false;
        var line = Encoding.UTF8.GetString(buffer.GetRange(0, nl).ToArray()).Trim();
        buffer.RemoveRange(0, nl + 1);
        if (line.Length == 0) return false;
        json = line;
        return true;
    }

    var header = Encoding.ASCII.GetString(buffer.GetRange(0, headerEnd).ToArray());
    var m = System.Text.RegularExpressions.Regex.Match(header, @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    if (!m.Success) return false;
    var len = int.Parse(m.Groups[1].Value);
    var total = headerEnd + 4 + len;
    if (buffer.Count < total) return false;
    json = Encoding.UTF8.GetString(buffer.GetRange(headerEnd + 4, len).ToArray());
    buffer.RemoveRange(0, total);
    return true;
}

static int IndexOf(List<byte> data, byte[] pattern)
{
    for (var i = 0; i <= data.Count - pattern.Length; i++)
    {
        var ok = true;
        for (var j = 0; j < pattern.Length; j++)
        {
            if (data[i + j] != pattern[j]) { ok = false; break; }
        }
        if (ok) return i;
    }
    return -1;
}

static void Handle(string json, Stream stdout)
{
    using var doc = JsonDocument.Parse(json);
    var root = doc.RootElement;
    if (!root.TryGetProperty("method", out var methodEl)) return;
    var method = methodEl.GetString() ?? "";
    var hasId = root.TryGetProperty("id", out var idEl);

    if (method == "initialize" && hasId)
    {
        WriteResult(stdout, idEl, new JsonObject
        {
            ["protocolVersion"] = "2024-11-05",
            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
            ["serverInfo"] = new JsonObject { ["name"] = "mcp-echo", ["version"] = "1.0.0" }
        });
        return;
    }

    if (method == "notifications/initialized") return;

    if (method == "tools/list" && hasId)
    {
        WriteResult(stdout, idEl, new JsonObject
        {
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = "echo",
                    ["description"] = "Echo back a text message.",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["text"] = new JsonObject { ["type"] = "string" }
                        },
                        ["required"] = new JsonArray("text")
                    }
                },
                new JsonObject
                {
                    ["name"] = "ping",
                    ["description"] = "Return pong.",
                    ["inputSchema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    }
                }
            }
        });
        return;
    }

    if (method == "tools/call" && hasId)
    {
        var name = root.GetProperty("params").GetProperty("name").GetString();
        var args = root.GetProperty("params").TryGetProperty("arguments", out var a) ? a : default;
        string text;
        if (name == "ping") text = "pong";
        else if (name == "echo")
        {
            text = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("text", out var t)
                ? t.GetString() ?? ""
                : "";
            text = "echo: " + text;
        }
        else text = "unknown tool";

        WriteResult(stdout, idEl, new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = text }
            }
        });
    }
}

static void WriteResult(Stream stdout, JsonElement idEl, JsonNode result)
{
    var msg = new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32() : idEl.GetString(),
        ["result"] = result
    };
    var body = Encoding.UTF8.GetBytes(msg.ToJsonString());
    var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
    stdout.Write(header, 0, header.Length);
    stdout.Write(body, 0, body.Length);
    stdout.Flush();
}
