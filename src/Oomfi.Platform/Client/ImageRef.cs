using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// Reference to an image on the ComfyUI server (output, temp, input).
/// Port of <c>client/image_ref.py:ImageRef</c>.
/// </summary>
public sealed record ImageRef(string Filename, string Subfolder = "", string Type = "output")
{
    /// <summary>
    /// Extract ImageRef list from a raw <c>images</c> array in ComfyUI output.
    ///
    /// Shared helper -- the same dict-&gt;ImageRef conversion is needed by both
    /// WSListener (processing live <c>executed</c> events) and HistoryEntry
    /// (parsing saved outputs). Centralised here to avoid duplication.
    /// </summary>
    public static List<ImageRef> FromRaw(IEnumerable<IReadOnlyDictionary<string, object?>> rawImages)
    {
        List<ImageRef> result = new();
        foreach (IReadOnlyDictionary<string, object?> img in rawImages)
        {
            if (!img.TryGetValue("filename", out var fname) || fname is not string filename)
                continue;
            var subfolder = img.TryGetValue("subfolder", out var sf) && sf is string s ? s : "";
            var type      = img.TryGetValue("type", out var t) && t is string ts ? ts : "output";
            result.Add(new ImageRef(filename, subfolder, type));
        }
        return result;
    }

    public static List<ImageRef> FromJson(JsonArray rawImages)
    {
        List<ImageRef> result = new();
        foreach (JsonNode? node in rawImages)
        {
            if (node is not JsonObject img) continue;
            var filename = ComfyJson.String(img, "filename");
            if (filename.Length == 0) continue;
            result.Add(new ImageRef(
                filename,
                ComfyJson.String(img, "subfolder"),
                ComfyJson.String(img, "type", "output")));
        }
        return result;
    }
}
