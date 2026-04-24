using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// A single entry from <c>GET /history/{prompt_id}</c>.
///
/// Contains the original prompt tuple, node outputs, and completion status.
/// Port of <c>client/history_entry.py:HistoryEntry</c>.
/// </summary>
public sealed class HistoryEntry
{
    public string                         PromptId { get; set; } = "";
    public JsonArray                      Prompt   { get; set; } = new();
    public Dictionary<string, JsonObject> Outputs  { get; set; } = new();
    public HistoryStatus                  Status   { get; set; } = new();
    public JsonObject?                    Extra    { get; set; }

    /// <summary>Collect all output images across all nodes.</summary>
    public List<ImageRef> Images
    {
        get
        {
            List<ImageRef> result = new();
            foreach (JsonObject nodeOut in Outputs.Values)
            {
                if (nodeOut["images"] is JsonArray raw)
                    result.AddRange(ImageRef.FromJson(raw));
            }
            return result;
        }
    }

    public bool Succeeded => Status.StatusStr == "success" && Status.Completed;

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
            PromptId = pid,
            Prompt   = ComfyJson.CloneArray(data["prompt"]),
            Outputs  = outputs,
            Status = data["status"] is JsonObject status
                ? HistoryStatus.FromJson(status)
                : new HistoryStatus(),
            Extra = ComfyJson.ExtraOrNull(data, "prompt", "outputs", "status")
        };
    }

    public static HistoryEntry FromRaw(string pid, IReadOnlyDictionary<string, object?> data)
    {
        JsonObject json = JsonSerializer.SerializeToNode(data) as JsonObject ?? new JsonObject();
        return FromJson(pid, json);
    }
}
