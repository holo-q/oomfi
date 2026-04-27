using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.Results;

public sealed record ComfyObjectInfoResponse(
    IReadOnlyDictionary<string, JsonObject> Nodes,
    JsonObject? Extra = null)
{
    public int Count => Nodes.Count;

    public static ComfyObjectInfoResponse Empty { get; } = new(new Dictionary<string, JsonObject>(StringComparer.Ordinal));

    public static ComfyObjectInfoResponse FromJson(JsonNode? node)
    {
        JsonObject                     obj   = ComfyJson.AsObject(node);
        Dictionary<string, JsonObject> nodes = new(StringComparer.Ordinal);
        JsonObject                     extra = new();
        foreach ((string key, JsonNode? value) in obj)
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
