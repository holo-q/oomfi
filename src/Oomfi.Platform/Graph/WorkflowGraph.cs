using Vibekit.Core.Util;
using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// ComfyUI workflow backed by the API prompt format.
///
/// <para>
/// Bridges ComfyUI's prompt format and vibekit's <c>NodeGraphModel</c> ABC.
/// The internal representation closely mirrors ComfyUI's API format for
/// trivial serialization, while exposing the NodeGraphModel interface so
/// the NodeEditorWidget can render and edit it.
/// </para>
///
/// <para>ComfyUI prompt format (the "API format"):</para>
/// <code>
/// { "3": {"class_type": "KSampler", "inputs": {"model": ["4", 0], "seed": 123}} }
/// </code>
///
/// <para>
/// Links are encoded inline as <c>[source_node_id, output_index]</c> tuples
/// in input values. <see cref="WorkflowGraph"/> extracts these into explicit
/// <see cref="GraphEdge"/> objects for the editor, and re-inlines them on
/// serialization.
/// </para>
///
/// <para>Node IDs are string integers ('1', '2', '3') matching ComfyUI
/// convention. Edge IDs are synthetic: <c>e_{dst_node}_{dst_pin}</c>.</para>
///
/// Direct port of Python <c>oomfi.graph.workflow_graph.WorkflowGraph</c>.
/// </summary>
public sealed class WorkflowGraph : NodeGraph, INodeParamHost
{
    private static readonly TraceLogger _bridgeTrace = TraceLogger.Get("oomfi.comfy.bridge");

    private readonly Dictionary<string, NodeDef>                     _fallbackTypes = new();
    private readonly Dictionary<NodeKey, Dictionary<string, ComfyValue>> _nodeParams    = new();

    /// <summary>Number of nodes in the graph — public read-only accessor.</summary>
    public int NodeCount => graphNodes.Count;

    /// <summary>Read-only view of synthesized fallback types for missing nodes.</summary>
    public IReadOnlyDictionary<string, NodeDef> FallbackTypes => _fallbackTypes;

    /// <summary>
    /// One-shot factory: format dispatch + fallback synthesis + load.
    /// Mirrors the classmethod <c>WorkflowGraph.Load</c> in Python —
    /// preserved as a PascalCase method to carry the original name forward.
    /// </summary>
    public static WorkflowGraph Load(ComfyPromptDocument document, NodeCatalog catalog)
    {
        WorkflowGraph                   wf        = new();
        Dictionary<string, NodeDef> fallbacks = WorkflowIO.SynthesizeApiFallbackTypes(catalog, document);
        wf.LoadApiFormat(document, catalog, fallbackTypes: fallbacks);
        return wf;
    }

    public static WorkflowGraph Load(IReadOnlyDictionary<string, object?> data, NodeCatalog catalog) =>
        WorkflowIO.LoadWorkflowData(data, catalog);

    private string DefaultNodeTitle(string typeId)
    {
        NodeDef? tdef = GetNodeDef(NodeTypeKey.New(typeId));
        if (tdef is not null && !string.IsNullOrEmpty(tdef.Label)) return tdef.Label;
        return typeId;
    }

    /// <summary>Return the effective node title after default-title normalization.</summary>
    public string DetNodeTitle(NodeKey node, string? typeId = null, NodeDef? tdef = null)
    {
        graphNodes.TryGetValue(node, out GraphNode? graphNode);
        string resolvedTypeId = typeId ?? graphNode?.typeId ?? string.Empty;
        string storedTitle    = graphNode?.title ?? string.Empty;
        string defaultTitle = tdef is not null && !string.IsNullOrEmpty(tdef.Label)
            ? tdef.Label
            : DefaultNodeTitle(resolvedTypeId);
        if (string.IsNullOrEmpty(storedTitle) ||
            storedTitle == resolvedTypeId ||
            storedTitle == defaultTitle)
            return defaultTitle;
        return storedTitle;
    }

    public string DetNodeTitle(string nodeId, string? typeId = null, NodeDef? tdef = null) =>
        DetNodeTitle(NodeKey.New(nodeId), typeId, tdef);

    // ────────────────────────────────────────────────────────────────────
    // Node definition resolution — graph-local fallbacks only
    // ────────────────────────────────────────────────────────────────────

