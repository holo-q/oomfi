using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Http.Results;

public sealed record ComfyUploadImageResult(
    string Name,
    string Subfolder,
    string Type,
    JsonObject? Extra = null)
{
    public static ComfyUploadImageResult FromJson(JsonNode? node)
    {
        JsonObject obj = ComfyJson.AsObject(node);
        return new ComfyUploadImageResult(
            ComfyJson.String(obj, "name"),
            ComfyJson.String(obj, "subfolder"),
            ComfyJson.String(obj, "type", "input"),
            ComfyJson.ExtraOrNull(obj, "name", "subfolder", "type"));
    }
}
