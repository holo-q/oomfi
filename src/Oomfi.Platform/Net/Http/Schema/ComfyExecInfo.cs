using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyExecInfo(int QueueRemaining, JsonObject? Extra = null)
{
    public static ComfyExecInfo FromJson(JsonObject obj) => new(ComfyJson.Int(obj, "queue_remaining"), ComfyJson.ExtraOrNull(obj, "queue_remaining"));
}
