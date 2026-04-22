namespace Oomfi.Client.Net;

/// <summary>
/// Minimal workflow abstraction QueueController/ModelCatalog depend on.
///
/// Python counterpart: <c>oomfi.graph.workflow_graph.WorkflowGraph</c> +
/// friends. The Oomfi.Graph sibling worker is porting the full type. This
/// interface carves out the contract that the Net/ actors actually consume,
/// so their port can compile and trace while the Graph port lands.
///
/// TODO[integration]: after <c>Oomfi.Graph.WorkflowGraph</c> exists, either
/// retrofit it to implement <see cref="IWorkflowGraph"/>, or replace the
/// references in QueueController/ModelCatalog with the concrete type and
/// delete this interface. Preserve Python method names on migration.
/// </summary>
public interface IWorkflowGraph
{
    IReadOnlyDictionary<string, object?> ToApiFormat();
    IEnumerable<string> GetMissingNodeTypes();
    IEnumerable<IWorkflowNode> GetNodes();
    IWorkflowNodeType? GetNodeType(string typeId);
    void SetNodeParam(string nodeId, string pinName, object? value);
}

/// <summary>Per-node view used by model catalog assignment. See <see cref="IWorkflowGraph"/>.</summary>
public interface IWorkflowNode
{
    string Id { get; }
    string TypeId { get; }
    IReadOnlyDictionary<string, object?> Params { get; }
}

/// <summary>Node type definition (label + input pins).</summary>
public interface IWorkflowNodeType
{
    string TypeId { get; }
    string Label { get; }
    IReadOnlyList<IPinDef> Inputs { get; }
}

/// <summary>
/// Pin definition consumed by model catalog heuristics. Python counterpart:
/// <c>imgui_vibekit.widgets.nodes.pin_def.PinDef</c>. See
/// <see cref="IWorkflowGraph"/> integration note.
/// </summary>
public interface IPinDef
{
    string Name { get; }
    string TypeName { get; }
    object? Default { get; }
    /// <summary>Optional combo/enum choices. null when not a combo pin.</summary>
    IReadOnlyList<string>? Options { get; }
}
