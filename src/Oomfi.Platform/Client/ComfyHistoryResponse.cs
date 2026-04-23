using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyHistoryResponse(
    IReadOnlyDictionary<string, HistoryEntry> Entries,
    JsonObject? Extra = null)
{
    public int Count => Entries.Count;

    public static ComfyHistoryResponse Empty { get; } =
        new(new Dictionary<string, HistoryEntry>(StringComparer.Ordinal));

    public static ComfyHistoryResponse FromJson(JsonNode? node)
    {
        var obj     = ComfyJson.AsObject(node);
        var entries = new Dictionary<string, HistoryEntry>(StringComparer.Ordinal);
        var extra   = new JsonObject();
        foreach (var (promptId, value) in obj)
        {
            if (value is JsonObject entryObj && entryObj.ContainsKey("status"))
                entries[promptId] = HistoryEntry.FromJson(promptId, entryObj);
            else
                extra[promptId] = value?.DeepClone();
        }
        return new ComfyHistoryResponse(entries, extra.Count > 0 ? extra : null);
    }
}
