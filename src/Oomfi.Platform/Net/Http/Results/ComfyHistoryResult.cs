using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.State;

namespace Oomfi.Platform.Net.Http.Results;

public sealed record ComfyHistoryResult(
    IReadOnlyDictionary<string, HistoryEntry> Entries,
    JsonObject? Extra = null)
{
    public int Count => Entries.Count;

    public static ComfyHistoryResult Empty { get; } = new(new Dictionary<string, HistoryEntry>(StringComparer.Ordinal));

    public static ComfyHistoryResult FromJson(JsonNode? node)
    {
        JsonObject                       obj     = ComfyJson.AsObject(node);
        Dictionary<string, HistoryEntry> entries = new(StringComparer.Ordinal);
        JsonObject                       extra   = new();
        foreach ((string promptId, JsonNode? value) in obj)
        {
            if (value is JsonObject entryObj && entryObj.ContainsKey("status"))
                entries[promptId] = HistoryEntry.FromJson(promptId, entryObj);
            else
                extra[promptId] = value?.DeepClone();
        }
        return new ComfyHistoryResult(entries, extra.Count > 0 ? extra : null);
    }
}
