using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Results;

namespace Oomfi.Platform.Net.Ws.Messages;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type"),
 JsonDerivedType(typeof(ExecutingMessage), "executing"),
 JsonDerivedType(typeof(ProgressMessage), "progress"),
 JsonDerivedType(typeof(ExecutedMessage), "executed"),
 JsonDerivedType(typeof(StatusMessage), "status"),
 JsonDerivedType(typeof(ExecutionStartMessage), "execution_start"),
 JsonDerivedType(typeof(ExecutionErrorMessage), "execution_error"),
 JsonDerivedType(typeof(ExecutionCachedMessage), "execution_cached"),
 JsonDerivedType(typeof(ExecutionSuccessMessage), "execution_success"),
 JsonDerivedType(typeof(ExecutionInterruptedMessage), "execution_interrupted"),
 JsonDerivedType(typeof(UnknownWsMessage), "unknown")]
public abstract record ComfyWsMessage(string Type)
{
    public static ComfyWsMessage FromFrame(JsonObject frame)
    {
        string     type = ComfyJson.String(frame, "type", "unknown");
        JsonObject data = frame["data"] as JsonObject ?? new JsonObject();
        return FromData(type, data);
    }

    public static ComfyWsMessage FromData(string type, JsonObject data)
        => type switch
        {
            "executing" => new ExecutingMessage(type,
                ComfyJson.String(data, "prompt_id"),
                ComfyJson.NullableString(data, "node")),
            "progress" => new ProgressMessage(type,
                ComfyJson.String(data, "prompt_id"),
                ComfyJson.String(data, "node"),
                ComfyJson.Int(data, "value"),
                ComfyJson.Int(data, "max")),
            "executed" => new ExecutedMessage(type,
                ComfyJson.String(data, "prompt_id"),
                ComfyJson.String(data, "node"),
                ComfyJson.CloneObject(data["output"])),
            "status" => new StatusMessage(type,
                data["status"] is JsonObject status
                    ? ComfyPromptStatusResponse.FromJson(status)
                    : ComfyPromptStatusResponse.Empty),
            "execution_start" => new ExecutionStartMessage(type,
                ComfyJson.String(data, "prompt_id")),
            "execution_error" => new ExecutionErrorMessage(type,
                ComfyJson.String(data, "prompt_id"),
                ComfyJson.String(data, "node_id"),
                ComfyJson.String(data, "node_type"),
                ComfyJson.String(data, "exception_type"),
                ComfyJson.String(data, "exception_message"),
                ReadStringList(data["traceback"]),
                ComfyJson.ExtraOrNull(data, "prompt_id", "node_id", "node_type",
                    "exception_type", "exception_message", "traceback")),
            "execution_cached" => new ExecutionCachedMessage(type,
                ComfyJson.String(data, "prompt_id"),
                ReadStringList(data["nodes"])),
            "execution_success" => new ExecutionSuccessMessage(type,
                ComfyJson.String(data, "prompt_id")),
            "execution_interrupted" => new ExecutionInterruptedMessage(type,
                ComfyJson.String(data, "prompt_id")),
            var _ => new UnknownWsMessage(type, (JsonObject)data.DeepClone())
        };

    private static IReadOnlyList<string> ReadStringList(JsonNode? node)
    {
        if (node is not JsonArray arr) return [];
        List<string> result = new();
        foreach (JsonNode? item in arr)
        {
            if (item?.GetValueKind() == JsonValueKind.String)
                result.Add(item.GetValue<string>());
        }
        return result;
    }
}
