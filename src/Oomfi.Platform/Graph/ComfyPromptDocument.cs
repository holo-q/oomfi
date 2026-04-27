using System.Text.Json.Nodes;

namespace Oomfi.Platform.Graph;

/// <summary>
/// Typed wrapper for ComfyUI's API-format prompt JSON.
///
/// <para>
/// The native prompt surface is a flat node-id map. For queue envelopes this
/// wrapper also preserves <c>extra_data</c>, but consumers still explicitly
/// cross the boundary through <see cref="FromJson"/> and <see cref="ToJson"/>
/// so the ComfyUI wire shape stays visible and reversible.
/// </para>
/// </summary>
public sealed record ComfyPromptDocument(
    IReadOnlyDictionary<string, ComfyPromptNode> Nodes,
    JsonObject? ExtraData = null)
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.comfy.value");

    public static ComfyPromptDocument FromJson(JsonObject root)
    {
        JsonObject                          promptRoot = root["prompt"] as JsonObject ?? root;
        Dictionary<string, ComfyPromptNode> nodes      = new(StringComparer.Ordinal);

        foreach ((string nodeId, JsonNode? rawNode) in promptRoot)
        {
            if (nodeId == "extra_data" || rawNode is not JsonObject nodeObj)
                continue;
            if (nodeObj["class_type"] is not JsonValue classTypeValue ||
                !classTypeValue.TryGetValue<string>(out string? classType))
            {
                continue;
            }

            Dictionary<string, ComfyValue> inputs = new(StringComparer.Ordinal);
            if (nodeObj["inputs"] is JsonObject rawInputs)
            {
                foreach ((string key, JsonNode? rawInput) in rawInputs)
                    inputs[key] = ComfyValue.FromPromptInputJson(rawInput);
            }

            string? title = null;
            if (nodeObj["_meta"] is JsonObject meta &&
                meta["title"] is JsonValue titleValue &&
                titleValue.TryGetValue<string>(out string? metaTitle))
            {
                title = metaTitle;
            }

            JsonObject? flags = nodeObj["flags"] is JsonObject rawFlags
                ? (JsonObject)rawFlags.DeepClone()
                : null;

            nodes[nodeId] = new ComfyPromptNode(classType, inputs, title, flags);
        }

        JsonObject? extraData = root["extra_data"] is JsonObject rawExtraData
            ? (JsonObject)rawExtraData.DeepClone()
            : null;

        _trace.TraceBoundary("comfy.prompt.load", $"nodes={nodes.Count}");
        return new ComfyPromptDocument(nodes, extraData);
    }

    public JsonObject ToJson()
    {
        JsonObject root = new();
        foreach ((string nodeId, ComfyPromptNode node) in Nodes)
        {
            JsonObject inputs = new();
            foreach ((string key, ComfyValue value) in node.Inputs)
                inputs[key] = value.ToJson();

            JsonObject nodeObj = new()
            {
                ["class_type"] = node.ClassType,
                ["inputs"]     = inputs
            };

            if (!string.IsNullOrEmpty(node.Title))
            {
                nodeObj["_meta"] = new JsonObject
                {
                    ["title"] = node.Title
                };
            }

            if (node.Flags is not null)
                nodeObj["flags"] = node.Flags.DeepClone();

            root[nodeId] = nodeObj;
        }

        if (ExtraData is not null)
            root["extra_data"] = ExtraData.DeepClone();

        _trace.TraceBoundary("comfy.prompt.encode", $"nodes={Nodes.Count}");
        return root;
    }
}
