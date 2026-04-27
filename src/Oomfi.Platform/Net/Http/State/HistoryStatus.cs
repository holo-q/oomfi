using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.State;

/// <summary>
/// Status block within a history entry.
/// Port of <c>client/history_status.py:HistoryStatus</c>.
/// </summary>
public sealed class HistoryStatus
{
    public string    StatusStr { get; set; } = "";
    public bool      Completed { get; set; }
    public JsonArray Messages  { get; set; } = new();

    public static HistoryStatus FromJson(JsonObject obj) =>
        new()
        {
            StatusStr = ComfyJson.String(obj, "status_str"),
            Completed = ComfyJson.Bool(obj, "completed"),
            Messages  = ComfyJson.CloneArray(obj["messages"])
        };
}
