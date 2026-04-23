using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// An entry from the ComfyUI execution queue.
///
/// The /queue endpoint returns queue_running and queue_pending arrays.
/// Each entry is a tuple: [number, prompt_id, prompt, extra_data, output_node_ids].
/// Port of <c>client/queue_item.py:QueueItem</c>.
/// </summary>
public sealed class QueueItem
{
    public int                  Number        { get; set; }
    public string               PromptId      { get; set; } = "";
    public ComfyPromptDocument? Prompt        { get; set; }
    public JsonObject?          ExtraData     { get; set; }
    public List<string>         OutputNodeIds { get; set; } = new();

    public static QueueItem FromJson(JsonArray entry)
    {
        ComfyPromptDocument? prompt = entry.Count > 2 && entry[2] is JsonObject promptObj
            ? ComfyPromptDocument.FromJson(promptObj)
            : null;
        JsonObject? extraData = entry.Count > 3 && entry[3] is JsonObject extraObj
            ? (JsonObject)extraObj.DeepClone()
            : null;
        List<string> outputNodeIds = new();
        if (entry.Count > 4 && entry[4] is JsonArray outputs)
        {
            foreach (JsonNode? output in outputs)
            {
                if (output?.GetValueKind() == JsonValueKind.String)
                    outputNodeIds.Add(output.GetValue<string>());
            }
        }

        return new QueueItem
        {
            Number = entry.Count > 0 && entry[0] is not null
                ? entry[0]!.GetValue<int>()
                : 0,
            PromptId = entry.Count > 1 && entry[1] is not null
                ? entry[1]!.GetValue<string>()
                : "",
            Prompt        = prompt,
            ExtraData     = extraData,
            OutputNodeIds = outputNodeIds
        };
    }

    public static QueueItem FromRaw(IReadOnlyList<object?> entry)
    {
        static T Get<T>(IReadOnlyList<object?> e, int idx, T fallback)
        {
            return e.Count > idx && e[idx] is T t ? t : fallback;
        }

        return new QueueItem
        {
            Number   = entry.Count > 0 && entry[0] is int n ? n : 0,
            PromptId = Get(entry, 1, ""),
            Prompt = entry.Count > 2 && entry[2] is IReadOnlyDictionary<string, object?> p
                ? ComfyPromptDocument.FromJson(JsonSerializer.SerializeToNode(p) as JsonObject ?? new JsonObject())
                : null,
            ExtraData = entry.Count > 3 && entry[3] is IReadOnlyDictionary<string, object?> ex
                ? JsonSerializer.SerializeToNode(ex) as JsonObject
                : null,
            OutputNodeIds = entry.Count > 4 && entry[4] is IEnumerable<object?> onids
                ? onids.OfType<string>().ToList()
                : new List<string>()
        };
    }
}
