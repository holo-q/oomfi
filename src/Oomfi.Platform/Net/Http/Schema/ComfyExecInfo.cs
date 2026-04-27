using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.Schema;

public sealed record ComfyExecInfo(int QueueRemaining, JsonObject? Extra = null)
{
    public static ComfyExecInfo FromJson(JsonObject obj) => new(ComfyJson.Int(obj, "queue_remaining"), ComfyJson.ExtraOrNull(obj, "queue_remaining"));
}
