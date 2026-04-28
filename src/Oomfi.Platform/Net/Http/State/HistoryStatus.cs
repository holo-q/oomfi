using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.State;

/// <summary>
/// Status block within a history entry.
/// Port of <c>client/history_status.py:HistoryStatus</c>.
/// </summary>
public sealed class HistoryStatus
{
    public string    statusStr = "";
    public bool      completed;
    public JsonArray messages  = new();

    public static HistoryStatus FromJson(JsonObject obj) =>
        new()
        {
            statusStr = ComfyJson.String(obj, "status_str"),
            completed = ComfyJson.Bool(obj, "completed"),
            messages  = ComfyJson.CloneArray(obj["messages"])
        };
}
