using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyExecInfo(int QueueRemaining, JsonObject? Extra = null)
{
    public static ComfyExecInfo FromJson(JsonObject obj)
        => new(
            QueueRemaining: ComfyJson.Int(obj, "queue_remaining"),
            Extra: ComfyJson.ExtraOrNull(obj, "queue_remaining"));
}
