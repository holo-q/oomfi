using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Schema;

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Png.Chunks;

using Vibekit.Core.Util;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Ops;
using Vibekit.Nodes.Render;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Graph;

/// <summary>
/// Workflow serialization — load/save ComfyUI JSON formats.
///
/// <para>Handles two ComfyUI JSON formats:</para>
///
/// <list type="number">
///   <item>
///     <term>API format</term>
///     <description>What <c>POST /prompt</c> expects. Flat dict of
///       <c>{node_id: {class_type, inputs}}</c>. Links are inline
///       <c>[source_node_id, output_index]</c> tuples in input values.
///       No positions.</description>
///   </item>
///   <item>
///     <term>Web/frontend format</term>
///     <description>What the ComfyUI web UI saves.
///       <c>{last_node_id, last_link_id, nodes: [...], links: [...], ...}</c>.
///       Includes positions, sizes, widget values, and explicit link
///       arrays. This is the format saved by File → Save in the ComfyUI
///       web frontend.</description>
///   </item>
/// </list>
///
/// <para>Both formats can be loaded into a <see cref="WorkflowGraph"/>. On
/// save, we use the API format (compact, sufficient for execution) with
/// an optional <c>extra_data</c> envelope that embeds the web format for
/// round-tripping.</para>
///
/// Direct port of Python <c>oomfi.graph.workflow_io</c>.
/// </summary>
public static class WorkflowIO
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.workflow_io");
    private static readonly IReadOnlyDictionary<string, NodeDef> noFallbackTypes =
        new Dictionary<string, NodeDef>(StringComparer.Ordinal);

    /// <summary>
    /// Load a workflow from a ComfyUI JSON file.
    ///
    /// Auto-detects the format: if the top-level dict has <c>nodes</c> and
    /// <c>links</c> keys, it's the web format. Otherwise it's the API format.
    /// </summary>
    public static WorkflowGraph LoadWorkflow(string path, NodeCatalog catalog) =>
        LoadWorkflow(path, catalog, out _);

    public static WorkflowGraph LoadWorkflow(
        string path,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        using IDisposable span = _log.TraceSpan("workflow.load");
        fallbackTypes = new Dictionary<string, NodeDef>(StringComparer.Ordinal);

        if (!File.Exists(path))
        {
            _log.TraceWarn("workflow.load.missing", path);
            return new WorkflowGraph();
        }

        using FileStream stream = File.OpenRead(path);
        JsonObject?      data   = JsonNode.Parse(stream) as JsonObject;
        if (data is null)
            return new WorkflowGraph();

        return LoadWorkflowData(data, catalog, out fallbackTypes);
    }

    public static ComfyPromptDocument LoadWorkflowDocument(JsonObject data) =>
        ComfyPromptDocument.FromJson(IsWebFormat(data) ? ConvertWebFormatToDocument(data, null) : data);

    public static ComfyPromptDocument LoadWorkflowDocument(IReadOnlyDictionary<string, object?> data)
    {
        JsonObject obj = JsonHelpers.LegacyObjectToJsonNode(data) as JsonObject ?? new JsonObject();
        return LoadWorkflowDocument(obj);
    }

    /// <summary>Hydrate a workflow from already-parsed ComfyUI payload data.</summary>
    public static WorkflowGraph LoadWorkflowData(JsonObject data, NodeCatalog catalog) =>
        LoadWorkflowData(data, catalog, out _);

    public static WorkflowGraph LoadWorkflowData(
        JsonObject data,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        WorkflowGraph wf = new();
        LoadInto(wf, data, catalog, out fallbackTypes);
        return wf;
    }

    public static WorkflowGraph LoadWorkflowData(IReadOnlyDictionary<string, object?> data, NodeCatalog catalog)
    {
        JsonObject obj = JsonHelpers.LegacyObjectToJsonNode(data) as JsonObject ?? new JsonObject();
        return LoadWorkflowData(obj, catalog);
    }

    public static WorkflowGraph LoadWorkflowData(
        IReadOnlyDictionary<string, object?> data,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        JsonObject obj = JsonHelpers.LegacyObjectToJsonNode(data) as JsonObject ?? new JsonObject();
        return LoadWorkflowData(obj, catalog, out fallbackTypes);
    }

    private static void LoadInto(
        WorkflowGraph wf,
        JsonObject data,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        if (IsWebFormat(data))
        {
            LoadWebFormatInto(wf, data, catalog, out fallbackTypes);
            return;
        }

        ComfyPromptDocument                              document  = ComfyPromptDocument.FromJson(data);
        IReadOnlyDictionary<string, (float X, float Y)>? positions = ReadVec2Map(data["_positions"] as JsonObject);
        IReadOnlyDictionary<string, (float X, float Y)>? sizes     = ReadVec2Map(data["_sizes"] as JsonObject);
        fallbackTypes = SynthesizeApiFallbackTypes(catalog, document);
        LoadPromptDocumentInto(wf, document, catalog, positions, sizes, fallbackTypes);
    }

    public static WorkflowGraph LoadPromptDocument(ComfyPromptDocument document, NodeCatalog catalog) =>
        LoadPromptDocument(document, catalog, out _);

    public static WorkflowGraph LoadPromptDocument(
        ComfyPromptDocument document,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        WorkflowGraph wf = new();
        fallbackTypes = SynthesizeApiFallbackTypes(catalog, document);
        LoadPromptDocumentInto(
            wf,
            document,
            catalog,
            positions: null,
            sizes: null,
            fallbackTypes);
        return wf;
    }

    /// <summary>Return the restart-stable JSON payload used for file and session saves.</summary>
    public static Dictionary<string, object?> SerializeWorkflowData(WorkflowGraph wf, NodeCatalog catalog) =>
        SerializeLegacy(wf, catalog);

    public static Dictionary<string, object?> SerializeWorkflowData(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes) =>
        SerializeLegacy(wf, catalog, fallbackTypes);

    /// <summary>
    /// Load the web/frontend format into a graph.
    ///
    /// This is the rich format with explicit node positions, sizes, widget
    /// values, and link arrays. We convert it to the internal API-like
    /// representation.
    /// </summary>
    private static void LoadWebFormatInto(
        WorkflowGraph wf,
        JsonObject data,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        ComfyPromptDocument document = ReadWebPromptDocument(
            data,
            catalog,
            out Dictionary<string, (float, float)> positions,
            out Dictionary<string, (float, float)> sizes,
            out JsonArray nodesList);

        // Synthesize fallback NodeDefs from web format pin info.
        fallbackTypes = SynthesizeFallbackTypes(catalog, nodesList);

        LoadPromptDocumentInto(
            wf,
            document,
            catalog,
            positions.Count > 0 ? positions : null,
            sizes.Count > 0 ? sizes : null,
            fallbackTypes);
    }

    private static ComfyPromptDocument ReadWebPromptDocument(
        JsonObject data,
        NodeCatalog catalog,
        out Dictionary<string, (float, float)> positions,
        out Dictionary<string, (float, float)> sizes,
        out JsonArray nodesList)
    {
        nodesList = data["nodes"] as JsonArray ?? [];
        JsonArray linksList = data["links"] as JsonArray ?? [];

        // Build a link lookup: link_id -> (src_node_id, src_slot_index)
        // Web format links: [link_id, src_node_id, src_slot, dst_node_id, dst_slot, type]
        Dictionary<int, (string SrcId, int SrcSlot)> linkMap = new();
        foreach (JsonNode? linkObj in linksList)
        {
            if (linkObj is JsonArray link && link.Count >= 5)
            {
                if (TryReadInt(link[0], out int lid) && TryReadInt(link[2], out int srcSlot))
                    linkMap[lid] = (ReadString(link[1]), srcSlot);
            }
        }

        Dictionary<string, ComfyPromptNode> prompt = new(StringComparer.Ordinal);
        positions = new Dictionary<string, (float, float)>();
        sizes     = new Dictionary<string, (float, float)>();

        foreach (JsonNode? nodeObj in nodesList)
        {
            if (nodeObj is not JsonObject node) continue;
            string nid = ReadString(node["id"]);
            string ct  = ReadString(node["type"]);

            Dictionary<string, ComfyValue> inputs = new(StringComparer.Ordinal);

            IReadOnlyList<ComfyValue> widgetValues = ReadComfyArray(node["widgets_values"] as JsonArray);
            JsonArray                 nodeInputs   = node["inputs"] as JsonArray ?? [];

            // Connected inputs: web format stores link_id on each input slot
            foreach (JsonNode? inpObj in nodeInputs)
            {
                if (inpObj is not JsonObject inp) continue;
                string iname = ReadString(inp["name"]);
                if (TryReadInt(inp["link"], out int linkId))
                {
                    if (linkMap.TryGetValue(linkId, out (string SrcId, int SrcSlot) hop))
                        inputs[iname] = new ComfyValue.Link(hop.SrcId, hop.SrcSlot);
                }
            }

            // Widget values: stored in order of non-connected inputs.
            if (widgetValues.Count > 0)
                ApplyWidgetValues(inputs, widgetValues, nid, ct, catalog);

            JsonObject? flags = node["flags"] is JsonObject flagsObj && flagsObj.Count > 0
                ? (JsonObject)flagsObj.DeepClone()
                : null;
            prompt[nid] = new ComfyPromptNode(ct, inputs, ReadString(node["title"], ct), flags);

            // Position: web format uses [x, y] list or {x, y} dict
            JsonNode? pos = node["pos"];
            if (TryReadVec2(pos, out float px, out float py))
                positions[nid] = (px, py);
            else if (pos is JsonObject posDict)
            {
                float x = JsonHelpers.ToFloat(posDict["x"]) ?? 0f;
                float y = JsonHelpers.ToFloat(posDict["y"]) ?? 0f;
                positions[nid] = (x, y);
            }

            // Size: web format stores as [w, h] array or {"0": w, "1": h} dict
            JsonNode? sz = node["size"];
            if (TryReadVec2(sz, out float sw, out float sh))
                sizes[nid] = (sw, sh);
            else if (sz is JsonObject szDict)
            {
                float w = JsonHelpers.ToFloat(szDict["0"]) ?? 0f;
                float h = JsonHelpers.ToFloat(szDict["1"]) ?? 0f;
                sizes[nid] = (w, h);
            }
        }

        return new ComfyPromptDocument(prompt);
    }

    private static void LoadPromptDocumentInto(
        WorkflowGraph wf,
        ComfyPromptDocument document,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, (float X, float Y)>? positions,
        IReadOnlyDictionary<string, (float W, float H)>? sizes,
        IReadOnlyDictionary<string, NodeDef> fallbacks)
    {
        Dictionary<NodeKey, GraphNode> graphNodes = new();
        Dictionary<NodeKey, IReadOnlyDictionary<string, ComfyValue>> nodeParams = new();
        List<GraphEdge> graphEdges = new();

        foreach ((string nid, ComfyPromptNode ndata) in document.Nodes)
        {
            NodeKey node = NodeKey.New(nid);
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

            NodeFlags flags = ndata.Flags is not null
                ? NodeFlags.Coerce(JsonHelpers.JsonNodeToLegacyObject(ndata.Flags))
                : new NodeFlags();

            graphNodes[node] = new GraphNode(
                node,
                NodeTypeKey.New(ndata.ClassType),
                new Vec2(pos.X, pos.Y),
                ToGraphParams(parameters),
                sz,
                ndata.Title ?? "",
                flags);
            nodeParams[node] = parameters;
        }

        foreach ((string nid, ComfyPromptNode ndata) in document.Nodes)
        {
            NodeKey dstNode = NodeKey.New(nid);
            foreach ((string key, ComfyValue val) in ndata.Inputs)
            {
                if (val is not ComfyValue.Link link) continue;

                NodeKey srcNode = NodeKey.New(link.SourceNodeId);
                PinKey  srcPin  = ResolveOutputPin(graphNodes, fallbacks, srcNode, link.OutputIndex, catalog);
                PinKey  dstPin  = PinKey.New(key);
                EdgeKey edge    = EdgeKey.New($"e_{dstNode}_{dstPin}");
                graphEdges.Add(new GraphEdge(edge, srcNode, srcPin, dstNode, dstPin));
            }
        }

        wf.LoadResolvedGraph(
            graphNodes.Values.ToList(),
            graphEdges,
            nodeParams,
            fallbacks,
            autoLayout: positions is null);
    }

    private static Dictionary<string, NodeValue> ToGraphParams(IReadOnlyDictionary<string, ComfyValue> parameters)
    {
        Dictionary<string, NodeValue> result = new(StringComparer.Ordinal);
        foreach ((string key, ComfyValue value) in parameters)
            result[key] = WorkflowGraph.ToNodeValue(value);
        return result;
    }

    private static PinKey ResolveOutputPin(
        IReadOnlyDictionary<NodeKey, GraphNode> graphNodes,
        IReadOnlyDictionary<string, NodeDef> fallbacks,
        NodeKey node,
        int index,
        NodeCatalog catalog)
    {
        if (!graphNodes.TryGetValue(node, out GraphNode? graphNode))
            return PinKey.New($"output_{index}");
        string ct = graphNode.typeId;

        ComfyNodeDef? cdef = catalog.Get(ct);
        if (cdef is not null && index < cdef.OutputName.Count)
            return PinKey.New(cdef.OutputName[index]);

        if (fallbacks.TryGetValue(ct, out NodeDef? fb))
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

    /// <summary>
    /// Map positional widget_values to named input keys.
    ///
    /// <para>
    /// In the web format, widget_values are ordered by non-connection inputs.
    /// We use the node definition to identify which inputs are widgets
    /// (not connections) and assign the values by position.
    /// </para>
    ///
    /// <para>
    /// The subtle trap: the web frontend can serialize extra widget state
    /// that does not exist in <c>/object_info</c> at all. <c>KSampler</c> is
    /// the canonical example — the saved web workflow includes the seed's
    /// <c>control_after_generate</c> mode (<c>"randomize"</c>) between
    /// <c>seed</c> and <c>steps</c>, but the server schema only exposes the
    /// actual execution inputs. Blind positional mapping therefore shifts
    /// every subsequent widget one slot to the right.
    /// </para>
    ///
    /// <para>
    /// To keep web-format loading trustworthy for screenshot smoke tests
    /// and real workflows alike, we scan forward until the serialized value
    /// plausibly matches the expected widget input type/enum, skipping
    /// hidden web-only values instead of forcing them onto the wrong named
    /// input.
    /// </para>
    /// </summary>
    private static void ApplyWidgetValues(
        Dictionary<string, ComfyValue> inputs,
        IReadOnlyList<ComfyValue> widgetValues,
        string nodeId,
        string classType,
        NodeCatalog catalog)
    {
        ComfyNodeDef? cdef = catalog.Get(classType);
        if (cdef is null)
        {
            // No definition — preserve positional data for fallback synthesis.
            for (int i = 0; i < widgetValues.Count; i++)
            {
                string key                                = $"_widget_{i}";
                if (!inputs.ContainsKey(key)) inputs[key] = widgetValues[i];
            }
            return;
        }

        int wi = 0;
        foreach (NodeInputDef inpDef in cdef.Inputs)
        {
            if (inputs.ContainsKey(inpDef.name)) continue;
            if (inpDef.IsConnection) continue;
            while (wi < widgetValues.Count && !WidgetValueMatchesInput(inpDef, widgetValues[wi]))
                wi++;
            if (wi >= widgetValues.Count) break;
            inputs[inpDef.name] = widgetValues[wi];
            wi++;
        }
    }

    /// <summary>
    /// Return true when a serialized widget value fits an input definition.
    ///
    /// Web workflow saves can contain frontend-only controls that never
    /// appear in <c>/object_info</c>. Matching by expected type/enum lets
    /// the loader skip those extras instead of corrupting every widget that
    /// follows them.
    /// </summary>
    private static bool WidgetValueMatchesInput(NodeInputDef inpDef, object? value)
    {
        if (value is ComfyValue comfyValue)
            return WidgetValueMatchesInput(inpDef, comfyValue);

        if (inpDef.combo is not null)
        {
            return value switch
            {
                string s => inpDef.combo.Contains(s),
                bool     => false,
                int i    => 0 <= i && i < inpDef.combo.Count,
                var _    => false
            };
        }
        return inpDef.type switch
        {
            "INT"     => value is int && value is not bool,
            "FLOAT"   => value is int or float or double && value is not bool,
            "BOOLEAN" => value is bool,
            "STRING"  => value is string,
            var _     => true // connection-only inputs should already have been skipped
        };
    }

    private static bool WidgetValueMatchesInput(NodeInputDef inpDef, ComfyValue value)
    {
        if (inpDef.combo is not null)
        {
            return value switch
            {
                ComfyValue.Text text                          => inpDef.combo.Contains(text.Value),
                ComfyValue.Number number when number.Integral => 0 <= number.Value && number.Value < inpDef.combo.Count,
                var _                                         => false
            };
        }

        return inpDef.type switch
        {
            "INT"     => value is ComfyValue.Number { Integral: true },
            "FLOAT"   => value is ComfyValue.Number,
            "BOOLEAN" => value is ComfyValue.Bool,
            "STRING"  => value is ComfyValue.Text,
            var _     => true // connection-only inputs should already have been skipped
        };
    }

    // ═══════════════════════════════════════════════════════════════════
    // Fallback type synthesis — offline loading without registry
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Build <see cref="NodeDef"/>s from web format pin arrays when the
    /// registry is empty.
    ///
    /// The web format includes input/output arrays with name and type on
    /// each node — enough to reconstruct pin definitions for rendering.
    /// Widget inputs (not in the inputs array) are inferred from
    /// <c>widgets_values</c>.
    ///
    /// Only synthesizes for class_types not already in the registry, so
    /// this is a no-op when the server is connected.
    /// </summary>
    private static Dictionary<string, NodeDef> SynthesizeFallbackTypes(
        NodeCatalog catalog,
        JsonArray nodesList)
    {
        Dictionary<string, NodeDef> fallbacks = new(StringComparer.Ordinal);
        HashSet<string>                 seen      = new(StringComparer.Ordinal);

        foreach (JsonNode? nodeObj in nodesList)
        {
            if (nodeObj is not JsonObject node) continue;
            string ct = ReadString(node["type"]);
            if (string.IsNullOrEmpty(ct) || !seen.Add(ct)) continue;
            if (catalog.Get(ct) is not null) continue;

            JsonArray                 nodeInputs   = node["inputs"] as JsonArray ?? [];
            JsonArray                 nodeOutputs  = node["outputs"] as JsonArray ?? [];
            IReadOnlyList<ComfyValue> widgetValues = ReadComfyArray(node["widgets_values"] as JsonArray);
            int                       widgetIndex  = 0;

            List<PinDef> inputPins = new();
            foreach (JsonNode? inpObj in nodeInputs)
            {
                if (inpObj is not JsonObject inp) continue;
                bool    isVirtual = inp["widget"] is not null;
                object? dflt      = null;
                bool    multiline = false;
                if (isVirtual)
                {
                    if (widgetIndex < widgetValues.Count)
                    {
                        dflt = JsonHelpers.JsonNodeToLegacyObject(widgetValues[widgetIndex].ToJson());
                        widgetIndex++;
                    }
                    if (dflt is string s && s.Contains('\n')) multiline = true;
                }
                inputPins.Add(new PinDef
                {
                    Name              = ReadString(inp["name"]),
                    Direction         = PinDirection.Input,
                    TypeName          = ReadString(inp["type"]),
                    Default           = dflt,
                    VirtualWidget     = isVirtual,
                    Multiline         = multiline,
                    WidgetEmbedsLabel = multiline
                });
            }

            // Widget pins inferred from unmapped widget_values
            for (int i = widgetIndex; i < widgetValues.Count; i++)
            {
                ComfyValue val = widgetValues[i];
                string wtype = val switch
                {
                    ComfyValue.Bool                     => "BOOLEAN",
                    ComfyValue.Number n when n.Integral => "INT",
                    ComfyValue.Number                   => "FLOAT",
                    ComfyValue.Text                     => "STRING",
                    var _                               => "STRING"
                };
                inputPins.Add(new PinDef
                {
                    Name          = $"_widget_{i - widgetIndex}",
                    Direction     = PinDirection.Input,
                    TypeName      = wtype,
                    Default       = JsonHelpers.JsonNodeToLegacyObject(val.ToJson()),
                    VirtualWidget = true,
                    WidgetOnly    = true
                });
            }

            List<PinDef> outputPins = new();
            int          outputIndex = 0;
            foreach (JsonNode? outObj in nodeOutputs)
            {
                if (outObj is not JsonObject outd) continue;
                outputPins.Add(new PinDef
                {
                    Name      = ReadString(outd["name"]),
                    Direction = PinDirection.Output,
                    TypeName  = ReadString(outd["type"]),
                    Metadata  = ComfyPinMetadata.CreateOutputIndex(outputIndex)
                });
                outputIndex++;
            }

            string title = ReadString(node["title"], ct);
            fallbacks[ct] = new NodeDef
            {
                TypeId      = ct,
                Label       = title,
                Inputs      = inputPins,
                Outputs     = outputPins,
                Category    = "(missing)",
                Description = "[missing-node] This node type is not available from the connected server. The workflow cannot run until the missing plugin or node pack is restored.",
                Color       = null,
                IsFallback  = true
            };
        }

        return fallbacks;
    }

    /// <summary>
    /// Build fallback <see cref="NodeDef"/>s from flat API prompt data.
    ///
    /// <para>API-format workflows do not carry the rich web <c>nodes</c>
    /// array, but for missing node types we still have:</para>
    /// <list type="bullet">
    ///   <item>named input keys in each node's <c>inputs</c> dict</item>
    ///   <item>scalar values that can be rendered as virtual widgets</item>
    ///   <item>downstream link tuples <c>[src_node_id, output_index]</c>
    ///     that let us infer how many output pins a node exposes</item>
    /// </list>
    ///
    /// <para>That is enough to telegraph the structure of unavailable
    /// custom nodes and avoid the zero-content auto-resize drift in the
    /// native editor.</para>
    /// </summary>
    internal static Dictionary<string, NodeDef> SynthesizeApiFallbackTypes(
        NodeCatalog catalog,
        ComfyPromptDocument document)
    {
        Dictionary<string, HashSet<int>> outputsByNode = new();
        foreach (ComfyPromptNode ndata in document.Nodes.Values)
        {
            foreach (ComfyValue val in ndata.Inputs.Values)
            {
                if (val is ComfyValue.Link link)
                {
                    if (!outputsByNode.TryGetValue(link.SourceNodeId, out HashSet<int>? set))
                        outputsByNode[link.SourceNodeId] = set = new HashSet<int>();
                    set.Add(link.OutputIndex);
                }
            }
        }

        Dictionary<string, (string Label, Dictionary<string, (bool IsLink, ComfyValue? Sample)> Inputs, HashSet<int> Outputs)> classes = new();
        foreach ((string nid, ComfyPromptNode ndata) in document.Nodes)
        {
            string ct = ndata.ClassType;
            if (string.IsNullOrEmpty(ct) || catalog.Get(ct) is not null) continue;

            if (!classes.TryGetValue(ct, out (string Label, Dictionary<string, (bool IsLink, ComfyValue? Sample)> Inputs, HashSet<int> Outputs) bucket))
            {
                string label = ndata.Title ?? ct;
                bucket      = (label, new Dictionary<string, (bool, ComfyValue?)>(), new HashSet<int>());
                classes[ct] = bucket;
            }
            if (outputsByNode.TryGetValue(nid, out HashSet<int>? nodeOuts))
                foreach (int idx in nodeOuts)
                    bucket.Outputs.Add(idx);

            foreach ((string key, ComfyValue val) in ndata.Inputs)
            {
                if (!bucket.Inputs.TryGetValue(key, out (bool IsLink, ComfyValue? Sample) entry))
                    entry = (false, null);
                if (val is ComfyValue.Link)
                {
                    entry.IsLink = true;
                } else if (entry.Sample is null)
                {
                    entry.Sample = val;
                }
                bucket.Inputs[key] = entry;
            }
            classes[ct] = bucket;
        }

        Dictionary<string, NodeDef> fallbacks = new(StringComparer.Ordinal);
        foreach ((string ct, (string Label, Dictionary<string, (bool IsLink, ComfyValue? Sample)> Inputs, HashSet<int> Outputs) bucket) in classes)
        {
            List<PinDef> inputPins = new();
            foreach ((string key, (bool IsLink, ComfyValue? Sample) entry) in bucket.Inputs)
            {
                if (entry.IsLink)
                {
                    inputPins.Add(new PinDef
                    {
                        Name      = key,
                        Direction = PinDirection.Input,
                        TypeName  = ""
                    });
                    continue;
                }

                ComfyValue? sample = entry.Sample;
                string typeName = sample switch
                {
                    ComfyValue.Bool                     => "BOOLEAN",
                    ComfyValue.Number n when n.Integral => "INT",
                    ComfyValue.Number                   => "FLOAT",
                    var _                               => "STRING"
                };
                object? defaultValue = sample is null ? null : JsonHelpers.JsonNodeToLegacyObject(sample.ToJson());
                bool    multiline    = defaultValue is string s && s.Contains('\n');
                inputPins.Add(new PinDef
                {
                    Name              = key,
                    Direction         = PinDirection.Input,
                    TypeName          = typeName,
                    Default           = defaultValue,
                    VirtualWidget     = true,
                    Multiline         = multiline,
                    WidgetEmbedsLabel = multiline
                });
            }

            List<PinDef> outputPins = bucket.Outputs
                .OrderBy(i => i)
                .Select(idx => new PinDef
                {
                    Name      = $"output_{idx}",
                    Direction = PinDirection.Output,
                    TypeName  = "",
                    Metadata  = ComfyPinMetadata.CreateOutputIndex(idx)
                })
                .ToList();

            fallbacks[ct] = new NodeDef
            {
                TypeId      = ct,
                Label       = bucket.Label,
                Inputs      = inputPins,
                Outputs     = outputPins,
                Category    = "(missing)",
                Description = "[missing-node] This node type is not available from the connected server. The workflow cannot run until the missing plugin or node pack is restored.",
                Color       = null,
                IsFallback  = true
            };
        }
        return fallbacks;
    }

    // ═══════════════════════════════════════════════════════════════════
    // Save
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Save a <see cref="WorkflowGraph"/> to a ComfyUI API-format JSON file.
    ///
    /// Uses the API format (compact, sufficient for execution + re-loading).
    /// Positions are stored in a sibling <c>_positions</c> key for
    /// round-tripping.
    /// </summary>
    public static void SaveWorkflow(WorkflowGraph wf, string path, NodeCatalog catalog) =>
        SaveWorkflow(wf, path, catalog, noFallbackTypes);

    public static void SaveWorkflow(
        WorkflowGraph wf,
        string path,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes)
    {
        using IDisposable span = _log.TraceSpan("workflow.save");

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        JsonObject           data   = Serialize(wf, catalog, fallbackTypes);
        using FileStream     stream = File.Create(path);
        using Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true });
        data.WriteTo(writer, OomfiPlatformJson.Default.Options);

        _log.TraceEffect("workflow.save.result", $"path={path}");
    }

    /// <summary>
    /// Extract embedded ComfyUI workflow JSON from PNG metadata.
    ///
    /// ComfyUI saves workflow JSON in text chunks under two keys:
    /// <c>workflow</c> for the rich web format and <c>prompt</c> for the
    /// API prompt format. The richer <c>workflow</c> payload wins when both
    /// are present. ImageSharp handles normal PNG metadata; raw chunk
    /// parsing below keeps the loader useful for encoder variants that leave
    /// text chunks outside ImageSharp's exposed shape.
    /// </summary>
    public static WorkflowGraph? LoadWorkflowFromPng(string path, NodeCatalog catalog) =>
        LoadWorkflowFromPng(path, catalog, out _);

    public static WorkflowGraph? LoadWorkflowFromPng(
        string path,
        NodeCatalog catalog,
        out Dictionary<string, NodeDef> fallbackTypes)
    {
        using IDisposable span = _log.TraceSpan("workflow.load_png");
        fallbackTypes = new Dictionary<string, NodeDef>(StringComparer.Ordinal);

        if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            _log.TraceWarn("workflow.load_png.invalid", $"path={path}");
            return null;
        }

        Dictionary<string, string> textChunks;
        try
        {
            textChunks = ReadPngTextViaImageSharp(path);
        } catch (Exception ex) when (ex is IOException or InvalidImageContentException or UnknownImageFormatException)
        {
            _log.TraceWarn("workflow.load_png.metadata_error", $"path={path}; source=imagesharp; {ex.GetType().Name}");
            textChunks = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        if (!textChunks.ContainsKey("workflow") && !textChunks.ContainsKey("prompt"))
        {
            try
            {
                foreach ((string key, string value) in ReadPngTextChunksRaw(path))
                    textChunks.TryAdd(key, value);
            } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                _log.TraceWarn("workflow.load_png.metadata_error", $"path={path}; source=raw_chunks; {ex.GetType().Name}");
            }
        }

        string? sourceKey = textChunks.ContainsKey("workflow")
            ? "workflow"
            : textChunks.ContainsKey("prompt")
                ? "prompt"
                : null;
        if (sourceKey is null || string.IsNullOrWhiteSpace(textChunks[sourceKey]))
        {
            _log.TraceWarn("workflow.load_png.missing_payload", $"path={path}");
            return null;
        }

        try
        {
            JsonObject? data = JsonNode.Parse(textChunks[sourceKey]) as JsonObject;
            if (data is null)
            {
                _log.TraceWarn("workflow.load_png.malformed", $"path={path}; source_key={sourceKey}; root=non-object");
                return null;
            }

            WorkflowGraph wf = LoadWorkflowData(data, catalog, out fallbackTypes);
            _log.TraceEffect("workflow.load_png.result", $"path={path}; source_key={sourceKey}; nodes={wf.NodeCount}");
            return wf;
        } catch (JsonException)
        {
            _log.TraceWarn("workflow.load_png.malformed", $"path={path}; source_key={sourceKey}");
            return null;
        }
    }

    public static WorkflowGraph? LoadFromPng(string path, NodeCatalog catalog) =>
        LoadWorkflowFromPng(path, catalog);

    /// <summary>
    /// Convert a <see cref="WorkflowGraph"/> to ComfyUI API prompt format.
    /// Convenience function for POST /prompt submission.
    /// </summary>
    public static Dictionary<string, object?> WorkflowToApiFormat(WorkflowGraph wf, NodeCatalog catalog) =>
        ToApiFormat(wf, catalog, noFallbackTypes);

    public static Dictionary<string, object?> WorkflowToApiFormat(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes) =>
        ToApiFormat(wf, catalog, fallbackTypes);

    /// <summary>
    /// Rebuild ComfyUI API prompt format at the serialization boundary.
    ///
    /// The graph stores editor-friendly pin names. ComfyUI's API wants output
    /// slot indexes for links, so the catalog lookup lives here with the
    /// Comfy serializer instead of leaking into WorkflowGraph state.
    /// </summary>
    public static ComfyPromptDocument ToPromptDocument(WorkflowGraph wf, NodeCatalog catalog) =>
        ToPromptDocument(wf, catalog, noFallbackTypes);

    public static ComfyPromptDocument ToPromptDocument(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes)
    {
        Dictionary<string, ComfyPromptNode> nodes = new(StringComparer.Ordinal);
        List<GraphEdge> edges = wf.GetEdges();
        foreach (GraphNode node in wf.GetNodes())
        {
            Dictionary<string, ComfyValue> inputs = new(StringComparer.Ordinal);
            foreach ((string key, NodeValue value) in node.@params)
                inputs[key] = WorkflowGraph.ToComfyValue(value);

            foreach (GraphEdge edge in edges)
            {
                if (edge.dstNode != node.id) continue;
                int? srcIdx = OutputPinIndex(wf, catalog, fallbackTypes, edge.srcNode, edge.srcPin);
                if (srcIdx is { } idx)
                    inputs[edge.dstPin] = new ComfyValue.Link(edge.srcNode, idx);
            }

            ComfyNodeDef? cdef = catalog.Get(node.typeId);
            if (cdef is not null)
                ComboHelpers.NormalizeInputs(inputs, cdef.Inputs);

            JsonObject? flags = null;
            if (node.flags is not null)
            {
                IReadOnlyDictionary<string, bool> flagsDict = OpsHelpers.FlagsToSparseBools(node.flags);
                if (flagsDict.Count > 0)
                {
                    flags = new JsonObject();
                    foreach ((string key, bool value) in flagsDict)
                        flags[key] = value;
                }
            }

            nodes[node.id] = new ComfyPromptNode(
                node.typeId,
                inputs,
                string.IsNullOrEmpty(node.title) ? null : node.title,
                flags);
        }
        return new ComfyPromptDocument(nodes);
    }

    public static JsonObject ToApiJson(WorkflowGraph wf, NodeCatalog catalog) =>
        ToPromptDocument(wf, catalog, noFallbackTypes).ToJson();

    public static JsonObject ToApiJson(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes) =>
        ToPromptDocument(wf, catalog, fallbackTypes).ToJson();

    public static Dictionary<string, object?> ToApiFormat(WorkflowGraph wf, NodeCatalog catalog) =>
        JsonHelpers.JsonObjectToLegacyDictionary(ToApiJson(wf, catalog, noFallbackTypes));

    public static Dictionary<string, object?> ToApiFormat(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes) =>
        JsonHelpers.JsonObjectToLegacyDictionary(ToApiJson(wf, catalog, fallbackTypes));

    /// <summary>Restart-stable JSON payload with positions and sizes.</summary>
    public static JsonObject Serialize(WorkflowGraph wf, NodeCatalog catalog) =>
        Serialize(wf, catalog, noFallbackTypes);

    public static JsonObject Serialize(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes)
    {
        JsonObject data    = ToApiJson(wf, catalog, fallbackTypes);
        JsonObject posData = new();
        JsonObject szData  = new();
        foreach (GraphNode node in wf.GetNodes())
        {
            posData[node.id] = new JsonArray(node.position.X, node.position.Y);
            if (node.size is { } sz)
                szData[node.id] = new JsonArray(sz.X, sz.Y);
        }
        data["_positions"] = posData;
        if (szData.Count > 0) data["_sizes"] = szData;
        return data;
    }

    public static Dictionary<string, object?> SerializeLegacy(WorkflowGraph wf, NodeCatalog catalog) =>
        JsonHelpers.JsonObjectToLegacyDictionary(Serialize(wf, catalog, noFallbackTypes));

    public static Dictionary<string, object?> SerializeLegacy(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes) =>
        JsonHelpers.JsonObjectToLegacyDictionary(Serialize(wf, catalog, fallbackTypes));

    public static HashSet<string> GetMissingNodeTypes(WorkflowGraph wf, NodeCatalog catalog)
    {
        HashSet<string> missing = new(StringComparer.Ordinal);
        foreach (GraphNode node in wf.GetNodes())
        {
            if (!string.IsNullOrEmpty(node.typeId) && catalog.Get(node.typeId) is null)
                missing.Add(node.typeId);
        }
        return missing;
    }

    // ═══════════════════════════════════════════════════════════════════
    // Helpers
    // ═══════════════════════════════════════════════════════════════════

    private static bool IsWebFormat(JsonObject data) =>
        data["nodes"] is JsonArray && data["links"] is JsonArray;

    private static int? OutputPinIndex(
        WorkflowGraph wf,
        NodeCatalog catalog,
        IReadOnlyDictionary<string, NodeDef> fallbackTypes,
        NodeKey nodeId,
        PinKey pinName)
    {
        GraphNode? node = wf.GetNode(nodeId);
        if (node is null) return null;
        string ct = node.typeId;
        string pin = pinName;

        ComfyNodeDef? cdef = catalog.Get(ct);
        if (cdef is not null)
        {
            for (int i = 0; i < cdef.OutputName.Count; i++)
                if (cdef.OutputName[i] == pin)
                    return i;
            for (int i = 0; i < cdef.Output.Count; i++)
                if (cdef.Output[i] == pin)
                    return i;
        }

        if (fallbackTypes.TryGetValue(ct, out NodeDef? fb))
        {
            List<PinDef> outPins = fb.Outputs.Where(p => p.Direction == PinDirection.Output).ToList();
            for (int i = 0; i < outPins.Count; i++)
            {
                if (outPins[i].Name == pin)
                    return ComfyPinMetadata.TryGetOutputIndex(outPins[i], out int pinIndex) ? pinIndex : i;
            }
        }
        if (TryParseSyntheticOutputPin(pin, out int syntheticIndex))
            return syntheticIndex;
        return null;
    }

    private static bool TryParseSyntheticOutputPin(string pin, out int index)
    {
        const string PREFIX = "output_";
        if (pin.StartsWith(PREFIX, StringComparison.Ordinal) &&
            int.TryParse(pin[PREFIX.Length..], out index))
            return true;

        index = 0;
        return false;
    }

    private static JsonObject ConvertWebFormatToDocument(JsonObject data, NodeCatalog? registry)
    {
        ComfyPromptDocument document = ReadWebPromptDocument(
            data,
            registry ?? new NodeCatalog(),
            out _,
            out _,
            out _);
        return document.ToJson();
    }

    private static IReadOnlyDictionary<string, (float X, float Y)>? ReadVec2Map(JsonObject? raw)
    {
        if (raw is null) return null;
        Dictionary<string, (float, float)> result = new(StringComparer.Ordinal);
        foreach ((string key, JsonNode? value) in raw)
        {
            if (TryReadVec2(value, out float x, out float y))
                result[key] = (x, y);
        }
        return result.Count > 0 ? result : null;
    }

    private static IReadOnlyList<ComfyValue> ReadComfyArray(JsonArray? raw)
    {
        if (raw is null) return [];
        List<ComfyValue> values = new(raw.Count);
        foreach (JsonNode? value in raw)
            values.Add(ComfyValue.FromJson(value));
        return values;
    }

    private static string ReadString(JsonNode? raw, string fallback = "")
    {
        if (raw is null) return fallback;
        if (raw is JsonValue value && value.TryGetValue<string>(out string? s)) return s;
        if (raw is JsonValue number && number.TryGetValue<int>(out int i))
            return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (raw is JsonValue longNumber && longNumber.TryGetValue<long>(out long l))
            return l.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return raw.ToJsonString();
    }

    private static bool TryReadInt(JsonNode? raw, out int value)
    {
        value = 0;
        if (raw is null) return false;
        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<int>(out value)) return true;
            if (jsonValue.TryGetValue<long>(out long l) && l >= int.MinValue && l <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            if (jsonValue.TryGetValue<string>(out string? s) &&
                int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryReadVec2(JsonNode? raw, out float x, out float y)
    {
        x = 0;
        y = 0;
        if (raw is JsonArray list && list.Count >= 2)
        {
            x = JsonHelpers.ToFloat(list[0]) ?? 0f;
            y = JsonHelpers.ToFloat(list[1]) ?? 0f;
            return true;
        }
        return false;
    }

    private static Dictionary<string, string> ReadPngTextViaImageSharp(string path)
    {
        using Image                image  = Image.Load(path);
        PngMetadata                png    = image.Metadata.GetPngMetadata();
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (PngTextData text in png.TextData)
        {
            if (!string.IsNullOrEmpty(text.Keyword))
                result[text.Keyword] = text.Value;
        }
        return result;
    }

    private static Dictionary<string, string> ReadPngTextChunksRaw(string path)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        using FileStream           stream = File.OpenRead(path);

        Span<byte> signature = stackalloc byte[8];
        if (!ReadExactly(stream, signature)) return result;
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!signature.SequenceEqual(pngSignature)) return result;

        Span<byte> header = stackalloc byte[8];
        while (ReadExactly(stream, header))
        {
            uint   length    = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            string chunkType = Encoding.ASCII.GetString(header[4..8]);
            if (length > int.MaxValue) break;

            byte[] data = new byte[length];
            if (!ReadExactly(stream, data)) break;
            stream.Position += 4; // CRC

            if (chunkType == "IEND") break;
            if (TryDecodePngTextChunk(chunkType, data, out string keyword, out string value))
                result[keyword] = value;
        }

        return result;
    }

    private static bool TryDecodePngTextChunk(
        string chunkType,
        byte[] data,
        out string keyword,
        out string value)
    {
        keyword = "";
        value   = "";
        return chunkType switch
        {
            "tEXt" => TryDecodeTextChunk(data, out keyword, out value),
            "zTXt" => TryDecodeCompressedTextChunk(data, out keyword, out value),
            "iTXt" => TryDecodeInternationalTextChunk(data, out keyword, out value),
            var _  => false
        };
    }

    private static bool TryDecodeTextChunk(byte[] data, out string keyword, out string value)
    {
        keyword = "";
        value   = "";
        int split = Array.IndexOf(data, (byte)0);
        if (split <= 0) return false;

        keyword = Encoding.Latin1.GetString(data, 0, split);
        value   = Encoding.Latin1.GetString(data, split + 1, data.Length - split - 1);
        return !string.IsNullOrEmpty(keyword);
    }

    private static bool TryDecodeCompressedTextChunk(byte[] data, out string keyword, out string value)
    {
        keyword = "";
        value   = "";
        int split = Array.IndexOf(data, (byte)0);
        if (split <= 0 || split + 2 > data.Length) return false;
        if (data[split + 1] != 0) return false; // PNG zTXt compression method: zlib/deflate.

        try
        {
            keyword = Encoding.Latin1.GetString(data, 0, split);
            value   = InflateZlibText(data.AsSpan(split + 2));
            return !string.IsNullOrEmpty(keyword);
        } catch (InvalidDataException)
        {
            keyword = "";
            value   = "";
            return false;
        }
    }

    private static bool TryDecodeInternationalTextChunk(byte[] data, out string keyword, out string value)
    {
        keyword = "";
        value   = "";
        int split = Array.IndexOf(data, (byte)0);
        if (split <= 0 || split + 3 > data.Length) return false;

        keyword = Encoding.Latin1.GetString(data, 0, split);
        bool compressed        = data[split + 1] == 1;
        byte compressionMethod = data[split + 2];
        int  cursor            = split + 3;

        int languageEnd = Array.IndexOf(data, (byte)0, cursor);
        if (languageEnd < 0) return false;
        cursor = languageEnd + 1;

        int translatedEnd = Array.IndexOf(data, (byte)0, cursor);
        if (translatedEnd < 0) return false;
        cursor = translatedEnd + 1;

        Span<byte> textBytes = data.AsSpan(cursor);
        if (compressed)
        {
            if (compressionMethod != 0) return false;
            try
            {
                value = InflateZlibText(textBytes);
            } catch (InvalidDataException)
            {
                keyword = "";
                value   = "";
                return false;
            }
        } else
        {
            value = Encoding.UTF8.GetString(textBytes);
        }
        return !string.IsNullOrEmpty(keyword);
    }

    private static string InflateZlibText(ReadOnlySpan<byte> compressed)
    {
        using MemoryStream input  = new(compressed.ToArray());
        using ZLibStream   zlib   = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        zlib.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer[total..]);
            if (read == 0) return false;
            total += read;
        }
        return true;
    }
}
