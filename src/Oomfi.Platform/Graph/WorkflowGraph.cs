using Vibekit.Core.Util;
using Vibekit.Nodes.Ops;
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
public sealed class WorkflowGraph : NodeGraphBase, INodeParamHost
{
    private static readonly TraceLogger _trace       = TraceLogger.Get("oomfi.workflow_graph");
    private static readonly TraceLogger _bridgeTrace = TraceLogger.Get("oomfi.comfy.bridge");

    private readonly NodeRegistry                                       _registry;
    private readonly Dictionary<string, NodeTypeDef>                    _typeCache     = new();
    private readonly Dictionary<string, NodeTypeDef>                    _fallbackTypes = new();
    private readonly Dictionary<string, Dictionary<string, ComfyValue>> _nodeParams    = new();

    public WorkflowGraph(NodeRegistry registry)
    {
        _registry = registry;
    }

    public NodeRegistry Registry => _registry;

    /// <summary>Number of nodes in the graph — public read-only accessor.</summary>
    public int NodeCount => graphNodes.Count;

    /// <summary>Read-only view of synthesized fallback types for missing nodes.</summary>
    public IReadOnlyDictionary<string, NodeTypeDef> FallbackTypes => _fallbackTypes;

    /// <summary>
    /// One-shot factory: format dispatch + fallback synthesis + load.
    /// Mirrors the classmethod <c>WorkflowGraph.Load</c> in Python —
    /// preserved as a PascalCase method to carry the original name forward.
    /// </summary>
    public static WorkflowGraph Load(ComfyPromptDocument document, NodeRegistry registry)
    {
        var wf        = new WorkflowGraph(registry);
        var fallbacks = WorkflowIo.SynthesizeApiFallbackTypes(registry, document);
        wf.LoadApiFormat(document, fallbackTypes: fallbacks);
        return wf;
    }

    public static WorkflowGraph Load(IReadOnlyDictionary<string, object?> data, NodeRegistry registry) =>
        WorkflowIo.LoadWorkflowData(data, registry);

    private string DefaultNodeTitle(string typeId)
    {
        var tdef = GetNodeType(typeId);
        if (tdef is not null && !string.IsNullOrEmpty(tdef.Label)) return tdef.Label;
        var cdef = _registry.Get(typeId);
        if (cdef is not null && !string.IsNullOrEmpty(cdef.DisplayName)) return cdef.DisplayName;
        return typeId;
    }