    public override NodeDef? GetNodeDef(NodeTypeKey type)
    {
        string typeId = type;
        return _fallbackTypes.GetValueOrDefault(typeId);
    }

    public override List<NodeDef> GetNodeDefs() => _fallbackTypes.Values.ToList();

    public List<string> GetCategories()
    {
        List<string> cats = _fallbackTypes.Values
            .Select(t => t.Category)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (_fallbackTypes.Values.Any(t => (t.Description ?? "").StartsWith("[missing-node]")))
        {
            if (!cats.Contains("(missing)")) cats.Add("(missing)");
        }
        return cats;
    }

    public List<NodeDef> GetNodeDefsInCategory(string category)
    {
        return _fallbackTypes.Values
            .Where(t => t.Category == category)
            .ToList();
    }

    public override Vec2? GetNodeMinBodySize(NodeKey node, NodeTypeKey type, string? title = null)
    {
        NodeDef? tdef = GetNodeDef(type);
        if (tdef is null) return null;

        string? resolvedTitle = title;
        if (string.IsNullOrEmpty(resolvedTitle))
        {
            if (graphNodes.TryGetValue(node, out GraphNode? graphNode))
                resolvedTitle = graphNode.title ?? "";
        }
        if ((tdef.Description ?? "").StartsWith("[missing-node]"))
        {
            Vec2 fallbackSize = NodeSizing.CalcNodeBodySize(tdef, resolvedTitle);
            return fallbackSize;
        }
        Vec2 size = NodeSizing.CalcNodeBodySize(tdef, resolvedTitle);
        return size;
    }

    /// <summary>
    /// Best-effort deterministic execution order for linear workflow views.
    ///
    /// <para>
    /// ComfyUI executes a DAG. Bench/Drawer need a stable derived order for
    /// a non-graph presentation, so we topologically sort explicit links
    /// and fall back to lexical node-id order for disconnected/cyclic
    /// leftovers.
    /// </para>
    ///
    /// <para>Topology is derived from <c>_edges</c> rather than scanning
    /// inline link values in node inputs.</para>
    /// </summary>
    public List<NodeKey> ExecutionOrderNodes()
    {
        Dictionary<NodeKey, int>          indegree = graphNodes.Keys.ToDictionary(nid => nid, _ => 0);
        Dictionary<NodeKey, List<NodeKey>> outgoing = graphNodes.Keys.ToDictionary(nid => nid, _ => new List<NodeKey>());

        foreach (GraphEdge edge in edges.Values)
        {
            if (!outgoing.ContainsKey(edge.srcNode)) outgoing[edge.srcNode] = new List<NodeKey>();
            outgoing[edge.srcNode].Add(edge.dstNode);
            indegree[edge.dstNode] = indegree.GetValueOrDefault(edge.dstNode, 0) + 1;
        }

        static int Cmp(NodeKey a, NodeKey b)
        {
            return NodeIdSortKey(a.Value).CompareTo(NodeIdSortKey(b.Value));
        }

        List<NodeKey> ready = indegree.Where(kv => kv.Value == 0)
            .Select(kv => kv.Key)
            .ToList();
        ready.Sort(Cmp);
        List<NodeKey> ordered = new();
        while (ready.Count > 0)
        {
            NodeKey nid = ready[0];
            ready.RemoveAt(0);
            ordered.Add(nid);
            if (outgoing.TryGetValue(nid, out List<NodeKey>? outs))
            {
                List<NodeKey> outsSorted = new(outs);
                outsSorted.Sort(Cmp);
                foreach (NodeKey dst in outsSorted)
                {
                    indegree[dst] -= 1;
                    if (indegree[dst] == 0)
                    {
                        ready.Add(dst);
                        ready.Sort(Cmp);
                    }
                }
            }
        }

        HashSet<NodeKey> seen      = new(ordered);
        List<NodeKey>    leftovers = graphNodes.Keys.Where(nid => !seen.Contains(nid)).ToList();
        leftovers.Sort(Cmp);
        ordered.AddRange(leftovers);
        return ordered;
    }

    public List<string> ExecutionOrderNodeIds() =>
        ExecutionOrderNodes().Select(nid => nid.Value).ToList();

