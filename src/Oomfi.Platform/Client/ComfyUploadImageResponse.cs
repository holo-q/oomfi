using System.Text.Json.Nodes;

namespace Oomfi.Platform;

public sealed record ComfyUploadImageResponse(
    string Name,
    string Subfolder,
    string Type,
    JsonObject? Extra = null)
{
    public static ComfyUploadImageResponse FromJson(JsonNode? node)
    {
        var obj = ComfyJson.AsObject(node);
        return new ComfyUploadImageResponse(
            Name: ComfyJson.String(obj, "name"),
            Subfolder: ComfyJson.String(obj, "subfolder"),
            Type: ComfyJson.String(obj, "type", "input"),
            Extra: ComfyJson.ExtraOrNull(obj, "name", "subfolder", "type"));
    }
}
