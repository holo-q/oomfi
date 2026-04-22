using Vibekit.Core.Util;
using Vibekit.Nodes.Ops;

namespace Oomfi.Platform;

// TODO[integration]: NodeRegistry, ComfyNodeDef, NodeInputDefs helpers
// come from Oomfi.Client once W6 finishes porting oomfi/client/.
// GraphNode, GraphEdge, NodeGraphBase, NodeFlags, NodeSizing live in
// Vibekit.Nodes (being ported by another worker).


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
public sealed class WorkflowGraph : NodeGraphBase
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.workflow_graph");

    private readonly NodeRegistry                    _registry;
    private readonly Dictionary<string, NodeTypeDef> _typeCache     = new();
    private readonly Dictionary<string, NodeTypeDef> _fallbackTypes = new();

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
    public static WorkflowGraph Load(IReadOnlyDictionary<string, object?> data, NodeRegistry registry)
    {
        var wf = new WorkflowGraph(registry);
        var (prompt, positions, sizes, fallbacks) = WorkflowIO.PrepareLoad(data, registry);
        wf.LoadApiFormat(prompt, positions, sizes, fallbacks);
        return wf;
    }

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
        var storedTitle = node?.title ?? string.Empty;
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

    // TODO[integration]: Size2/calc_node_body_size/calc_fallback_node_size
    // live in Vibekit.Nodes.NodeSizing + Oomfi.Gui.ComfyLayout. Signature
    // preserved so callers compile once those arrive.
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
            // TODO[integration]: ComfyLayout.CalcFallbackNodeSize
            return (160f, 80f);
        }
        // TODO[integration]: NodeSizing.CalcNodeBodySize(tdef, title: resolvedTitle)
        return (160f, 80f);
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

        var seen = new HashSet<string>(ordered);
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
        var parameters = new Dictionary<string, object?>();
        foreach (var inp in cdef.Inputs)
        {
            var dflt = NodeInputDefs.GetResolvedInputDefault(inp);
            if (dflt is not null)
                parameters[inp.Name] = dflt;
        }
        ComboHelpers.NormalizeInputs(parameters, cdef.Inputs);

        var title = !string.IsNullOrEmpty(cdef.DisplayName) ? cdef.DisplayName : typeId;
        var tdef  = TypeConversion.ConvertComfyToTypeDef(cdef);
        // TODO[integration]: NodeSizing.CalcNodeBodySize(tdef, title)
        var bodyW = 160f;
        var bodyH = 80f;

        var node = new GraphNode(
            id: nid,
            typeId: typeId,
            position: position,
            @params: parameters,
            size: new Size2(bodyW, bodyH),
            title: title,
            flags: new NodeFlags());
        graphNodes[nid] = node;
        version += 1;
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
    public Dictionary<string, object?> ToApiFormat()
    {
        var prompt = new Dictionary<string, object?>();
        foreach (var (nid, node) in graphNodes)
        {
            var inputs = new Dictionary<string, object?>(node.@params);
            foreach (var edge in edges.Values)
            {
                if (edge.dstNode == nid)
                {
                    var srcIdx = OutputPinIndex(edge.srcNode, edge.srcPin);
                    if (srcIdx is int idx)
                    {
                        // [src_node_id, output_index] — a JSON array of two elements.
                        inputs[edge.dstPin] = new object?[] { edge.srcNode, idx };
                    }
                }
            }
            var cdef = _registry.Get(node.typeId);
            if (cdef is not null)
                ComboHelpers.NormalizeInputs(inputs, cdef.Inputs);

            var entry = new Dictionary<string, object?>
            {
                ["class_type"] = node.typeId,
                ["inputs"]     = inputs,
            };
            if (!string.IsNullOrEmpty(node.title))
                entry["_meta"] = new Dictionary<string, object?> { ["title"] = node.title };

            // GraphNode.Flags is the Vibekit NodeFlags; project to the
            // sparse-bool shape the comfy JSON expects via the Nodes helper.
            var flagsDict = node.flags is null
                ? new Dictionary<string, object?>()
                : OpsHelpers.FlagsToSparseBools(node.flags)
                    .ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
            if (flagsDict.Count > 0) entry["flags"] = flagsDict;

            prompt[nid] = entry;
        }
        return prompt;
    }

    /// <summary>Restart-stable JSON payload with positions and sizes.</summary>
    public Dictionary<string, object?> Serialize()
    {
        var data = ToApiFormat();
        var posData = new Dictionary<string, object?>();
        var szData  = new Dictionary<string, object?>();
        foreach (var (nid, node) in graphNodes)
        {
            posData[nid] = new[] { node.position.X, node.position.Y };
            // GraphNode.Size is Vec2? (pixels); serialize as [w, h] pair.
            if (node.size is { } sz)
                szData[nid] = new[] { sz.X, sz.Y };
        }
        data["_positions"] = posData;
        if (szData.Count > 0) data["_sizes"] = szData;
        return data;
    }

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
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> prompt,
        IReadOnlyDictionary<string, (float X, float Y)>? positions = null,
        IReadOnlyDictionary<string, (float W, float H)>? sizes = null,
        IReadOnlyDictionary<string, NodeTypeDef>? fallbackTypes = null)
    {
        graphNodes.Clear();
        edges.Clear();
        nextId = 1;

        foreach (var (nid, ndata) in prompt)
        {
            var parameters = new Dictionary<string, object?>();
            var rawInputs = ndata.TryGetValue("inputs", out var inp) && inp is IReadOnlyDictionary<string, object?> ri
                ? ri
                : new Dictionary<string, object?>();
            foreach (var (key, val) in rawInputs)
            {
                if (IsLinkValue(val))
                {
                    var arr = (IReadOnlyList<object?>)val!;
                    var srcId  = arr[0]!.ToString()!;
                    var srcIdx = Convert.ToInt32(arr[1]);
                    var srcPin = OutputPinName(srcId, srcIdx);
                    var eid    = $"e_{nid}_{key}";
                    edges[eid] = new GraphEdge(eid, srcId, srcPin, nid, key);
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

            var title = "";
            if (ndata.TryGetValue("_meta", out var metaVal) &&
                metaVal is IReadOnlyDictionary<string, object?> meta &&
                meta.TryGetValue("title", out var t))
            {
                title = t?.ToString() ?? "";
            }

            // TODO[integration]: NodeFlags.Coerce lives on Vibekit.Nodes.NodeFlags.
            var flags = ndata.TryGetValue("flags", out var rawFlags)
                ? NodeFlags.Coerce(rawFlags)
                : new NodeFlags();

            var typeId2 = ndata.TryGetValue("class_type", out var ct) ? ct?.ToString() ?? "" : "";
            graphNodes[nid] = new GraphNode(
                id: nid,
                typeId: typeId2,
                position: new Vec2(pos.X, pos.Y),
                @params: parameters,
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
        // TODO[integration]: AutoLayout is a shared DAG-aware layered
        // layout in Vibekit.Nodes (oomfi/graph/workflow_graph.py delegates
        // to imgui_vibekit.widgets.nodes.node_sizing.auto_layout).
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
                if (cdef.OutputName[i] == pinName) return i;
            // Fallback: try output type names
            for (var i = 0; i < cdef.Output.Count; i++)
                if (cdef.Output[i] == pinName) return i;
            return null;
        }

        // Fallback type path
        if (_fallbackTypes.TryGetValue(ct, out var fb))
        {
            var outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            for (var i = 0; i < outPins.Count; i++)
                if (outPins[i].Name == pinName) return i;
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
        if (val is not IReadOnlyList<object?> list || list.Count != 2) return false;
        var a = list[0];
        var b = list[1];
        var isStr = a is string;
        var isInt = b is int or long or short or byte ||
                    (b is JsonElement je && je.ValueKind == JsonValueKind.Number);
        return isStr && isInt;
    }

    internal static (int, string) NodeIdSortKey(string nodeId)
    {
        if (int.TryParse(nodeId, out var n))
            return (0, n.ToString("D16"));
        return (1, nodeId);
    }
}
