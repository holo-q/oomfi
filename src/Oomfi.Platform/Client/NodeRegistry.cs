using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// Registry of ComfyUI node definitions.
///
/// Populated by fetching <c>/object_info</c> from a running server.
/// Used by the node editor to know what nodes exist, their
/// inputs/outputs, and how to render widget UIs.
/// Port of <c>client/node_registry.py:NodeRegistry</c>.
///
/// Implements <see cref="INodeTypeProvider"/> so WorkflowGraph / any
/// embedder can consume the type catalog through the abstract SPI seam
/// rather than binding to the concrete ComfyUI registry. A custom embed
/// could plug a frozen snapshot, a testing stub, or a merged multi-server
/// catalog without touching graph ser/de code.
/// </summary>
public sealed class NodeRegistry : INodeTypeProvider
{
    private static readonly TraceLogger trace = TraceLogger.Get("oomfi.node_registry");

    public Dictionary<string, ComfyNodeDef> Defs { get; } = new();

    public void LoadFromObjectInfo(ComfyObjectInfoResponse data)
    {
        Defs.Clear();
        foreach ((var name, JsonObject nodeDef) in data.Nodes)
        {
            using JsonDocument doc = JsonDocument.Parse(nodeDef.ToJsonString());
            Defs[name] = ComfyNodeDef.ParseNodeDef(name, doc.RootElement);
        }

        trace.TraceEvent("registry.object_info.loaded", $"node_types={Defs.Count}");
    }

    /// <summary>Parse <c>/object_info</c> response into ComfyNodeDef instances.</summary>
    public void LoadFromObjectInfo(IReadOnlyDictionary<string, object?> data)
    {
        // Compatibility seam: ComfyClient still decodes HTTP JSON into the
        // legacy object tree for queue/history callers. The registry boundary
        // immediately re-enters System.Text.Json so /object_info itself is
        // parsed through a typed schema instead of ad hoc object matching.
        LoadFromObjectInfo(JsonSerializer.SerializeToElement(data));
    }

    /// <summary>Parse <c>/object_info</c> JSON into ComfyNodeDef instances.</summary>
    public void LoadFromObjectInfo(JsonElement data)
    {
        Defs.Clear();
        if (data.ValueKind != JsonValueKind.Object)
        {
            trace.TraceWarn("registry.object_info.skipped", $"kind={data.ValueKind}");
            return;
        }

        foreach (JsonProperty prop in data.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Object)
            {
                trace.TraceWarn("registry.node_def.skipped", $"name={prop.Name} kind={prop.Value.ValueKind}");
                continue;
            }
            Defs[prop.Name] = ComfyNodeDef.ParseNodeDef(prop.Name, prop.Value);
        }

        trace.TraceEvent("registry.object_info.loaded", $"node_types={Defs.Count}");
    }

    public ComfyNodeDef? Get(string typeName)
        => Defs.TryGetValue(typeName, out ComfyNodeDef? d) ? d : null;

    /// <summary>Return sorted list of unique node categories.</summary>
    public List<string> Categories()
        => Defs.Values.Select(d => d.Category).Distinct().OrderBy(s => s).ToList();

    // INodeTypeProvider — translate ComfyUI defs to vibekit NodeTypeDefs on
    // demand via TypeConversion. Cache lives on WorkflowGraph today; keeping
    // this stateless matches NodeRegistry's role as the raw catalog.
    public NodeTypeDef? GetNodeType(string typeId)
    {
        ComfyNodeDef? cdef = Get(typeId);
        return cdef is null ? null : TypeConversion.ConvertComfyToTypeDef(cdef);
    }

    public IReadOnlyList<NodeTypeDef> GetAllTypes()
    {
        List<NodeTypeDef> result = new();
        foreach (ComfyNodeDef cdef in Defs.Values)
            result.Add(TypeConversion.ConvertComfyToTypeDef(cdef));
        return result;
    }
}
