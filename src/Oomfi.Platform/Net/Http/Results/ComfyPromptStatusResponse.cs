using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Schema;

namespace Oomfi.Platform.Net.Http.Results;

public sealed record ComfyPromptStatusResponse(ComfyExecInfo ExecInfo, JsonObject? Extra = null)
{
    public static ComfyPromptStatusResponse Empty { get; } = new(new ComfyExecInfo(0));

    public static ComfyPromptStatusResponse FromJson(JsonNode? node)
    {
        JsonObject obj = ComfyJson.AsObject(node);
        ComfyExecInfo execInfo = obj["exec_info"] is JsonObject execObj
            ? ComfyExecInfo.FromJson(execObj)
            : new ComfyExecInfo(0);
        return new ComfyPromptStatusResponse(execInfo, ComfyJson.ExtraOrNull(obj, "exec_info"));
    }
}
