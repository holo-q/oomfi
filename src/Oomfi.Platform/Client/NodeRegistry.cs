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
    public Dictionary<string, ComfyNodeDef> Defs { get; } = new();

    /// <summary>Parse <c>/object_info</c> response into ComfyNodeDef instances.</summary>
    public void LoadFromObjectInfo(IReadOnlyDictionary<string, object?> data)
    {
        Defs.Clear();
        foreach (var (name, raw) in data)
        {
            if (raw is IReadOnlyDictionary<string, object?> rd)
                Defs[name] = ComfyNodeDef.ParseNodeDef(name, rd);
        }
    }

    public ComfyNodeDef? Get(string typeName)
        => Defs.TryGetValue(typeName, out var d) ? d : null;

    /// <summary>Return sorted list of unique node categories.</summary>
    public List<string> Categories()
        => Defs.Values.Select(d => d.Category).Distinct().OrderBy(s => s).ToList();

    // INodeTypeProvider — translate ComfyUI defs to vibekit NodeTypeDefs on
    // demand via TypeConversion. Cache lives on WorkflowGraph today; keeping
    // this stateless matches NodeRegistry's role as the raw catalog.
    public NodeTypeDef? GetNodeType(string typeId)
    {
        var cdef = Get(typeId);
        return cdef is null ? null : TypeConversion.ConvertComfyToTypeDef(cdef);
    }

    public IReadOnlyList<NodeTypeDef> GetAllTypes()
    {
        var result = new List<NodeTypeDef>();
        foreach (var cdef in Defs.Values)
            result.Add(TypeConversion.ConvertComfyToTypeDef(cdef));
        return result;
    }
}
