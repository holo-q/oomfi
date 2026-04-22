using System.Text.Json.Nodes;

namespace Oomfi.Platform;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ExecutingMessage), "executing")]
[JsonDerivedType(typeof(ProgressMessage), "progress")]
[JsonDerivedType(typeof(ExecutedMessage), "executed")]
[JsonDerivedType(typeof(StatusMessage), "status")]
[JsonDerivedType(typeof(ExecutionStartMessage), "execution_start")]
[JsonDerivedType(typeof(ExecutionErrorMessage), "execution_error")]
[JsonDerivedType(typeof(ExecutionCachedMessage), "execution_cached")]
[JsonDerivedType(typeof(ExecutionSuccessMessage), "execution_success")]
[JsonDerivedType(typeof(ExecutionInterruptedMessage), "execution_interrupted")]
[JsonDerivedType(typeof(UnknownWsMessage), "unknown")]
public abstract record ComfyWsMessage(string Type)
{
    public static ComfyWsMessage FromFrame(JsonObject frame)
    {
        var type = ComfyJson.String(frame, "type", "unknown");
        var data = frame["data"] as JsonObject ?? new JsonObject();
        return FromData(type, data);
    }

    public static ComfyWsMessage FromData(string type, JsonObject data)
        => type switch
        {
            "executing" => new ExecutingMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id"),
                NodeId: ComfyJson.NullableString(data, "node")),
            "progress" => new ProgressMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id"),
                NodeId: ComfyJson.String(data, "node"),
                Value: ComfyJson.Int(data, "value"),
                Max: ComfyJson.Int(data, "max")),
            "executed" => new ExecutedMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id"),
                NodeId: ComfyJson.String(data, "node"),
                Output: ComfyJson.CloneObject(data["output"])),
            "status" => new StatusMessage(type,
                Status: data["status"] is JsonObject status
                    ? ComfyPromptStatusResponse.FromJson(status)
                    : ComfyPromptStatusResponse.Empty),
            "execution_start" => new ExecutionStartMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id")),
            "execution_error" => new ExecutionErrorMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id"),
                NodeId: ComfyJson.String(data, "node_id"),
                NodeType: ComfyJson.String(data, "node_type"),
                ExceptionType: ComfyJson.String(data, "exception_type"),
                ExceptionMessage: ComfyJson.String(data, "exception_message"),
                Traceback: ReadStringList(data["traceback"]),
                Extra: ComfyJson.ExtraOrNull(data, "prompt_id", "node_id", "node_type",
                    "exception_type", "exception_message", "traceback")),
            "execution_cached" => new ExecutionCachedMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id"),
                Nodes: ReadStringList(data["nodes"])),
            "execution_success" => new ExecutionSuccessMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id")),
            "execution_interrupted" => new ExecutionInterruptedMessage(type,
                PromptId: ComfyJson.String(data, "prompt_id")),
            _ => new UnknownWsMessage(type, (JsonObject)data.DeepClone()),
        };

    private static IReadOnlyList<string> ReadStringList(JsonNode? node)
    {
        if (node is not JsonArray arr) return [];
        var result = new List<string>();
        foreach (var item in arr)
        {
            if (item?.GetValueKind() == JsonValueKind.String)
                result.Add(item.GetValue<string>());
        }
        return result;
    }
}
