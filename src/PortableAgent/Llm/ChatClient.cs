using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PortableAgent.Core;

namespace PortableAgent.Llm;

public sealed class ChatClient
{
    private readonly HttpClient _http;

    public ChatClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };
        _http = new HttpClient(handler);
    }

    public async Task<ChatCompletionResponse> CompleteAsync(
        AgentConfig config,
        List<ChatMessage> messages,
        List<ToolDefinition> tools,
        CancellationToken ct,
        bool allowTools = true)
    {
        var baseUrl = (config.BaseUrl ?? "").TrimEnd('/');
        var uri = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl + "/chat/completions";

        // Normalize messages for strict providers (Moonshot/Kimi etc.)
        var normalized = NormalizeMessages(messages);

        var useTools = allowTools && tools.Count > 0;
        var body = new ChatCompletionRequest
        {
            Model = config.Model,
            Messages = normalized,
            Temperature = config.Temperature,
            Tools = useTools ? tools : null,
            ToolChoice = useTools ? "auto" : null
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, uri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        }

        var json = JsonSerializer.Serialize(body, ChatJson.Options);
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, config.RequestTimeoutSeconds)));

        using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
        var respText = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"API {(int)resp.StatusCode} {resp.ReasonPhrase}: {Truncate(respText, 2000)}");
        }

        var parsed = JsonSerializer.Deserialize<ChatCompletionResponse>(respText, ChatJson.Options)
                     ?? throw new InvalidOperationException("Empty API response.");
        return parsed;
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    private static List<ChatMessage> NormalizeMessages(List<ChatMessage> messages)
    {
        var list = new List<ChatMessage>(messages.Count);
        foreach (var m in messages)
        {
            var content = NormalizeContent(m.Content);
            // Assistant messages that only call tools: some APIs reject missing content.
            if (m.Role == "assistant" && m.ToolCalls is { Count: > 0 } && content is null)
            {
                content = "";
            }

            list.Add(new ChatMessage
            {
                Role = m.Role,
                Content = content,
                ToolCalls = m.ToolCalls,
                ToolCallId = m.ToolCallId,
                Name = m.Name
            });
        }
        return list;
    }

    private static object? NormalizeContent(object? content)
    {
        if (content is null) return null;
        if (content is string s) return s;
        if (content is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Null => null,
                _ => je.GetRawText()
            };
        }
        return content.ToString();
    }
}
