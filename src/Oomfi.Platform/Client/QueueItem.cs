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
    public int Number { get; set; }
    public string PromptId { get; set; } = "";
    public Dictionary<string, object?> Prompt { get; set; } = new();
    public Dictionary<string, object?> ExtraData { get; set; } = new();
    public List<string> OutputNodeIds { get; set; } = new();

    public static QueueItem FromRaw(IReadOnlyList<object?> entry)
    {
        static T Get<T>(IReadOnlyList<object?> e, int idx, T fallback)
            => e.Count > idx && e[idx] is T t ? t : fallback;

        return new QueueItem
        {
            Number = entry.Count > 0 && entry[0] is int n ? n : 0,
            PromptId = Get(entry, 1, ""),
            Prompt = entry.Count > 2 && entry[2] is IReadOnlyDictionary<string, object?> p
                ? new Dictionary<string, object?>(p) : new(),
            ExtraData = entry.Count > 3 && entry[3] is IReadOnlyDictionary<string, object?> ex
                ? new Dictionary<string, object?>(ex) : new(),
            OutputNodeIds = entry.Count > 4 && entry[4] is IEnumerable<object?> onids
                ? onids.OfType<string>().ToList() : new(),
        };
    }
}
