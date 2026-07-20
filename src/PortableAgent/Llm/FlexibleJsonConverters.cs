using System.Text.Json;
using System.Text.Json.Serialization;

namespace PortableAgent.Llm;

/// <summary>
/// Some providers return tool arguments as a JSON object; OpenAI uses a string.
/// </summary>
public sealed class ToolArgumentsConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString() ?? "{}";
            case JsonTokenType.StartObject:
            case JsonTokenType.StartArray:
                using (var doc = JsonDocument.ParseValue(ref reader))
                {
                    return doc.RootElement.GetRawText();
                }
            case JsonTokenType.Null:
                return "{}";
            default:
                reader.Skip();
                return "{}";
        }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(string.IsNullOrWhiteSpace(value) ? "{}" : value);
    }
}

/// <summary>
/// Normalize message content to string when possible (providers may return null / string / array).
/// </summary>
public sealed class MessageContentConverter : JsonConverter<object?>
{
    public override object? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.StartArray:
            case JsonTokenType.StartObject:
                using (var doc = JsonDocument.ParseValue(ref reader))
                {
                    // Multimodal content arrays: extract text parts.
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        var parts = new List<string>();
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.Object &&
                                item.TryGetProperty("text", out var t) &&
                                t.ValueKind == JsonValueKind.String)
                            {
                                parts.Add(t.GetString() ?? "");
                            }
                            else if (item.ValueKind == JsonValueKind.String)
                            {
                                parts.Add(item.GetString() ?? "");
                            }
                        }
                        return string.Join("\n", parts);
                    }
                    return doc.RootElement.GetRawText();
                }
            default:
                return reader.GetString();
        }
    }

    public override void Write(Utf8JsonWriter writer, object? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        if (value is string s)
        {
            writer.WriteStringValue(s);
            return;
        }

        if (value is JsonElement je)
        {
            je.WriteTo(writer);
            return;
        }

        JsonSerializer.Serialize(writer, value, options);
    }
}
