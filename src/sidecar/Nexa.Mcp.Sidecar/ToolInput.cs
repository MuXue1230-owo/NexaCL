using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Nexa.Core.Media;

namespace Nexa.Mcp.Sidecar;

// Preserve .NET file timestamps and revisions when a JS client round-trips a result.
internal sealed class ExactLongConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number ? reader.GetInt64() :
        long.TryParse(reader.GetString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
    {
        if (value is >= -9007199254740991 and <= 9007199254740991) writer.WriteNumberValue(value);
        else writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}

internal sealed class ImageSummaryConverter : JsonConverter<PngImage>
{
    public override PngImage Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new JsonException();
    public override void Write(Utf8JsonWriter writer, PngImage image, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("width", image.Width);
        writer.WriteNumber("height", image.Height);
        writer.WriteEndObject();
    }
}

internal static class ToolInput
{
    internal static T Parse<T>(JsonElement args, JsonElement schema, JsonTypeInfo<T> info)
    {
        var node = JsonNode.Parse(args.GetRawText()) ?? throw new JsonException();
        Validate(node, schema);
        return node.Deserialize(info) ?? throw new JsonException();
    }

    // Accept only the generated subset of JSON Schema, including the same defaults as the domain records.
    internal static void Validate(JsonNode? node, JsonElement schema)
    {
        if (schema.TryGetProperty("anyOf", out var nullable))
        {
            if (node is null) return;
            schema = nullable[0];
        }
        if (node is null) throw new JsonException();
        var type = schema.GetProperty("type");
        if (type.ValueKind == JsonValueKind.Array)
        {
            if (node.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)) throw new JsonException();
            return; // ExactLongConverter checks the integer syntax and range.
        }
        switch (type.GetString())
        {
            case "object" when node is JsonObject data:
                if (data.Count > 4096) throw new JsonException();
                var other = schema.GetProperty("additionalProperties");
                if (other.ValueKind == JsonValueKind.Object)
                {
                    foreach (var pair in data) Validate(pair.Value, other);
                    return;
                }
                var props = schema.GetProperty("properties");
                foreach (var key in schema.GetProperty("required").EnumerateArray())
                    if (!data.ContainsKey(key.GetString()!)) throw new JsonException();
                foreach (var pair in data)
                {
                    if (!props.TryGetProperty(pair.Key, out var prop)) throw new JsonException();
                    Validate(pair.Value, prop);
                }
                foreach (var prop in props.EnumerateObject())
                    if (!data.ContainsKey(prop.Name) && prop.Value.TryGetProperty("default", out var value))
                        data.Add(prop.Name, JsonNode.Parse(value.GetRawText()));
                return;
            case "array" when node is JsonArray list && list.Count <= schema.GetProperty("maxItems").GetInt32():
                foreach (var entry in list) Validate(entry, schema.GetProperty("items"));
                return;
            case "string" when node.GetValueKind() == JsonValueKind.String:
                if (schema.TryGetProperty("enum", out var options)
                    && !options.EnumerateArray().Any(item => item.ValueEquals(node.GetValue<string>()))) throw new JsonException();
                return;
            case "boolean" when node.GetValueKind() is JsonValueKind.True or JsonValueKind.False:
            case "integer" or "number" when node.GetValueKind() == JsonValueKind.Number:
                return;
            default: throw new JsonException();
        }
    }
}
