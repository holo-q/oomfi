namespace Oomfi.Platform;

/// <summary>
/// System.Text.Json -- dynamic dict bridge.
///
/// <para>
/// The ComfyUI JSON world is open-shape: node inputs may be any JSON
/// scalar, array, or object. Python worked with dicts-of-anything; in
/// C# we mirror that by lowering <see cref="JsonElement"/> trees into
/// <see cref="Dictionary{TKey,TValue}"/> / <see cref="List{T}"/> of
/// <c>object?</c>, then writing back out through
/// <see cref="Utf8JsonWriter"/> for serialization.
/// </para>
///
/// <para>This mirrors Python's <c>json.load</c> / <c>json.dump</c> shape
/// as closely as practical — numbers come back as <c>long</c> when
/// integral and <c>double</c> otherwise, to preserve round-trip stability
/// for link tuples (<c>[str, int]</c>) that must stay integer-typed.</para>
/// </summary>
public static class JsonHelpers
{
    /// <summary>Lower a <see cref="JsonElement"/> tree into dict/list/primitive land.</summary>
    public static object? ElementToObject(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                var obj = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var prop in el.EnumerateObject())
                    obj[prop.Name] = ElementToObject(prop.Value);
                return obj;
            case JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in el.EnumerateArray())
                    list.Add(ElementToObject(item));
                return list;
            case JsonValueKind.String:
                return el.GetString();
            case JsonValueKind.Number:
                if (el.TryGetInt64(out var i)) return i < int.MaxValue && i > int.MinValue ? (int)i : i;
                if (el.TryGetDouble(out var d)) return d;
                return el.GetRawText();
            case JsonValueKind.True:  return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Null:  return null;
            default: return null;
        }
    }

    /// <summary>Write an object tree back out through <see cref="Utf8JsonWriter"/>.</summary>
    public static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string s:
                writer.WriteStringValue(s);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case float f:
                writer.WriteNumberValue(f);
                break;
            case double d:
                writer.WriteNumberValue(d);
                break;
            case decimal dec:
                writer.WriteNumberValue(dec);
                break;
            case IReadOnlyDictionary<string, object?> dict:
                writer.WriteStartObject();
                foreach (var (k, v) in dict)
                {
                    writer.WritePropertyName(k);
                    WriteValue(writer, v);
                }
                writer.WriteEndObject();
                break;
            case IEnumerable<object?> list:
                writer.WriteStartArray();
                foreach (var item in list)
                    WriteValue(writer, item);
                writer.WriteEndArray();
                break;
            case JsonElement je:
                je.WriteTo(writer);
                break;
            default:
                // Last-ditch: reflect off known shapes.
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    /// <summary>Best-effort float coercion from the dynamic dict world.</summary>
    public static float? ToFloat(object? v)
    {
        return v switch
        {
            null => null,
            float f => f,
            double d => (float)d,
            int i => i,
            long l => l,
            string s => float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : (float?)null,
            JsonElement je when je.ValueKind == JsonValueKind.Number => (float)je.GetDouble(),
            _ => null,
        };
    }
}
