using Oomfi.Platform.Graph;

using Vibekit.Nodes.Identity;

namespace Oomfi.Platform.Render;

/// <summary>
/// Contract for mutation of a node's parameter set. Render surfaces
/// (ComfyParamSurface, ComfyDynamicComboRender) commit user edits
/// through this interface instead of reflecting into WorkflowGraph
/// across the project boundary. OomfiApp / WorkflowGraph wires its
/// concrete implementation.
/// </summary>
public interface INodeParamHost
{
    void SetNodeParam(NodeKey node, string key, ComfyValue? value);
    ComfyValue? GetNodeParam(NodeKey node, string key);
}

/// <summary>
/// Per-edit context passed down into param rendering -- node id and
/// parameter map are scoped to a single node's UI pass.
/// </summary>
public sealed record ParamEditContext(
    INodeParamHost Host,
    NodeKey Node,
    IReadOnlyDictionary<string, ComfyValue?> Parameters);
