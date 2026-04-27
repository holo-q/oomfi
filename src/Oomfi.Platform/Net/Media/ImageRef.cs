using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Client;

namespace Oomfi.Platform.Net.Media;

/// <summary>
/// Reference to an image on the ComfyUI server (output, temp, input).
/// Port of <c>client/image_ref.py:ImageRef</c>.
/// </summary>
public readonly record struct ImageRef(string Filename, string Subfolder = "", string Type = "output")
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
            if (!img.TryGetValue("filename", out object? fname) || fname is not string filename)
                continue;
            string subfolder = img.TryGetValue("subfolder", out object? sf) && sf is string s ? s : "";
            string    type      = img.TryGetValue("type", out object? t) && t is string ts ? ts : "output";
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
            string filename = ComfyJson.String(img, "filename");
            if (filename.Length == 0) continue;
            result.Add(new ImageRef(
                filename,
                ComfyJson.String(img, "subfolder"),
                ComfyJson.String(img, "type", "output")));
        }
        return result;
    }
}