    // ────────────────────────────────────────────────────────────────────
    // Loading — from ComfyUI API format
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Load from ComfyUI's API prompt format.
    ///
    /// Replaces the current graph. The prompt dict maps string node IDs to
    /// <c>{class_type, inputs}</c>. Optional positions dict provides
    /// <c>(x, y)</c> per node — if not given, nodes get auto-layout
    /// positions. Optional sizes dict provides <c>(w, h)</c> per node for
    /// explicit sizing.
    /// </summary>
    public void LoadApiFormat(
        ComfyPromptDocument document,
        NodeCatalog? catalog = null,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeDef>? fallbackTypes = null) =>
        LoadApiFormat(document.Nodes, catalog, positions, sizes, fallbackTypes);

    public void LoadApiFormat(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prompt,
        NodeCatalog? catalog = null,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeDef>? fallbackTypes = null)
    {
        Dictionary<string, ComfyPromptNode> nodes = new(StringComparer.Ordinal);
        foreach ((string nid, IReadOnlyDictionary<string, object?> ndata) in prompt)
        {
            Dictionary<string, ComfyValue> inputs = new(StringComparer.Ordinal);
            if (ndata.TryGetValue("inputs", out object? inp) && inp is IReadOnlyDictionary<string, object?> rawInputs)
                foreach ((string key, object? val) in rawInputs)
                    inputs[key] = ToPromptInputComfyValue(val);

            string? title = null;
            if (ndata.TryGetValue("_meta", out object? metaVal) &&
                metaVal is IReadOnlyDictionary<string, object?> meta &&
                meta.TryGetValue("title", out object? t))
            {
                title = t?.ToString();
            }

            JsonObject? flags = null;
            if (ndata.TryGetValue("flags", out object? rawFlags))
                flags = JsonHelpers.LegacyObjectToJsonNode(rawFlags) as JsonObject;

            string typeId = ndata.TryGetValue("class_type", out object? ct) ? ct?.ToString() ?? "" : "";
            nodes[nid] = new ComfyPromptNode(typeId, inputs, title, flags);
        }

        LoadApiFormat(new ComfyPromptDocument(nodes), catalog, positions, sizes, fallbackTypes);
    }

    private void LoadApiFormat(
        IReadOnlyDictionary<string, ComfyPromptNode> prompt,
        NodeCatalog? catalog = null,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeDef>? fallbackTypes = null)
    {
        graphNodes.Clear();
        edges.Clear();
        _nodeParams.Clear();
        nextId = 1;
        _fallbackTypes.Clear();
        if (fallbackTypes is not null)
            foreach ((string k, NodeDef v) in fallbackTypes)
                _fallbackTypes[k] = v;

        foreach ((string nid, ComfyPromptNode ndata) in prompt)
        {
            NodeKey nodeKey = NodeKey.New(nid);
            Dictionary<string, ComfyValue> parameters = new(StringComparer.Ordinal);
            foreach ((string key, ComfyValue val) in ndata.Inputs)
            {
                if (val is not ComfyValue.Link)
                    parameters[key] = val;
            }
            (float X, float Y) pos = (0f, 0f);
            if (positions is not null && positions.TryGetValue(nid, out (float X, float Y) p))
                pos = p;
            Size2? sz = sizes is not null && sizes.TryGetValue(nid, out (float W, float H) s)
                ? new Size2(s.W, s.H)
                : null;

            string title = ndata.Title ?? "";

            NodeFlags flags = ndata.Flags is not null
                ? NodeFlags.Coerce(JsonHelpers.JsonNodeToLegacyObject(ndata.Flags))
                : new NodeFlags();

            _nodeParams[nodeKey] = parameters;
            graphNodes[nodeKey] = new GraphNode(
                nodeKey,
                NodeTypeKey.New(ndata.ClassType),
                new Vec2(pos.X, pos.Y),
                ToGraphParams(parameters),
                sz,
                title,
                flags);
            if (int.TryParse(nid, out int intId) && intId >= nextId)
                nextId = intId + 1;
        }

        foreach ((string nid, ComfyPromptNode ndata) in prompt)
        {
            NodeKey dstNode = NodeKey.New(nid);
            foreach ((string key, ComfyValue val) in ndata.Inputs)
            {
                if (val is not ComfyValue.Link link) continue;

                NodeKey srcNode = NodeKey.New(link.SourceNodeId);
                PinKey  srcPin  = OutputPinName(srcNode, link.OutputIndex, catalog);
                PinKey  dstPin  = PinKey.New(key);
                EdgeKey edge    = EdgeKey.New($"e_{dstNode}_{dstPin}");
                edges[edge] = new GraphEdge(edge, srcNode, srcPin, dstNode, dstPin);
            }
        }

        if (positions is null) AutoLayout();

        version += 1;
    }

