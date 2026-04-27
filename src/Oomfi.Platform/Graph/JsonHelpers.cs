using System.Text.Json.Nodes;

namespace Oomfi.Platform.Graph;

/// <summary>
/// System.Text.Json bridge helpers for non-Comfy seams.
///
/// <para>
/// Comfy prompt values are now owned by <see cref="ComfyValue"/> and
/// <see cref="ComfyPromptDocument"/>. The helpers left here are only for
/// temporary integration boundaries that still speak legacy dictionaries
/// or for non-Comfy JSON details such as node positions.
/// </para>
/// </summary>
public static class JsonHelpers
{
    /// <summary>Best-effort float coercion for metadata such as pos/size.</summary>
    public static float? ToFloat(JsonNode? v)
    {
        return v switch
        {
            null                                                      => null,
            JsonValue value when value.TryGetValue<float>(out float f)  => f,
            JsonValue value when value.TryGetValue<double>(out double d) => (float)d,
            JsonValue value when value.TryGetValue<int>(out int i)    => i,
            JsonValue value when value.TryGetValue<long>(out long l)   => l,
            JsonValue value when value.TryGetValue<string>(out string? s) =>
                float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) ? r : null,
            var _ => null
        };
    }

    public static JsonNode? LegacyObjectToJsonNode(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case JsonNode node:
                return node.DeepClone();
            case JsonElement element:
                return JsonNode.Parse(element.GetRawText());
            case string s:
                return JsonValue.Create(s);
            case bool b:
                return JsonValue.Create(b);
            case int i:
                return JsonValue.Create(i);
            case long l:
                return JsonValue.Create(l);
            case float f:
                return JsonValue.Create(f);
            case double d:
                return JsonValue.Create(d);
            case decimal d:
                return JsonValue.Create(d);
            case IReadOnlyDictionary<string, object?> dict:
                JsonObject obj = new();
                foreach ((string key, object? child) in dict)
                    obj[key] = LegacyObjectToJsonNode(child);
                return obj;
            case IEnumerable<object?> list:
                JsonArray arr = new();
                foreach (object? item in list)
                    arr.Add(LegacyObjectToJsonNode(item));
                return arr;
            default:
                return JsonValue.Create(value.ToString());
        }
    }

    public static Dictionary<string, object?> JsonObjectToLegacyDictionary(JsonObject obj)
    {
        Dictionary<string, object?> result = new(StringComparer.Ordinal);
        foreach ((string key, JsonNode? value) in obj)
            result[key] = JsonNodeToLegacyObject(value);
        return result;
    }

    public static object? JsonNodeToLegacyObject(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonObject obj) return JsonObjectToLegacyDictionary(obj);
        if (node is JsonArray arr) return arr.Select(JsonNodeToLegacyObject).ToList();
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out bool b)) return b;
            if (value.TryGetValue<int>(out int i)) return i;
            if (value.TryGetValue<long>(out long l)) return l;
            if (value.TryGetValue<double>(out double d)) return d;
            if (value.TryGetValue<string>(out string? s)) return s;
        }
        return null;
    }
}
