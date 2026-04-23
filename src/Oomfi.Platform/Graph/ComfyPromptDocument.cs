using System.Text.Json.Nodes;

namespace Oomfi.Platform;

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
        var promptRoot = root["prompt"] as JsonObject ?? root;
        var nodes      = new Dictionary<string, ComfyPromptNode>(StringComparer.Ordinal);

        foreach (var (nodeId, rawNode) in promptRoot)
        {
            if (nodeId == "extra_data" || rawNode is not JsonObject nodeObj)
                continue;
            if (nodeObj["class_type"] is not JsonValue classTypeValue ||
                !classTypeValue.TryGetValue<string>(out var classType))
            {
                continue;
            }

            var inputs = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
            if (nodeObj["inputs"] is JsonObject rawInputs)
            {
                foreach (var (key, rawInput) in rawInputs)
                    inputs[key] = ComfyValue.FromJson(rawInput);
            }

            string? title = null;
            if (nodeObj["_meta"] is JsonObject meta &&
                meta["title"] is JsonValue titleValue &&
                titleValue.TryGetValue<string>(out var metaTitle))
            {
                title = metaTitle;
            }

            var flags = nodeObj["flags"] is JsonObject rawFlags
                ? (JsonObject)rawFlags.DeepClone()
                : null;

            nodes[nodeId] = new ComfyPromptNode(classType, inputs, title, flags);
        }

        var extraData = root["extra_data"] is JsonObject rawExtraData
            ? (JsonObject)rawExtraData.DeepClone()
            : null;

        _trace.TraceBoundary("comfy.prompt.load", $"nodes={nodes.Count}");
        return new ComfyPromptDocument(nodes, extraData);
    }

    public JsonObject ToJson()
    {
        var root = new JsonObject();
        foreach (var (nodeId, node) in Nodes)
        {
            var inputs = new JsonObject();
            foreach (var (key, value) in node.Inputs)
                inputs[key] = value.ToJson();

            var nodeObj = new JsonObject
            {
                ["class_type"] = node.ClassType,
                ["inputs"]     = inputs,
            };

            if (!string.IsNullOrEmpty(node.Title))
            {
                nodeObj["_meta"] = new JsonObject
                {
                    ["title"] = node.Title,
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