    private void AutoLayout() => NodeSizing.AutoLayout(this);

    // ────────────────────────────────────────────────────────────────────
    // Internal helpers
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolve output slot index → pin name using the type def.
    ///
    /// The graph itself is catalog-free. Load/serde paths may pass a catalog
    /// when translating ComfyUI's output-slot indexes back to editor pin names;
    /// otherwise we fall back to synthesized missing-node definitions.
    /// </summary>
    private PinKey OutputPinName(NodeKey key, int index, NodeCatalog? catalog)
    {
        if (!graphNodes.TryGetValue(key, out GraphNode? node))
            return PinKey.New($"output_{index}");
        string ct = node.typeId;

        ComfyNodeDef? cdef = catalog?.Get(ct);
        if (cdef is not null && index < cdef.OutputName.Count)
            return PinKey.New(cdef.OutputName[index]);

        if (_fallbackTypes.TryGetValue(ct, out NodeDef? fb))
        {
            List<PinDef> outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            foreach (PinDef pin in outPins)
            {
                if (ComfyPinMetadata.TryGetOutputIndex(pin, out int pinIndex) && pinIndex == index)
                    return PinKey.New(pin.Name);
            }
            if (index < outPins.Count) return PinKey.New(outPins[index].Name);
        }

        return PinKey.New($"output_{index}");
    }

    public override string ToString() =>
        $"<WorkflowGraph {graphNodes.Count} nodes, {edges.Count} edges>";

    // ────────────────────────────────────────────────────────────────────
    // Shared helpers
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Check if a value in the inputs dict is a link
    /// <c>[src_node_id, output_index]</c>.
    ///
    /// ComfyUI convention: links are exactly <c>[str, int]</c> two-element
    /// lists. The <c>__value__</c> wrapper (for list widget values) is NOT
    /// a link. Shared across workflow.py and workflow_io.py — public helper.
    /// </summary>
    public static bool IsLinkValue(object? val)
    {
        if (val is ComfyValue.Link) return true;
        if (val is NodeValue.Array nodeArray)
            return nodeArray.Items.Count == 2 && nodeArray.Items[0] is NodeValue.Text && nodeArray.Items[1] is NodeValue.Number { Integral: true };
        if (val is not IReadOnlyList<object?> list || list.Count != 2) return false;
        object? a     = list[0];
        object? b     = list[1];
        bool    isStr = a is string;
        bool isInt = b is int or long or short or byte ||
                     (b is JsonElement je && je.ValueKind == JsonValueKind.Number);
        return isStr && isInt;
    }

    public ComfyValue? GetComfyNodeParam(NodeKey node, string key)
    {
        Dictionary<string, ComfyValue> parameters = GetComfyParams(node);
        return parameters.TryGetValue(key, out ComfyValue? value) ? value : null;
    }

    public void SetNodeParam(NodeKey nodeKey, string key, ComfyValue? value)
    {
        if (!graphNodes.TryGetValue(nodeKey, out GraphNode? node)) return;
        ComfyValue                     comfyValue = value ?? new ComfyValue.Null();
        Dictionary<string, ComfyValue> parameters = GetComfyParams(nodeKey);
        parameters[key]   = comfyValue;
        node.@params[key] = ToGraphParam(comfyValue);
        version++;
    }

    ComfyValue? INodeParamHost.GetNodeParam(NodeKey node, string key) =>
        GetComfyNodeParam(node, key);

    public override void SetNodeParam(NodeKey node, string key, NodeValue value) =>
        SetNodeParam(node, key, ToComfyValue(value));

