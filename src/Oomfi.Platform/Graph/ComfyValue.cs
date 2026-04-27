using System.Globalization;
using System.Text.Json.Nodes;

namespace Oomfi.Platform.Graph;

/// <summary>
/// Typed representation of ComfyUI's open JSON value space.
///
/// <para>
/// Comfy prompts intentionally carry scalars, nested arrays/objects, and the
/// special workflow link tuple <c>[source_node_id, output_index]</c> in input
/// field positions. Generic JSON values keep arrays literal; prompt-input
/// ingress opts into tuple interpretation so widget values cannot silently
/// collapse into graph edges.
/// </para>
/// </summary>
[JsonConverter(typeof(ComfyValueJsonConverter))]
public abstract record ComfyValue
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.comfy.value");

    public sealed record Null : ComfyValue;

    public sealed record Bool(bool Value) : ComfyValue;

    public sealed record Number(double Value, bool Integral) : ComfyValue;

    public sealed record Text(string Value) : ComfyValue;

    public sealed record Array(IReadOnlyList<ComfyValue> Items) : ComfyValue;

    public sealed record Object(IReadOnlyDictionary<string, ComfyValue> Properties) : ComfyValue;

    /// <summary>Workflow link reference: [source_node_id, output_index].</summary>
    public sealed record Link(string SourceNodeId, int OutputIndex) : ComfyValue;

    public static ComfyValue FromJson(JsonNode? node)
    {
        if (node is null) return new Null();

        using JsonDocument doc   = JsonDocument.Parse(node.ToJsonString());
        ComfyValue         value = FromElement(doc.RootElement);
        _trace.TraceBoundary("comfy.value.load", $"kind={value.GetType().Name}");
        return value;
    }

    public static ComfyValue FromPromptInputJson(JsonNode? node)
    {
        if (node is null) return new Null();

        using JsonDocument doc   = JsonDocument.Parse(node.ToJsonString());
        ComfyValue         value = FromPromptInputElement(doc.RootElement);
        _trace.TraceBoundary("comfy.input.load", $"kind={value.GetType().Name}");
        return value;
    }

    public JsonNode? ToJson()
    {
        JsonNode? node = ToJsonNode();
        _trace.TraceBoundary("comfy.value.encode", $"kind={GetType().Name}");
        return node;
    }

    internal static ComfyValue FromElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null   => new Null(),
        JsonValueKind.True   => new Bool(true),
        JsonValueKind.False  => new Bool(false),
        JsonValueKind.Number => ReadNumber(el),
        JsonValueKind.String => new Text(el.GetString() ?? string.Empty),
        JsonValueKind.Array  => ReadArray(el),
        JsonValueKind.Object => ReadObject(el),
        var _                => new Null()
    };

    internal static ComfyValue FromPromptInputElement(JsonElement el) =>
        TryReadLinkTuple(el, out Link? link) ? link! : FromElement(el);

    private static Number ReadNumber(JsonElement el)
    {
        string raw      = el.GetRawText();
        bool integral = raw.IndexOfAny(['.', 'e', 'E']) < 0;
        return new Number(el.GetDouble(), integral);
    }

    private static ComfyValue ReadArray(JsonElement el)
    {
        List<JsonElement> items = el.EnumerateArray().ToList();
        return new Array(items.Select(FromElement).ToList());
    }

    private static bool TryReadLinkTuple(JsonElement el, out Link? link)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            List<JsonElement> items = el.EnumerateArray().ToList();
            if (items.Count == 2 &&
                items[0].ValueKind == JsonValueKind.String &&
                IsJsonInt32(items[1], out int outputIndex))
            {
                link = new Link(items[0].GetString() ?? string.Empty, outputIndex);
                return true;
            }
        }

        link = null;
        return false;
    }

    private static bool IsJsonInt32(JsonElement el, out int value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value))
            return el.GetRawText().IndexOfAny(['.', 'e', 'E']) < 0;
        value = default;
        return false;
    }

    private static Object ReadObject(JsonElement el)
    {
        Dictionary<string, ComfyValue> props = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in el.EnumerateObject())
            props[prop.Name] = FromElement(prop.Value);
        return new Object(props);
    }

    private JsonNode? ToJsonNode() => this switch
    {
        Null   => null,
        Bool b => JsonValue.Create(b.Value),
        Number n when n.Integral && n.Value >= long.MinValue && n.Value <= long.MaxValue =>
            JsonValue.Create(Convert.ToInt64(n.Value, CultureInfo.InvariantCulture)),
        Number n => JsonValue.Create(n.Value),
        Text t   => JsonValue.Create(t.Value),
        Link l   => new JsonArray(JsonValue.Create(l.SourceNodeId), JsonValue.Create(l.OutputIndex)),
        Array a  => ToJsonArray(a.Items),
        Object o => ToJsonObject(o.Properties),
        var _    => null
    };

    private static JsonArray ToJsonArray(IReadOnlyList<ComfyValue> items)
    {
        JsonArray arr = new();
        foreach (ComfyValue item in items)
            arr.Add(item.ToJsonNode());
        return arr;
    }

    private static JsonObject ToJsonObject(IReadOnlyDictionary<string, ComfyValue> props)
    {
        JsonObject obj = new();
        foreach ((string key, ComfyValue value) in props)
            obj[key] = value.ToJsonNode();
        return obj;
    }
}

internal sealed class ComfyValueJsonConverter : JsonConverter<ComfyValue>
{
    public override ComfyValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using JsonDocument doc = JsonDocument.ParseValue(ref reader);
        return ComfyValue.FromElement(doc.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, ComfyValue value, JsonSerializerOptions options)
    {
        JsonNode? node = value.ToJson();
        if (node is null) writer.WriteNullValue();
        else node.WriteTo(writer, options);
    }
}