    /// <summary>Return the effective node title after default-title normalization.</summary>
    public string DetNodeTitle(string nodeId, string? typeId = null, NodeTypeDef? tdef = null)
    {
        graphNodes.TryGetValue(nodeId, out var node);
        var resolvedTypeId = typeId ?? node?.typeId ?? string.Empty;
        var storedTitle    = node?.title ?? string.Empty;
        var defaultTitle = (tdef is not null && !string.IsNullOrEmpty(tdef.Label))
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

    public override NodeTypeDef? GetNodeType(string typeId)
    {
        if (_typeCache.TryGetValue(typeId, out var cached)) return cached;
        var cdef = _registry.Get(typeId);
        if (cdef is not null)
        {
            var tdef = TypeConversion.ConvertComfyToTypeDef(cdef);
            _typeCache[typeId] = tdef;
            return tdef;
        }
        // Fallback: synthesized from web format data (offline loading)
        return _fallbackTypes.GetValueOrDefault(typeId);
    }

    public override List<NodeTypeDef> GetAllTypes()
    {
        var result = new List<NodeTypeDef>();
        foreach (var name in _registry.Defs.Keys)
        {
            var tdef = GetNodeType(name);
            if (tdef is not null) result.Add(tdef);
        }
        return result;
    }

    public List<string> GetCategories()
    {
        var cats = _registry.Categories().ToList();
        if (_fallbackTypes.Values.Any(t => (t.Description ?? "").StartsWith("[missing-node]")))
        {
            if (!cats.Contains("(missing)")) cats.Add("(missing)");
        }
        return cats;
    }

    public List<NodeTypeDef> GetTypesInCategory(string category)
    {
        var result = new List<NodeTypeDef>();
        foreach (var cdef in _registry.Defs.Values)
        {
            if (cdef.Category == category)
            {
                var tdef = GetNodeType(cdef.Name);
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

    public (float W, float H)? GetNodeMinBodySize(string nodeId, string typeId, string? title = null)
    {
        var tdef = GetNodeType(typeId);
        if (tdef is null) return null;

        var resolvedTitle = title;
        if (string.IsNullOrEmpty(resolvedTitle))
        {
            if (graphNodes.TryGetValue(nodeId, out var node))
                resolvedTitle = node.title ?? "";
        }
        if ((tdef.Description ?? "").StartsWith("[missing-node]"))
        {
            var fallbackSize = NodeSizing.CalcNodeBodySize(tdef, title: resolvedTitle);
            return (fallbackSize.X, fallbackSize.Y);
        }
        var size = NodeSizing.CalcNodeBodySize(tdef, title: resolvedTitle);
        return (size.X, size.Y);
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
        var indegree = graphNodes.Keys.ToDictionary(nid => nid, _ => 0);
        var outgoing = graphNodes.Keys.ToDictionary(nid => nid, _ => new List<string>());

        foreach (var edge in edges.Values)
        {
            if (!outgoing.ContainsKey(edge.srcNode)) outgoing[edge.srcNode] = new List<string>();
            outgoing[edge.srcNode].Add(edge.dstNode);
            indegree[edge.dstNode] = indegree.GetValueOrDefault(edge.dstNode, 0) + 1;
        }

        static int Cmp(string a, string b) => NodeIdSortKey(a).CompareTo(NodeIdSortKey(b));

        var ready = indegree.Where(kv => kv.Value == 0)
            .Select(kv => kv.Key)
            .ToList();
        ready.Sort(Cmp);
        var ordered = new List<string>();
        while (ready.Count > 0)
        {
            var nid = ready[0];
            ready.RemoveAt(0);
            ordered.Add(nid);
            if (outgoing.TryGetValue(nid, out var outs))
            {
                var outsSorted = new List<string>(outs);
                outsSorted.Sort(Cmp);
                foreach (var dst in outsSorted)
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

        var seen      = new HashSet<string>(ordered);
        var leftovers = graphNodes.Keys.Where(nid => !seen.Contains(nid)).ToList();
        leftovers.Sort(Cmp);
        ordered.AddRange(leftovers);
        return ordered;
    }

    // ────────────────────────────────────────────────────────────────────
    // NodeGraphModel — mutate
    // ────────────────────────────────────────────────────────────────────

    public override GraphNode? AddNode(string typeId, Vec2 position)
    {
        var cdef = _registry.Get(typeId);
        if (cdef is null)
        {
            _trace.TraceWarn("workflow.add_node.unknown_type", typeId);
            return null;
        }

        var nid = nextId.ToString();
        nextId += 1;

        // Build default inputs from the node def
        var comfyParameters = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
        foreach (var inp in cdef.Inputs)
        {
            var dflt = NodeInputDefs.GetResolvedInputDefault(inp);
            if (dflt is not null)
                comfyParameters[inp.Name] = ToComfyValue(dflt);
        }
        ComboHelpers.NormalizeInputs(comfyParameters, cdef.Inputs);

        var title    = !string.IsNullOrEmpty(cdef.DisplayName) ? cdef.DisplayName : typeId;
        var tdef     = TypeConversion.ConvertComfyToTypeDef(cdef);
        var bodySize = NodeSizing.CalcNodeBodySize(tdef, title);
        _nodeParams[nid] = comfyParameters;

        var node = new GraphNode(
            id: nid,
            typeId: typeId,
            position: position,
            @params: ToGraphParams(comfyParameters),
            size: new Size2(bodySize.X, bodySize.Y),
            title: title,
            flags: new NodeFlags());
        graphNodes[nid] =  node;
        version         += 1;
        return node;
    }

    // ────────────────────────────────────────────────────────────────────
    // Serialization — to/from ComfyUI API format
    // ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Rebuild ComfyUI API prompt format on demand.
    ///
    /// Links are re-inlined as <c>[src_node_id, output_index]</c> tuples.
    /// This is the cold path — only called for execution and save.
    /// </summary>
    public ComfyPromptDocument ToPromptDocument()
    {
        var nodes = new Dictionary<string, ComfyPromptNode>(StringComparer.Ordinal);
        foreach (var (nid, node) in graphNodes)
        {
            var inputs = GetComfyParams(nid);
            foreach (var edge in edges.Values)
            {
                if (edge.dstNode == nid)
                {
                    var srcIdx = OutputPinIndex(edge.srcNode, edge.srcPin);
                    if (srcIdx is { } idx)
                        inputs[edge.dstPin] = new ComfyValue.Link(edge.srcNode, idx);
                }
            }
            var cdef = _registry.Get(node.typeId);
            if (cdef is not null)
                ComboHelpers.NormalizeInputs(inputs, cdef.Inputs);

            // GraphNode.Flags is the Vibekit NodeFlags; project to the
            // sparse-bool shape the comfy JSON expects via the Nodes helper.
            JsonObject? flags = null;
            if (node.flags is not null)
            {
                var flagsDict = OpsHelpers.FlagsToSparseBools(node.flags);
                if (flagsDict.Count > 0)
                {
                    flags = new JsonObject();
                    foreach (var (key, value) in flagsDict)
                        flags[key] = value;
                }
            }

            nodes[nid] = new ComfyPromptNode(
                node.typeId,
                inputs,
                string.IsNullOrEmpty(node.title) ? null : node.title,
                flags);
        }
        return new ComfyPromptDocument(nodes);
    }

    public JsonObject ToApiJson() => ToPromptDocument().ToJson();

    public Dictionary<string, object?> ToApiFormat()
    {
        var json = ToApiJson();
        return JsonHelpers.JsonObjectToLegacyDictionary(json);
    }

    /// <summary>Restart-stable JSON payload with positions and sizes.</summary>
    public JsonObject Serialize()
    {
        var data    = ToApiJson();
        var posData = new JsonObject();
        var szData  = new JsonObject();
        foreach (var (nid, node) in graphNodes)
        {
            posData[nid] = new JsonArray(node.position.X, node.position.Y);
            // GraphNode.Size is Vec2? (pixels); serialize as [w, h] pair.
            if (node.size is { } sz)
                szData[nid] = new JsonArray(sz.X, sz.Y);
        }
        data["_positions"] = posData;
        if (szData.Count > 0) data["_sizes"] = szData;
        return data;
    }

    public Dictionary<string, object?> SerializeLegacy() =>
        JsonHelpers.JsonObjectToLegacyDictionary(Serialize());

    public HashSet<string> GetMissingNodeTypes()
    {
        var missing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in graphNodes.Values)
        {
            if (!string.IsNullOrEmpty(node.typeId) && _registry.Get(node.typeId) is null)
                missing.Add(node.typeId);
        }
        return missing;
    }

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
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null)
    {
        LoadApiFormat(document.Nodes, positions, sizes, fallbackTypes);
    }

    public void LoadApiFormat(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prompt,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null)
    {
        var nodes = new Dictionary<string, ComfyPromptNode>(StringComparer.Ordinal);
        foreach (var (nid, ndata) in prompt)
        {
            var inputs = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
            if (ndata.TryGetValue("inputs", out var inp) && inp is IReadOnlyDictionary<string, object?> rawInputs)
                foreach (var (key, val) in rawInputs)
                    inputs[key] = ToComfyValue(val);

            string? title = null;
            if (ndata.TryGetValue("_meta", out var metaVal) &&
                metaVal is IReadOnlyDictionary<string, object?> meta &&
                meta.TryGetValue("title", out var t))
            {
                title = t?.ToString();
            }

            JsonObject? flags = null;
            if (ndata.TryGetValue("flags", out var rawFlags))
                flags = JsonHelpers.LegacyObjectToJsonNode(rawFlags) as JsonObject;

            var typeId = ndata.TryGetValue("class_type", out var ct) ? ct?.ToString() ?? "" : "";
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

        foreach (var (nid, ndata) in prompt)
        {
            var parameters = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
            foreach (var (key, val) in ndata.Inputs)
            {
                if (val is ComfyValue.Link link)
                {
                    var srcPin = OutputPinName(link.SourceNodeId, link.OutputIndex);
                    var eid    = $"e_{nid}_{key}";
                    edges[eid] = new GraphEdge(eid, link.SourceNodeId, srcPin, nid, key);
                }
                else
                {
                    parameters[key] = val;
                }
            }
            (float X, float Y) pos = (0f, 0f);
            if (positions is not null && positions.TryGetValue(nid, out var p))
                pos = p;
            Size2? sz = sizes is not null && sizes.TryGetValue(nid, out var s)
                ? new Size2(s.W, s.H)
                : null;

            var title = ndata.Title ?? "";

            var flags = ndata.Flags is not null
                ? NodeFlags.Coerce(JsonHelpers.JsonNodeToLegacyObject(ndata.Flags))
                : new NodeFlags();

            _nodeParams[nid] = parameters;
            graphNodes[nid] = new GraphNode(
                id: nid,
                typeId: ndata.ClassType,
                position: new Vec2(pos.X, pos.Y),
                @params: ToGraphParams(parameters),
                size: sz,
                title: title,
                flags: flags);
            if (int.TryParse(nid, out var intId) && intId >= nextId)
                nextId = intId + 1;
        }

        if (positions is null) AutoLayout();

        if (fallbackTypes is not null)
            foreach (var (k, v) in fallbackTypes)
                _fallbackTypes[k] = v;

        version += 1;
    }

    private void AutoLayout()
    {
        NodeSizing.AutoLayout(this);
    }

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
        if (!graphNodes.TryGetValue(nodeId, out var node))
            return $"output_{index}";
        var ct = node.typeId;

        var cdef = _registry.Get(ct);
        if (cdef is not null && index < cdef.OutputName.Count)
            return cdef.OutputName[index];

        if (_fallbackTypes.TryGetValue(ct, out var fb))
        {
            var outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            if (index < outPins.Count) return outPins[index].Name;
        }

        return $"output_{index}";
    }

    private int? OutputPinIndex(string nodeId, string pinName)
    {
        if (!graphNodes.TryGetValue(nodeId, out var node))
            return null;
        var ct = node.typeId;

        // Registry path
        var cdef = _registry.Get(ct);
        if (cdef is not null)
        {
            for (var i = 0; i < cdef.OutputName.Count; i++)
                if (cdef.OutputName[i] == pinName)
                    return i;
            // Fallback: try output type names
            for (var i = 0; i < cdef.Output.Count; i++)
                if (cdef.Output[i] == pinName)
                    return i;
            return null;
        }

        // Fallback type path
        if (_fallbackTypes.TryGetValue(ct, out var fb))
        {
            var outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            for (var i = 0; i < outPins.Count; i++)
                if (outPins[i].Name == pinName)
                    return i;
        }
        return null;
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
        var a     = list[0];
        var b     = list[1];
        var isStr = a is string;
        var isInt = b is int or long or short or byte ||
                    (b is JsonElement je && je.ValueKind == JsonValueKind.Number);
        return isStr && isInt;
    }

    public ComfyValue? GetComfyNodeParam(string nodeId, string key)
    {
        var parameters = GetComfyParams(nodeId);
        return parameters.TryGetValue(key, out var value) ? value : null;
    }

    public void SetNodeParam(string nodeId, string key, ComfyValue? value)
    {
        if (!graphNodes.TryGetValue(nodeId, out var node)) return;
        var comfyValue = value ?? new ComfyValue.Null();
        var parameters = GetComfyParams(nodeId);
        parameters[key]   = comfyValue;
        node.@params[key] = ToGraphParam(comfyValue);
        version++;
    }

    ComfyValue? INodeParamHost.GetNodeParam(string nodeId, string key) =>
        GetComfyNodeParam(nodeId, key);

    public override void SetNodeParam(string nodeId, string key, NodeValue value) =>
        SetNodeParam(nodeId, key, ToComfyValue(value));

    private Dictionary<string, ComfyValue> GetComfyParams(string nodeId)
    {
        if (_nodeParams.TryGetValue(nodeId, out var parameters))
            return parameters;

        parameters = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);
        if (graphNodes.TryGetValue(nodeId, out var node))
        {
            foreach (var (key, value) in node.@params)
                parameters[key] = ToComfyValue(value);
        }
        _nodeParams[nodeId] = parameters;
        return parameters;
    }

    // TODO[integration]: ψ9 should replace this GraphNode.@params bridge with
    // Vibekit.Nodes.NodeValue so Oomfi no longer projects ComfyValue through
    // JSON-shaped object values for the editor boundary.
    private static Dictionary<string, NodeValue> ToGraphParams(IReadOnlyDictionary<string, ComfyValue> parameters)
    {
        var result = new Dictionary<string, NodeValue>(StringComparer.Ordinal);
        foreach (var (key, value) in parameters)
            result[key] = ToGraphParam(value);
        return result;
    }

    private static NodeValue ToGraphParam(ComfyValue value)
    {
        var nodeValue = ToNodeValue(value);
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
        _                   => NodeValue.NullValue,
    };

    internal static ComfyValue ToComfyValue(NodeValue? value)
    {
        var comfyValue = value switch
        {
            null                      => new ComfyValue.Null(),
            NodeValue.Null            => new ComfyValue.Null(),
            NodeValue.Bool b          => new ComfyValue.Bool(b.Value),
            NodeValue.Number n        => new ComfyValue.Number(n.Value, n.Integral),
            NodeValue.Text t          => new ComfyValue.Text(t.Value),
            NodeValue.Array a         => ToComfyArray(a.Items),
            NodeValue.Object o        => new ComfyValue.Object(o.Props.ToDictionary(kv => kv.Key, kv => ToComfyValue(kv.Value), StringComparer.Ordinal)),
            NodeValue.OpaqueJson json => ComfyValue.FromJson(json.Payload),
            _                         => new ComfyValue.Null(),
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

        var result = new List<ComfyValue>(items.Count);
        for (var i = 0; i < items.Count; i++)
            result.Add(ToComfyValue(items[i]));
        return new ComfyValue.Array(result);
    }

    internal static (int, string) NodeIdSortKey(string nodeId)
    {
        if (int.TryParse(nodeId, out var n))
            return (0, n.ToString("D16"));
        return (1, nodeId);
    }
}
