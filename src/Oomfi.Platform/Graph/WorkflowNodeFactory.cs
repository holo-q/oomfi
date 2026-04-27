using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Net.Http.Schema;

using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Graph;

/// <summary>
/// Schema-aware Comfy node creation.
///
/// WorkflowGraph is the workflow state container; it should not own the global
/// catalog just to materialize defaults for a newly chosen node type. This
/// factory sits at the creation boundary: palette/gallery code chooses a type,
/// the catalog provides defaults and sizing hints, and the graph receives plain
/// node state.
/// </summary>
public static class WorkflowNodeFactory
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.workflow_node_factory");

    public static GraphNode? AddNode(
        WorkflowGraph workflow,
        NodeCatalog catalog,
        NodeTypeKey type,
        Vec2 position)
    {
        string typeId = type;
        ComfyNodeDef? cdef = catalog.Get(typeId);
        if (cdef is null)
        {
            _log.TraceWarn("workflow.node_factory.unknown_type", typeId);
            return null;
        }

        GraphNode? node = workflow.AddNode(type, position);
        if (node is null) return null;

        Dictionary<string, ComfyValue> comfyParameters = new(StringComparer.Ordinal);
        foreach (NodeInputDef inp in cdef.Inputs)
        {
            ComfyValue? dflt = NodeInputDefs.GetResolvedInputDefault(inp);
            if (dflt is not null)
                comfyParameters[inp.Name] = WorkflowGraph.ToComfyValue(dflt);
        }
        ComboHelpers.NormalizeInputs(comfyParameters, cdef.Inputs);

        foreach ((string key, ComfyValue value) in comfyParameters)
            workflow.SetNodeParam(node.id, key, value);

        string title = !string.IsNullOrEmpty(cdef.DisplayName) ? cdef.DisplayName : typeId;
        NodeDef tdef = TypeConversion.ConvertComfyToNodeDef(cdef);
        Vec2 bodySize = NodeSizing.CalcNodeBodySize(tdef, title);
        workflow.SetNodeSize(node.id, bodySize.X, bodySize.Y);
        workflow.SetNodeTitle(node.id, title);
        return node;
    }
}
