using System.Text.Json.Nodes;

namespace Oomfi.Platform.Net.Client;

internal static class ComfyJson
{
    public static JsonObject AsObject(JsonNode? node)
        => node as JsonObject ?? new JsonObject();

    public static JsonObject? CloneObject(JsonNode? node)
        => node is JsonObject obj ? (JsonObject)obj.DeepClone() : null;

    public static JsonArray CloneArray(JsonNode? node)
        => node is JsonArray arr ? (JsonArray)arr.DeepClone() : new JsonArray();

    public static string String(JsonObject obj, string key, string fallback = "")
        => obj[key]?.GetValue<string>() ?? fallback;

    public static string? NullableString(JsonObject obj, string key)
        => obj[key]?.GetValue<string>();

    public static int Int(JsonObject obj, string key, int fallback = 0)
    {
        JsonNode? node = obj[key];
        if (node is null) return fallback;
        try { return node.GetValue<int>(); }
        catch (InvalidOperationException) { }
        catch (FormatException) { }
        try { return (int)node.GetValue<long>(); }
        catch (InvalidOperationException) { }
        catch (FormatException) { }
        return fallback;
    }

    public static long Long(JsonObject obj, string key, long fallback = 0)
    {
        JsonNode? node = obj[key];
        if (node is null) return fallback;
        try { return node.GetValue<long>(); }
        catch (InvalidOperationException) { }
        catch (FormatException) { }
        return fallback;
    }

    public static bool Bool(JsonObject obj, string key, bool fallback = false)
        => obj[key]?.GetValueKind() == JsonValueKind.True ||
           (obj[key]?.GetValueKind() == JsonValueKind.False ? false : fallback);

    public static JsonObject Extra(JsonObject obj, params string[] knownKeys)
    {
        HashSet<string> known = knownKeys.ToHashSet(StringComparer.Ordinal);
        JsonObject      extra = new();
        foreach ((string key, JsonNode? value) in obj)
        {
            if (!known.Contains(key))
                extra[key] = value?.DeepClone();
        }
        return extra.Count > 0 ? extra : new JsonObject();
    }

    public static JsonObject? ExtraOrNull(JsonObject obj, params string[] knownKeys)
    {
        JsonObject extra = Extra(obj, knownKeys);
        return extra.Count > 0 ? extra : null;
    }
}
