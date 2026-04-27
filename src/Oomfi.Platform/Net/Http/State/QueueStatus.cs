using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Schema;

namespace Oomfi.Platform.Net.Http.State;

/// <summary>
/// Parsed <c>GET /queue</c> response.
/// Port of <c>client/queue_status.py:QueueStatus</c>.
/// </summary>
public sealed class QueueStatus
{
    public List<QueueItem> Running { get; set; } = new();
    public List<QueueItem> Pending { get; set; } = new();
    public JsonObject?     Extra   { get; set; }

    public static QueueStatus FromJson(JsonNode? node)
    {
        JsonObject obj = ComfyJson.AsObject(node);

        static List<QueueItem> Parse(JsonObject obj, string key)
        {
            if (obj[key] is not JsonArray list) return new List<QueueItem>();
            List<QueueItem> result = new();
            foreach (JsonNode? entry in list)
            {
                if (entry is JsonArray tuple)
                    result.Add(QueueItem.FromJson(tuple));
            }
            return result;
        }

        return new QueueStatus
        {
            Running = Parse(obj, "queue_running"),
            Pending = Parse(obj, "queue_pending"),
            Extra   = ComfyJson.ExtraOrNull(obj, "queue_running", "queue_pending")
        };
    }

    public static QueueStatus FromRaw(IReadOnlyDictionary<string, object?> data)
    {
        static List<QueueItem> Parse(IReadOnlyDictionary<string, object?> d, string key)
        {
            if (!d.TryGetValue(key, out object? v) || v is not IEnumerable<object?> list) return new List<QueueItem>();
            List<QueueItem> result = new();
            foreach (object? e in list)
                if (e is IReadOnlyList<object?> tup)
                    result.Add(QueueItem.FromRaw(tup));
            return result;
        }

        return new QueueStatus
        {
            Running = Parse(data, "queue_running"),
            Pending = Parse(data, "queue_pending")
        };
    }
}
