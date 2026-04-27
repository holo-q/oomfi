using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.Results;

public sealed record ComfyQueueResponse(
    string PromptID,
    int? Number,
    JsonObject? NodeErrors = null,
    string? Error = null,
    JsonObject? Extra = null)
{
    public bool Accepted       => !string.IsNullOrEmpty(PromptID);
    public int  NodeErrorCount => NodeErrors?.Count ?? 0;

    public static ComfyQueueResponse FromJson(JsonNode? node)
    {
        JsonObject obj = ComfyJson.AsObject(node);
        return new ComfyQueueResponse(
            ComfyJson.String(obj, "prompt_id"),
            obj["number"] is null ? null : ComfyJson.Int(obj, "number"),
            ComfyJson.CloneObject(obj["node_errors"]),
            ComfyJson.NullableString(obj, "error"),
            ComfyJson.ExtraOrNull(obj, "prompt_id", "number", "node_errors", "error"));
    }
}
