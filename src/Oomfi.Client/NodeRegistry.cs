namespace Oomfi.Client;

/// <summary>
/// Registry of ComfyUI node definitions.
///
/// Populated by fetching <c>/object_info</c> from a running server.
/// Used by the node editor to know what nodes exist, their
/// inputs/outputs, and how to render widget UIs.
/// Port of <c>client/node_registry.py:NodeRegistry</c>.
/// </summary>
public sealed class NodeRegistry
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
}
