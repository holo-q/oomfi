using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Media;

namespace Oomfi.Platform.Net.Http.State;

/// <summary>
/// A single entry from <c>GET /history/{prompt_id}</c>.
///
/// Contains the original prompt tuple, node outputs, and completion status.
/// Port of <c>client/history_entry.py:HistoryEntry</c>.
/// </summary>
public sealed class HistoryEntry
{
    // Data-bag fields — SnakeCaseLower on OomfiPlatformJson maps these
    // lowerCamelCase names back to identical wire keys (promptId → prompt_id,
    // outputs → outputs, etc.). `Images` / `Succeeded` stay properties because
    // they are computed control-levers over the underlying state, not storage.
    public string                         promptId = "";
    public JsonArray                      prompt   = new();
    public Dictionary<string, JsonObject> outputs  = new();
    public HistoryStatus                  status   = new();
    public JsonObject?                    extra;

    /// <summary>Collect all output images across all nodes.</summary>
    public List<ImageRef> Images
    {
        get
        {
            List<ImageRef> result = new();
            foreach (JsonObject nodeOut in outputs.Values)
            {
                if (nodeOut["images"] is JsonArray raw)
                    result.AddRange(ImageRef.FromJson(raw));
            }
            return result;
        }
    }

    public bool Succeeded => status is { statusStr: "success", completed: true };

    public static HistoryEntry FromJson(string pid, JsonObject data)
    {
        Dictionary<string, JsonObject> outputs = new(StringComparer.Ordinal);
        if (data["outputs"] is JsonObject rawOutputs)
        {
            foreach ((string nodeId, JsonNode? nodeOut) in rawOutputs)
            {
                if (nodeOut is JsonObject nodeObj)
                    outputs[nodeId] = (JsonObject)nodeObj.DeepClone();
            }
        }

        return new HistoryEntry
        {
            promptId = pid,
            prompt   = ComfyJson.CloneArray(data["prompt"]),
            outputs  = outputs,
            status = data["status"] is JsonObject status
                ? HistoryStatus.FromJson(status)
                : new HistoryStatus(),
            extra = ComfyJson.ExtraOrNull(data, "prompt", "outputs", "status")
        };
    }

    public static HistoryEntry FromRaw(string pid, IReadOnlyDictionary<string, object?> data)
    {
        JsonObject json = JsonSerializer.SerializeToNode(data) as JsonObject ?? new JsonObject();
        return FromJson(pid, json);
    }
}
