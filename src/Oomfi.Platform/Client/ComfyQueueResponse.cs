using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyQueueResponse(
    string PromptId,
    int? Number,
    JsonObject? NodeErrors = null,
    string? Error = null,
    JsonObject? Extra = null)
{
    public bool Accepted       => !string.IsNullOrEmpty(PromptId);
    public int  NodeErrorCount => NodeErrors?.Count ?? 0;

    public static ComfyQueueResponse FromJson(JsonNode? node)
    {
        var obj = ComfyJson.AsObject(node);
        return new ComfyQueueResponse(
            PromptId: ComfyJson.String(obj, "prompt_id"),
            Number: obj["number"] is null ? null : ComfyJson.Int(obj, "number"),
            NodeErrors: ComfyJson.CloneObject(obj["node_errors"]),
            Error: ComfyJson.NullableString(obj, "error"),
            Extra: ComfyJson.ExtraOrNull(obj, "prompt_id", "number", "node_errors", "error"));
    }
}
