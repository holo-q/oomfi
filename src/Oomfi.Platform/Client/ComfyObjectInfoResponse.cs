using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyObjectInfoResponse(
    IReadOnlyDictionary<string, JsonObject> Nodes,
    JsonObject? Extra = null)
{
    public int Count => Nodes.Count;

    public static ComfyObjectInfoResponse Empty { get; } =
        new(new Dictionary<string, JsonObject>(StringComparer.Ordinal));

    public static ComfyObjectInfoResponse FromJson(JsonNode? node)
    {
        var obj   = ComfyJson.AsObject(node);
        var nodes = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var extra = new JsonObject();
        foreach (var (key, value) in obj)
        {
            if (value is JsonObject nodeObj &&
                (nodeObj.ContainsKey("input") || nodeObj.ContainsKey("output") || nodeObj.ContainsKey("category")))
            {
                nodes[key] = (JsonObject)nodeObj.DeepClone();
            }
            else
            {
                extra[key] = value?.DeepClone();
            }
        }
        return new ComfyObjectInfoResponse(nodes, extra.Count > 0 ? extra : null);
    }
}
