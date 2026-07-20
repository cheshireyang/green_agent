using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PortableAgent.Core;

namespace PortableAgent.Mcp;

/// <summary>
/// Minimal MCP client over stdio (JSON-RPC 2.0, Content-Length framing preferred; newline JSON fallback).
/// </summary>
public sealed class McpStdioClient : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _nextId = 1;
    private Task? _readLoop;
    private readonly StringBuilder _lineBuffer = new();
    private readonly List<byte> _byteBuffer = new();

    public string ServerName { get; }
    public bool IsRunning => !_process.HasExited;

    private McpStdioClient(string serverName, Process process)
    {
        ServerName = serverName;
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
    }

    public static async Task<McpStdioClient> StartAsync(string serverName, McpServerConfig config, AgentPaths paths, CancellationToken ct)
    {
        if (!string.Equals(config.Transport, "stdio", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException($"Transport '{config.Transport}' is not supported in v1 (stdio only).");
        }

        if (string.IsNullOrWhiteSpace(config.Command))
        {
            throw new InvalidOperationException($"MCP server '{serverName}' has empty command.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = paths.ExpandVars(config.Command),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = Encoding.UTF8
        };

        foreach (var arg in config.Args)
        {
            psi.ArgumentList.Add(paths.ExpandVars(arg));
        }

        if (!string.IsNullOrWhiteSpace(config.Cwd))
        {
            psi.WorkingDirectory = paths.Resolve(config.Cwd!, ".");
        }
        else
        {
            psi.WorkingDirectory = paths.Root;
        }

        foreach (var kv in config.Env)
        {
            psi.Environment[kv.Key] = paths.ExpandVars(kv.Value);
        }

        // Helpful defaults
        psi.Environment["AGENT_ROOT"] = paths.Root;
        psi.Environment["MCP_DIR"] = paths.McpDir;
        psi.Environment["WORKSPACE"] = paths.WorkspaceDir;

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start MCP server '{serverName}'.");
        }

        // Drain stderr so the pipe never blocks.
        _ = Task.Run(async () =>
        {
            try
            {
                while (!process.HasExited)
                {
                    var line = await process.StandardError.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                }
            }
            catch { /* ignore */ }
        }, CancellationToken.None);

        var client = new McpStdioClient(serverName, process);
        client._readLoop = Task.Run(() => client.ReadLoopAsync(client._cts.Token), CancellationToken.None);

        await client.InitializeAsync(ct).ConfigureAwait(false);
        return client;
    }

    private async Task InitializeAsync(CancellationToken ct)
    {
        var initParams = new JsonObject
        {
            ["protocolVersion"] = "2024-11-05",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject
            {
                ["name"] = "PortableAgentPRO",
                ["version"] = "1.0.0"
            }
        };

        _ = await RequestAsync("initialize", initParams, ct).ConfigureAwait(false);
        await NotifyAsync("notifications/initialized", new JsonObject(), ct).ConfigureAwait(false);
    }

    public async Task<List<McpToolInfo>> ListToolsAsync(CancellationToken ct)
    {
        var result = await RequestAsync("tools/list", new JsonObject(), ct).ConfigureAwait(false);
        var tools = new List<McpToolInfo>();
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("tools", out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name)) continue;
                string? desc = item.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()
                    : null;
                JsonElement? schema = item.TryGetProperty("inputSchema", out var s) ? s.Clone() : null;
                tools.Add(new McpToolInfo
                {
                    ServerName = ServerName,
                    ToolName = name,
                    QualifiedName = McpNaming.Qualify(ServerName, name),
                    Description = desc,
                    InputSchema = schema
                });
            }
        }

        return tools;
    }

    public async Task<string> CallToolAsync(string toolName, JsonNode? arguments, int maxChars, CancellationToken ct)
    {
        var callParams = new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = arguments ?? new JsonObject()
        };

        var result = await RequestAsync("tools/call", callParams, ct).ConfigureAwait(false);
        var text = result.GetRawText();
        // Prefer content[].text if present
        if (result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var c in content.EnumerateArray())
            {
                if (c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    parts.Add(t.GetString() ?? "");
                }
                else
                {
                    parts.Add(c.GetRawText());
                }
            }

            text = string.Join("\n", parts);
        }

        if (text.Length > maxChars)
        {
            text = text[..maxChars] + $"\n...[truncated {text.Length - maxChars} chars]";
        }

        return text;
    }

    private async Task<JsonElement> RequestAsync(string method, JsonNode? parameters, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var msg = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (parameters is not null) msg["params"] = parameters;

        await WriteMessageAsync(msg, ct).ConfigureAwait(false);

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var reg2 = linked.Token.Register(() => tcs.TrySetException(new TimeoutException($"MCP request timeout: {method}")));

        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task NotifyAsync(string method, JsonNode? parameters, CancellationToken ct)
    {
        var msg = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method
        };
        if (parameters is not null) msg["params"] = parameters;
        await WriteMessageAsync(msg, ct).ConfigureAwait(false);
    }

    private async Task WriteMessageAsync(JsonObject msg, CancellationToken ct)
    {
        var json = msg.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        var payload = Encoding.UTF8.GetBytes(json);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stdin.WriteAsync(header, ct).ConfigureAwait(false);
            await _stdin.WriteAsync(payload, ct).ConfigureAwait(false);
            await _stdin.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested && !_process.HasExited)
            {
                var read = await _stdout.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read <= 0) break;
                for (var i = 0; i < read; i++) _byteBuffer.Add(buffer[i]);
                ProcessByteBuffer();
            }
        }
        catch (OperationCanceledException)
        {
            // normal
        }
        catch
        {
            // connection closed
        }
        finally
        {
            foreach (var kv in _pending)
            {
                kv.Value.TrySetException(new IOException($"MCP server '{ServerName}' disconnected."));
            }
        }
    }

    private void ProcessByteBuffer()
    {
        while (true)
        {
            // Try Content-Length framing first.
            var headerEnd = IndexOf(_byteBuffer, "\r\n\r\n"u8.ToArray());
            if (headerEnd >= 0)
            {
                var headerText = Encoding.ASCII.GetString(_byteBuffer.GetRange(0, headerEnd).ToArray());
                var match = System.Text.RegularExpressions.Regex.Match(headerText, @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var len))
                {
                    var total = headerEnd + 4 + len;
                    if (_byteBuffer.Count < total) return;
                    var body = _byteBuffer.GetRange(headerEnd + 4, len).ToArray();
                    _byteBuffer.RemoveRange(0, total);
                    HandleJson(Encoding.UTF8.GetString(body));
                    continue;
                }
            }

            // Fallback: newline-delimited JSON
            var nl = _byteBuffer.IndexOf((byte)'\n');
            if (nl < 0) return;
            var lineBytes = _byteBuffer.GetRange(0, nl).ToArray();
            _byteBuffer.RemoveRange(0, nl + 1);
            var line = Encoding.UTF8.GetString(lineBytes).Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('{'))
            {
                HandleJson(line);
            }
        }
    }

    private static int IndexOf(List<byte> data, byte[] pattern)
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

    private void HandleJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl))
            {
                var id = idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32() :
                    (idEl.ValueKind == JsonValueKind.String && int.TryParse(idEl.GetString(), out var i) ? i : -1);
                if (id >= 0 && _pending.TryGetValue(id, out var tcs))
                {
                    if (root.TryGetProperty("error", out var err))
                    {
                        tcs.TrySetException(new InvalidOperationException(err.GetRawText()));
                    }
                    else if (root.TryGetProperty("result", out var result))
                    {
                        tcs.TrySetResult(result.Clone());
                    }
                    else
                    {
                        tcs.TrySetResult(default);
                    }
                }
            }
            // notifications ignored
        }
        catch
        {
            // ignore malformed
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { /* ignore */ }
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(true);
            }
        }
        catch { /* ignore */ }

        try { _process.Dispose(); } catch { /* ignore */ }
        _writeLock.Dispose();
        _cts.Dispose();
        if (_readLoop is not null)
        {
            try { await _readLoop.ConfigureAwait(false); } catch { /* ignore */ }
        }
    }
}