    private Dictionary<string, ComfyValue> GetComfyParams(NodeKey nodeKey)
    {
        if (_nodeParams.TryGetValue(nodeKey, out Dictionary<string, ComfyValue>? parameters))
            return parameters;

        parameters = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
        if (graphNodes.TryGetValue(nodeKey, out GraphNode? node))
        {
            foreach ((string key, NodeValue value) in node.@params)
                parameters[key] = ToComfyValue(value);
        }
        _nodeParams[nodeKey] = parameters;
        return parameters;
    }

    // TODO[integration]: ψ9 should replace this GraphNode.@params bridge with
    // Vibekit.Widgets.Nodes.NodeValue so Oomfi no longer projects ComfyValue through
    // JSON-shaped object values for the editor boundary.
    private static Dictionary<string, NodeValue> ToGraphParams(IReadOnlyDictionary<string, ComfyValue> parameters)
    {
        Dictionary<string, NodeValue> result = new(StringComparer.Ordinal);
        foreach ((string key, ComfyValue value) in parameters)
            result[key] = ToGraphParam(value);
        return result;
    }

    private static NodeValue ToGraphParam(ComfyValue value)
    {
        NodeValue nodeValue = ToNodeValue(value);
        _bridgeTrace.TraceBoundary("comfy.to_node_value", $"kind={value.GetType().Name} node_kind={nodeValue.GetType().Name}");
        return nodeValue;
    }

    internal static NodeValue ToNodeValue(ComfyValue value) => value switch
    {
        ComfyValue.Null     => NodeValue.NullValue,
        ComfyValue.Bool b   => new NodeValue.Bool(b.Value),
        ComfyValue.Number n => new NodeValue.Number(n.Value, n.Integral),
        ComfyValue.Text t   => new NodeValue.Text(t.Value),
        ComfyValue.Link l   => new NodeValue.Array([new NodeValue.Text(l.SourceNodeId), new NodeValue.Number(l.OutputIndex, true)]),
        ComfyValue.Array a  => new NodeValue.Array(a.Items.Select(ToNodeValue).ToArray()),
        ComfyValue.Object o => new NodeValue.Object(o.Properties.ToDictionary(kv => kv.Key, kv => ToNodeValue(kv.Value), StringComparer.Ordinal)),
        var _               => NodeValue.NullValue
    };

    internal static ComfyValue ToComfyValue(NodeValue? value)
    {
        ComfyValue comfyValue = value switch
        {
            null                      => new ComfyValue.Null(),
            NodeValue.Null            => new ComfyValue.Null(),
            NodeValue.Bool b          => new ComfyValue.Bool(b.Value),
            NodeValue.Number n        => new ComfyValue.Number(n.Value, n.Integral),
            NodeValue.Text t          => new ComfyValue.Text(t.Value),
            NodeValue.Array a         => ToComfyArray(a.Items),
            NodeValue.Object o        => new ComfyValue.Object(o.Props.ToDictionary(kv => kv.Key, kv => ToComfyValue(kv.Value), StringComparer.Ordinal)),
            NodeValue.OpaqueJson json => ComfyValue.FromJson(json.Payload),
            var _                     => new ComfyValue.Null()
        };
        _bridgeTrace.TraceBoundary("node_value.to_comfy", $"node_kind={value?.GetType().Name ?? "null"} kind={comfyValue.GetType().Name}");
        return comfyValue;
    }

    internal static ComfyValue ToComfyValue(object? value) =>
        value is ComfyValue comfyValue
            ? comfyValue
            : ToComfyValue(NodeValue.FromLegacyObject(value));

    internal static ComfyValue ToPromptInputComfyValue(object? value)
    {
        if (value is ComfyValue comfyValue)
            return comfyValue is ComfyValue.Link ? comfyValue : ComfyValue.FromPromptInputJson(comfyValue.ToJson());

        JsonNode? node = JsonHelpers.LegacyObjectToJsonNode(value);
        return ComfyValue.FromPromptInputJson(node);
    }

    private static ComfyValue ToComfyArray(IReadOnlyList<NodeValue> items)
    {
        List<ComfyValue> result = new(items.Count);
        for (int i = 0; i < items.Count; i++)
            result.Add(ToComfyValue(items[i]));
        return new ComfyValue.Array(result);
    }

    internal static (int, string) NodeIdSortKey(string nodeId)
    {
        if (int.TryParse(nodeId, out int n))
            return (0, n.ToString("D16"));
        return (1, nodeId);
    }
}
