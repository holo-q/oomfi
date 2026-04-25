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

    private readonly NodeCatalog                                       _catalog;
    private readonly Dictionary<string, NodeTypeDef>                    _typeCache     = new();
    private readonly Dictionary<string, NodeTypeDef>                    _fallbackTypes = new();
    private readonly Dictionary<string, Dictionary<string, ComfyValue>> _nodeParams    = new();

    public WorkflowGraph(NodeCatalog catalog)
    {
        _catalog = catalog;
    }

    public NodeCatalog Catalog => _catalog;

    /// <summary>Number of nodes in the graph — public read-only accessor.</summary>
    public int NodeCount => graphNodes.Count;

    /// <summary>Read-only view of synthesized fallback types for missing nodes.</summary>
    public IReadOnlyDictionary<string, NodeTypeDef> FallbackTypes => _fallbackTypes;

    /// <summary>
    /// One-shot factory: format dispatch + fallback synthesis + load.
    /// Mirrors the classmethod <c>WorkflowGraph.Load</c> in Python —
    /// preserved as a PascalCase method to carry the original name forward.
    /// </summary>
    public static WorkflowGraph Load(ComfyPromptDocument document, NodeCatalog catalog)
    {
        WorkflowGraph                   wf        = new(catalog);
        Dictionary<string, NodeTypeDef> fallbacks = WorkflowIO.SynthesizeApiFallbackTypes(catalog, document);
        wf.LoadApiFormat(document, fallbackTypes: fallbacks);
        return wf;
    }

    public static WorkflowGraph Load(IReadOnlyDictionary<string, object?> data, NodeCatalog catalog) =>
        WorkflowIO.LoadWorkflowData(data, catalog);

    private string DefaultNodeTitle(string typeId)
    {
        NodeTypeDef? tdef = GetNodeType(NodeTypeKey.New(typeId));
        if (tdef is not null && !string.IsNullOrEmpty(tdef.Label)) return tdef.Label;
        ComfyNodeDef? cdef = _catalog.Get(typeId);
        if (cdef is not null && !string.IsNullOrEmpty(cdef.DisplayName)) return cdef.DisplayName;
        return typeId;
    }

    /// <summary>Return the effective node title after default-title normalization.</summary>
    public string DetNodeTitle(string nodeId, string? typeId = null, NodeTypeDef? tdef = null)
    {
        graphNodes.TryGetValue(nodeId, out GraphNode? node);
        string resolvedTypeId = typeId ?? node?.typeId ?? string.Empty;
        string storedTitle    = node?.title ?? string.Empty;
        string defaultTitle = tdef is not null && !string.IsNullOrEmpty(tdef.Label)
            ? tdef.Label
            : DefaultNodeTitle(resolvedTypeId);
        if (string.IsNullOrEmpty(storedTitle) ||
            storedTitle == resolvedTypeId ||
            storedTitle == defaultTitle)
            return defaultTitle;
        return storedTitle;
    }

    // ────────────────────────────────────────────────────────────────────
    // Type resolution — ComfyUI registry bridge
    // ────────────────────────────────────────────────────────────────────

    public override NodeTypeDef? GetNodeType(NodeTypeKey type)
    {
        string typeId = type;
        if (_typeCache.TryGetValue(typeId, out NodeTypeDef? cached)) return cached;
        ComfyNodeDef? cdef = _catalog.Get(typeId);
        if (cdef is not null)
        {
            NodeTypeDef tdef = TypeConversion.ConvertComfyToTypeDef(cdef);
            _typeCache[typeId] = tdef;
            return tdef;
        }
        // Fallback: synthesized from web format data (offline loading)
        return _fallbackTypes.GetValueOrDefault(typeId);
    }

    public override List<NodeTypeDef> GetAllTypes()
    {
        List<NodeTypeDef> result = new();
        foreach (string name in _catalog.Defs.Keys)
        {
            NodeTypeDef? tdef = GetNodeType(NodeTypeKey.New(name));
            if (tdef is not null) result.Add(tdef);
        }
        return result;
    }

    public List<string> GetCategories()
    {
        List<string> cats = _catalog.Categories().ToList();
        if (_fallbackTypes.Values.Any(t => (t.Description ?? "").StartsWith("[missing-node]")))
        {
            if (!cats.Contains("(missing)")) cats.Add("(missing)");
        }
        return cats;
    }

    public List<NodeTypeDef> GetTypesInCategory(string category)
    {
        List<NodeTypeDef> result = new();
        foreach (ComfyNodeDef cdef in _catalog.Defs.Values)
        {
            if (cdef.Category == category)
            {
                NodeTypeDef? tdef = GetNodeType(NodeTypeKey.New(cdef.Name));
                if (tdef is not null) result.Add(tdef);
            }
        }
        if (category == "(missing)")
        {
            result.AddRange(_fallbackTypes.Values
                .Where(t => (t.Description ?? "").StartsWith("[missing-node]")));
        }
        return result;
    }

    public override Vec2? GetNodeMinBodySize(NodeKey node, NodeTypeKey type, string? title = null)
    {
        NodeTypeDef? tdef = GetNodeType(type);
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
    public List<string> ExecutionOrderNodeIds()
    {
        Dictionary<string, int>          indegree = graphNodes.Keys.ToDictionary(nid => nid, _ => 0);
        Dictionary<string, List<string>> outgoing = graphNodes.Keys.ToDictionary(nid => nid, _ => new List<string>());

        foreach (GraphEdge edge in edges.Values)
        {
            if (!outgoing.ContainsKey(edge.srcNode)) outgoing[edge.srcNode] = new List<string>();
            outgoing[edge.srcNode].Add(edge.dstNode);
            indegree[edge.dstNode] = indegree.GetValueOrDefault(edge.dstNode, 0) + 1;
        }

        static int Cmp(string a, string b)
        {
            return NodeIdSortKey(a).CompareTo(NodeIdSortKey(b));
        }

        List<string> ready = indegree.Where(kv => kv.Value == 0)
            .Select(kv => kv.Key)
            .ToList();
        ready.Sort(Cmp);
        List<string> ordered = new();
        while (ready.Count > 0)
        {
            string nid = ready[0];
            ready.RemoveAt(0);
            ordered.Add(nid);
            if (outgoing.TryGetValue(nid, out List<string>? outs))
            {
                List<string> outsSorted = new(outs);
                outsSorted.Sort(Cmp);
                foreach (string dst in outsSorted)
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

        HashSet<string> seen      = new(ordered);
        List<string>    leftovers = graphNodes.Keys.Where(nid => !seen.Contains(nid)).ToList();
        leftovers.Sort(Cmp);
        ordered.AddRange(leftovers);
        return ordered;
    }

    // ────────────────────────────────────────────────────────────────────
    // NodeGraphModel — mutate
    // ────────────────────────────────────────────────────────────────────

    public override GraphNode? AddNode(NodeTypeKey type, Vec2 position)
    {
        NodeKey nid = NodeKey.New(nextId.ToString());
        nextId += 1;

        GraphNode node = new(
            nid,
            type,
            position,
            new Dictionary<string, NodeValue>(),
            null,
            type,
            new NodeFlags());
        graphNodes[nid] =  node;
        version         += 1;
        return node;
    }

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
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null) =>
        LoadApiFormat(document.Nodes, positions, sizes, fallbackTypes);

    public void LoadApiFormat(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prompt,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null)
    {
        Dictionary<string, ComfyPromptNode> nodes = new(StringComparer.Ordinal);
        foreach ((string nid, IReadOnlyDictionary<string, object?> ndata) in prompt)
        {
            Dictionary<string, ComfyValue> inputs = new(StringComparer.Ordinal);
            if (ndata.TryGetValue("inputs", out object? inp) && inp is IReadOnlyDictionary<string, object?> rawInputs)
                foreach ((string key, object? val) in rawInputs)
                    inputs[key] = ToComfyValue(val);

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

        LoadApiFormat(new ComfyPromptDocument(nodes), positions, sizes, fallbackTypes);
    }

    private void LoadApiFormat(
        IReadOnlyDictionary<string, ComfyPromptNode> prompt,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null)
    {
        graphNodes.Clear();
        edges.Clear();
        _nodeParams.Clear();
        nextId = 1;

        foreach ((string nid, ComfyPromptNode ndata) in prompt)
        {
            Dictionary<string, ComfyValue> parameters = new(StringComparer.Ordinal);
            foreach ((string key, ComfyValue val) in ndata.Inputs)
            {
                if (val is ComfyValue.Link link)
                {
                    string srcPin = OutputPinName(link.SourceNodeId, link.OutputIndex);
                    string eid    = $"e_{nid}_{key}";
                    edges[eid] = new GraphEdge(
                        EdgeKey.New(eid),
                        NodeKey.New(link.SourceNodeId),
                        PinKey.New(srcPin),
                        NodeKey.New(nid),
                        PinKey.New(key));
                } else
                {
                    parameters[key] = val;
                }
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

            _nodeParams[nid] = parameters;
            graphNodes[nid] = new GraphNode(
                NodeKey.New(nid),
                NodeTypeKey.New(ndata.ClassType),
                new Vec2(pos.X, pos.Y),
                ToGraphParams(parameters),
                sz,
                title,
                flags);
            if (int.TryParse(nid, out int intId) && intId >= nextId)
                nextId = intId + 1;
        }

        if (positions is null) AutoLayout();

        if (fallbackTypes is not null)
            foreach ((string k, NodeTypeDef v) in fallbackTypes)
                _fallbackTypes[k] = v;

        version += 1;
    }

    private void AutoLayout() => NodeSizing.AutoLayout(this);

    // ────────────────────────────────────────────────────────────────────
    // Internal helpers
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Resolve output slot index → pin name using the type def.
    ///
    /// Checks registry first, then fallback types synthesized from web
    /// format data (offline loading without server).
    /// </summary>
    private string OutputPinName(string nodeId, int index)
    {
        if (!graphNodes.TryGetValue(nodeId, out GraphNode? node))
            return $"output_{index}";
        string ct = node.typeId;

        ComfyNodeDef? cdef = _catalog.Get(ct);
        if (cdef is not null && index < cdef.OutputName.Count)
            return cdef.OutputName[index];

        if (_fallbackTypes.TryGetValue(ct, out NodeTypeDef? fb))
        {
            List<PinDef> outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            if (index < outPins.Count) return outPins[index].Name;
        }

        return $"output_{index}";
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

    private static ComfyValue ToComfyArray(IReadOnlyList<NodeValue> items)
    {
        if (items.Count == 2 &&
            items[0] is NodeValue.Text source &&
            items[1] is NodeValue.Number { Integral: true } output)
        {
            return new ComfyValue.Link(source.Value, (int)output.Value);
        }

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
