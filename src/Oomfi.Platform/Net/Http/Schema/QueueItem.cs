using System.Text.Json.Nodes;

using Oomfi.Platform.Graph;

namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>
/// An entry from the ComfyUI execution queue.
///
/// The /queue endpoint returns queue_running and queue_pending arrays.
/// Each entry is a tuple: [number, prompt_id, prompt, extra_data, output_node_ids].
/// Port of <c>client/queue_item.py:QueueItem</c>.
/// </summary>
public sealed class QueueItem
{
    // Plain data bag — demoted to fields per the field-for-data-structures
    // convention. SnakeCaseLower policy on OomfiPlatformJson converts these
    // lowerCamelCase names to the same wire keys as their previous PascalCase
    // property spellings (e.g. promptId → prompt_id, outputNodeIds → output_node_ids),
    // so ComfyUI sees an identical payload.
    public int                  number;
    public string               promptId      = "";
    public ComfyPromptDocument? prompt;
    public JsonObject?          extraData;
    public List<string>         outputNodeIds = new();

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
            number = entry.Count > 0 && entry[0] is not null
                ? entry[0]!.GetValue<int>()
                : 0,
            promptId = entry.Count > 1 && entry[1] is not null
                ? entry[1]!.GetValue<string>()
                : "",
            prompt        = prompt,
            extraData     = extraData,
            outputNodeIds = outputNodeIds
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
            number   = entry.Count > 0 && entry[0] is int n ? n : 0,
            promptId = Get(entry, 1, ""),
            prompt = entry.Count > 2 && entry[2] is IReadOnlyDictionary<string, object?> p
                ? ComfyPromptDocument.FromJson(JsonSerializer.SerializeToNode(p) as JsonObject ?? new JsonObject())
                : null,
            extraData = entry.Count > 3 && entry[3] is IReadOnlyDictionary<string, object?> ex
                ? JsonSerializer.SerializeToNode(ex) as JsonObject
                : null,
            outputNodeIds = entry.Count > 4 && entry[4] is IEnumerable<object?> onids
                ? onids.OfType<string>().ToList()
                : new List<string>()
        };
    }
}
