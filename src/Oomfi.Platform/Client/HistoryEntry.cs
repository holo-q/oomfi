namespace Oomfi.Platform;

/// <summary>
/// A single entry from <c>GET /history/{prompt_id}</c>.
///
/// Contains the original prompt tuple, node outputs, and completion status.
/// Port of <c>client/history_entry.py:HistoryEntry</c>.
/// </summary>
public sealed class HistoryEntry
{
    public string PromptId { get; set; } = "";
    // [number, id, prompt_dict, extra, outputs] -- kept loose to match Python.
    public List<object?> Prompt { get; set; } = new();
    // node_id -> {"images": [...]}
    public Dictionary<string, IReadOnlyDictionary<string, object?>> Outputs { get; set; } = new();
    public HistoryStatus Status { get; set; } = new();

    /// <summary>Collect all output images across all nodes.</summary>
    public List<ImageRef> Images
    {
        get
        {
            var result = new List<ImageRef>();
            foreach (var nodeOut in Outputs.Values)
            {
                if (nodeOut.TryGetValue("images", out var imgs)
                    && imgs is IEnumerable<IReadOnlyDictionary<string, object?>> raw)
                {
                    result.AddRange(ImageRef.FromRaw(raw));
                }
            }
            return result;
        }
    }

    public bool Succeeded => Status.StatusStr == "success" && Status.Completed;

    public static HistoryEntry FromRaw(string pid, IReadOnlyDictionary<string, object?> data)
    {
        var st = data.TryGetValue("status", out var s)
            && s is IReadOnlyDictionary<string, object?> sd
                ? sd
                : new Dictionary<string, object?>();
        return new HistoryEntry
        {
            PromptId = pid,
            Prompt = data.TryGetValue("prompt", out var p) && p is IEnumerable<object?> pe
                ? pe.ToList() : new(),
            Outputs = data.TryGetValue("outputs", out var o)
                && o is IReadOnlyDictionary<string, object?> od
                    ? od.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value as IReadOnlyDictionary<string, object?>
                              ?? new Dictionary<string, object?>())
                    : new(),
            Status = new HistoryStatus
            {
                StatusStr = st.TryGetValue("status_str", out var ss) && ss is string sss ? sss : "",
                Completed = st.TryGetValue("completed", out var c) && c is bool cb && cb,
                Messages = st.TryGetValue("messages", out var m) && m is IEnumerable<object?> me
                    ? me.ToList() : new(),
            },
        };
    }
}
