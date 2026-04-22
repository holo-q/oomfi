namespace Oomfi.Platform;

/// <summary>
/// Contract for mutation of a node's parameter set. Render surfaces
/// (ComfyParamSurface, ComfyDynamicComboRender) commit user edits
/// through this interface instead of reflecting into WorkflowGraph
/// across the project boundary. OomfiApp / WorkflowGraph wires its
/// concrete implementation.
/// </summary>
public interface INodeParamHost
{
    void SetNodeParam(string nodeId, string key, ComfyValue? value);
    ComfyValue? GetNodeParam(string nodeId, string key);
}

/// <summary>
/// Per-edit context passed down into param rendering -- node id and
/// parameter map are scoped to a single node's UI pass.
/// </summary>
public sealed record ParamEditContext(
    INodeParamHost Host,
    string NodeId,
    IReadOnlyDictionary<string, ComfyValue?> Parameters);
