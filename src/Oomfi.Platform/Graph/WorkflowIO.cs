using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using SixLabors.ImageSharp;
using Vibekit.Core.Util;

namespace Oomfi.Platform;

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
public static class WorkflowIo
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.workflow_io");

    /// <summary>
    /// Load a workflow from a ComfyUI JSON file.
    ///
    /// Auto-detects the format: if the top-level dict has <c>nodes</c> and
    /// <c>links</c> keys, it's the web format. Otherwise it's the API format.
    /// </summary>
    public static WorkflowGraph LoadWorkflow(string path, NodeRegistry registry)
    {
        using var span = _trace.TraceSpan("workflow.load");

        if (!File.Exists(path))
        {
            _trace.TraceWarn("workflow.load.missing", path);
            return new WorkflowGraph(registry);
        }

        using var stream = File.OpenRead(path);
        var       data   = JsonNode.Parse(stream) as JsonObject;
        if (data is null)
            return new WorkflowGraph(registry);

        return LoadWorkflowData(data, registry);
    }

    public static ComfyPromptDocument LoadWorkflowDocument(JsonObject data) =>
        ComfyPromptDocument.FromJson(IsWebFormat(data) ? ConvertWebFormatToDocument(data, null) : data);

    public static ComfyPromptDocument LoadWorkflowDocument(IReadOnlyDictionary<string, object?> data)
    {
        var obj = JsonHelpers.LegacyObjectToJsonNode(data) as JsonObject ?? new JsonObject();
        return LoadWorkflowDocument(obj);
    }

    /// <summary>Hydrate a workflow from already-parsed ComfyUI payload data.</summary>
    public static WorkflowGraph LoadWorkflowData(
        JsonObject data,
        NodeRegistry registry)
    {
        var wf = new WorkflowGraph(registry);
        var (document, positions, sizes, fallbacks) = PrepareLoad(data, registry);
        wf.LoadApiFormat(document, positions, sizes, fallbacks);
        return wf;
    }

    public static WorkflowGraph LoadWorkflowData(
        IReadOnlyDictionary<string, object?> data,
        NodeRegistry registry)
    {
        var obj = JsonHelpers.LegacyObjectToJsonNode(data) as JsonObject ?? new JsonObject();
        return LoadWorkflowData(obj, registry);
    }

    /// <summary>
    /// Format dispatch + fallback synthesis without constructing a graph.
    ///
    /// Returns <c>(prompt, positions, sizes, fallback_types)</c> ready for
    /// <see cref="WorkflowGraph.LoadApiFormat"/>. Used by
    /// <see cref="WorkflowGraph.Load"/> to keep the one-shot factory free
    /// of format-awareness.
    /// </summary>
    public static (
        ComfyPromptDocument Document,
        IReadOnlyDictionary<string, (float X, float Y)>? Positions,
        IReadOnlyDictionary<string, (float W, float H)>? Sizes,
        IReadOnlyDictionary<string, NodeTypeDef> Fallbacks
        ) PrepareLoad(JsonObject data, NodeRegistry registry)
    {
        if (IsWebFormat(data))
            return LoadWebFormat(data, registry);

        var document  = ComfyPromptDocument.FromJson(data);
        var positions = ReadVec2Map(data["_positions"] as JsonObject);
        var sizes     = ReadVec2Map(data["_sizes"] as JsonObject);
        var fallbacks = SynthesizeApiFallbackTypes(registry, document);
        return (document, positions, sizes, fallbacks);
    }

    /// <summary>Return the restart-stable JSON payload used for file and session saves.</summary>
    public static Dictionary<string, object?> SerializeWorkflowData(WorkflowGraph wf) =>
        wf.SerializeLegacy();

    /// <summary>
    /// Load the web/frontend format into a <see cref="WorkflowGraph"/>.
    ///
    /// This is the rich format with explicit node positions, sizes, widget
    /// values, and link arrays. We convert it to the internal API-like
    /// representation.
    /// </summary>
    private static (
        ComfyPromptDocument Document,
        IReadOnlyDictionary<string, (float X, float Y)>? Positions,
        IReadOnlyDictionary<string, (float W, float H)>? Sizes,
        IReadOnlyDictionary<string, NodeTypeDef> Fallbacks
        ) LoadWebFormat(JsonObject data, NodeRegistry registry)
    {
        var nodesList = data["nodes"] as JsonArray ?? [];
        var linksList = data["links"] as JsonArray ?? [];

        // Build a link lookup: link_id -> (src_node_id, src_slot_index)
        // Web format links: [link_id, src_node_id, src_slot, dst_node_id, dst_slot, type]
        var linkMap = new Dictionary<int, (string SrcId, int SrcSlot)>();
        foreach (var linkObj in linksList)
        {
            if (linkObj is JsonArray link && link.Count >= 5)
            {
                if (TryReadInt(link[0], out var lid) && TryReadInt(link[2], out var srcSlot))
                    linkMap[lid] = (ReadString(link[1]), srcSlot);
            }
        }

        var prompt    = new Dictionary<string, ComfyPromptNode>(StringComparer.Ordinal);
        var positions = new Dictionary<string, (float, float)>();
        var sizes     = new Dictionary<string, (float, float)>();

        foreach (var nodeObj in nodesList)
        {
            if (nodeObj is not JsonObject node) continue;
            var nid = ReadString(node["id"]);
            var ct  = ReadString(node["type"]);

            var inputs = new Dictionary<string, ComfyValue>(StringComparer.Ordinal);

            var widgetValues = ReadComfyArray(node["widgets_values"] as JsonArray);
            var nodeInputs   = node["inputs"] as JsonArray ?? [];

            // Connected inputs: web format stores link_id on each input slot
            foreach (var inpObj in nodeInputs)
            {
                if (inpObj is not JsonObject inp) continue;
                var iname = ReadString(inp["name"]);
                if (TryReadInt(inp["link"], out var linkId))
                {
                    if (linkMap.TryGetValue(linkId, out var hop))
                        inputs[iname] = new ComfyValue.Link(hop.SrcId, hop.SrcSlot);
                }
            }

            // Widget values: stored in order of non-connected inputs.
            if (widgetValues.Count > 0)
                ApplyWidgetValues(inputs, widgetValues, nid, ct, registry);

            var flags = node["flags"] is JsonObject flagsObj && flagsObj.Count > 0
                ? (JsonObject)flagsObj.DeepClone()
                : null;
            prompt[nid] = new ComfyPromptNode(ct, inputs, ReadString(node["title"], ct), flags);

            // Position: web format uses [x, y] list or {x, y} dict
            var pos = node["pos"];
            if (TryReadVec2(pos, out var px, out var py))
                positions[nid] = (px, py);
            else if (pos is JsonObject posDict)
            {
                var x = JsonHelpers.ToFloat(posDict["x"]) ?? 0f;
                var y = JsonHelpers.ToFloat(posDict["y"]) ?? 0f;
                positions[nid] = (x, y);
            }

            // Size: web format stores as [w, h] array or {"0": w, "1": h} dict
            var sz = node["size"];
            if (TryReadVec2(sz, out var sw, out var sh))
                sizes[nid] = (sw, sh);
            else if (sz is JsonObject szDict)
            {
                var w = JsonHelpers.ToFloat(szDict["0"]) ?? 0f;
                var h = JsonHelpers.ToFloat(szDict["1"]) ?? 0f;
                sizes[nid] = (w, h);
            }
        }

        // Synthesize fallback NodeTypeDefs from web format pin info.
        var fallbacks = SynthesizeFallbackTypes(registry, nodesList);

        return (
            new ComfyPromptDocument(prompt),
            positions.Count > 0 ? positions : null,
            sizes.Count > 0 ? sizes : null,
            fallbacks);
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
        NodeRegistry registry)
    {
        var cdef = registry.Get(classType);
        if (cdef is null)
        {
            // No definition — preserve positional data for fallback synthesis.
            for (var i = 0; i < widgetValues.Count; i++)
            {
                var key                                   = $"_widget_{i}";
                if (!inputs.ContainsKey(key)) inputs[key] = widgetValues[i];
            }
            return;
        }

        var wi = 0;
        foreach (var inpDef in cdef.Inputs)
        {
            if (inputs.ContainsKey(inpDef.Name)) continue;
            if (inpDef.IsConnection) continue;
            while (wi < widgetValues.Count && !WidgetValueMatchesInput(inpDef, widgetValues[wi]))
                wi++;
            if (wi >= widgetValues.Count) break;
            inputs[inpDef.Name] = widgetValues[wi];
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

        if (inpDef.Combo is not null)
        {
            return value switch
            {
                string s => inpDef.Combo.Contains(s),
                bool     => false,
                int i    => 0 <= i && i < inpDef.Combo.Count,
                _        => false,
            };
        }
        return inpDef.Type switch
        {
            "INT"     => value is int && value is not bool,
            "FLOAT"   => (value is int or float or double) && value is not bool,
            "BOOLEAN" => value is bool,
            "STRING"  => value is string,
            _         => true, // connection-only inputs should already have been skipped
        };
    }

    private static bool WidgetValueMatchesInput(NodeInputDef inpDef, ComfyValue value)
    {
        if (inpDef.Combo is not null)
        {
            return value switch
            {
                ComfyValue.Text text                          => inpDef.Combo.Contains(text.Value),
                ComfyValue.Number number when number.Integral => 0 <= number.Value && number.Value < inpDef.Combo.Count,
                _                                             => false,
            };
        }

        return inpDef.Type switch
        {
            "INT"     => value is ComfyValue.Number { Integral: true },
            "FLOAT"   => value is ComfyValue.Number,
            "BOOLEAN" => value is ComfyValue.Bool,
            "STRING"  => value is ComfyValue.Text,
            _         => true, // connection-only inputs should already have been skipped
        };
    }

    // ═══════════════════════════════════════════════════════════════════
    // Fallback type synthesis — offline loading without registry
    // ═══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Build <see cref="NodeTypeDef"/>s from web format pin arrays when the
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
    private static Dictionary<string, NodeTypeDef> SynthesizeFallbackTypes(
        NodeRegistry registry,
        JsonArray nodesList)
    {
        var fallbacks = new Dictionary<string, NodeTypeDef>(StringComparer.Ordinal);
        var seen      = new HashSet<string>(StringComparer.Ordinal);

        foreach (var nodeObj in nodesList)
        {
            if (nodeObj is not JsonObject node) continue;
            var ct = ReadString(node["type"]);
            if (string.IsNullOrEmpty(ct) || !seen.Add(ct)) continue;
            if (registry.Get(ct) is not null) continue;

            var nodeInputs   = node["inputs"] as JsonArray ?? [];
            var nodeOutputs  = node["outputs"] as JsonArray ?? [];
            var widgetValues = ReadComfyArray(node["widgets_values"] as JsonArray);
            var widgetIndex  = 0;

            var inputPins = new List<PinDef>();
            foreach (var inpObj in nodeInputs)
            {
                if (inpObj is not JsonObject inp) continue;
                var     isVirtual = inp["widget"] is not null;
                object? dflt      = null;
                var     multiline = false;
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
                    WidgetEmbedsLabel = multiline,
                });
            }

            // Widget pins inferred from unmapped widget_values
            for (var i = widgetIndex; i < widgetValues.Count; i++)
            {
                var val = widgetValues[i];
                var wtype = val switch
                {
                    ComfyValue.Bool                     => "BOOLEAN",
                    ComfyValue.Number n when n.Integral => "INT",
                    ComfyValue.Number                   => "FLOAT",
                    ComfyValue.Text                     => "STRING",
                    _                                   => "STRING",
                };
                inputPins.Add(new PinDef
                {
                    Name          = $"_widget_{i - widgetIndex}",
                    Direction     = PinDirection.Input,
                    TypeName      = wtype,
                    Default       = JsonHelpers.JsonNodeToLegacyObject(val.ToJson()),
                    VirtualWidget = true,
                    WidgetOnly    = true,
                });
            }

            var outputPins = new List<PinDef>();
            foreach (var outObj in nodeOutputs)
            {
                if (outObj is not JsonObject outd) continue;
                outputPins.Add(new PinDef
                {
                    Name      = ReadString(outd["name"]),
                    Direction = PinDirection.Output,
                    TypeName  = ReadString(outd["type"]),
                });
            }

            var title = ReadString(node["title"], ct);
            fallbacks[ct] = new NodeTypeDef
            {
                TypeId      = ct,
                Label       = title,
                Inputs      = inputPins,
                Outputs     = outputPins,
                Category    = "(missing)",
                Description = "[missing-node] This node type is not available from the connected server. The workflow cannot run until the missing plugin or node pack is restored.",
                Color       = null,
            };
        }

        return fallbacks;
    }

    /// <summary>
    /// Build fallback <see cref="NodeTypeDef"/>s from flat API prompt data.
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
    internal static Dictionary<string, NodeTypeDef> SynthesizeApiFallbackTypes(
        NodeRegistry registry,
        ComfyPromptDocument document)
    {
        var outputsByNode = new Dictionary<string, HashSet<int>>();
        foreach (var ndata in document.Nodes.Values)
        {
            foreach (var val in ndata.Inputs.Values)
            {
                if (val is ComfyValue.Link link)
                {
                    if (!outputsByNode.TryGetValue(link.SourceNodeId, out var set))
                        outputsByNode[link.SourceNodeId] = set = new HashSet<int>();
                    set.Add(link.OutputIndex);
                }
            }
        }

        var classes = new Dictionary<string, (string Label, Dictionary<string, (bool IsLink, ComfyValue? Sample)> Inputs, HashSet<int> Outputs)>();
        foreach (var (nid, ndata) in document.Nodes)
        {
            var ct = ndata.ClassType;
            if (string.IsNullOrEmpty(ct) || registry.Get(ct) is not null) continue;

            if (!classes.TryGetValue(ct, out var bucket))
            {
                var label = ndata.Title ?? ct;
                bucket      = (label, new Dictionary<string, (bool, ComfyValue?)>(), new HashSet<int>());
                classes[ct] = bucket;
            }
            if (outputsByNode.TryGetValue(nid, out var nodeOuts))
                foreach (var idx in nodeOuts)
                    bucket.Outputs.Add(idx);

            foreach (var (key, val) in ndata.Inputs)
            {
                if (!bucket.Inputs.TryGetValue(key, out var entry))
                    entry = (false, null);
                if (val is ComfyValue.Link)
                {
                    entry.IsLink = true;
                }
                else if (entry.Sample is null)
                {
                    entry.Sample = val;
                }
                bucket.Inputs[key] = entry;
            }
            classes[ct] = bucket;
        }

        var fallbacks = new Dictionary<string, NodeTypeDef>(StringComparer.Ordinal);
        foreach (var (ct, bucket) in classes)
        {
            var inputPins = new List<PinDef>();
            foreach (var (key, entry) in bucket.Inputs)
            {
                if (entry.IsLink)
                {
                    inputPins.Add(new PinDef
                    {
                        Name      = key,
                        Direction = PinDirection.Input,
                        TypeName  = "",
                    });
                    continue;
                }

                var sample = entry.Sample;
                var typeName = sample switch
                {
                    ComfyValue.Bool                     => "BOOLEAN",
                    ComfyValue.Number n when n.Integral => "INT",
                    ComfyValue.Number                   => "FLOAT",
                    _                                   => "STRING",
                };
                var defaultValue = sample is null ? null : JsonHelpers.JsonNodeToLegacyObject(sample.ToJson());
                var multiline    = defaultValue is string s && s.Contains('\n');
                inputPins.Add(new PinDef
                {
                    Name              = key,
                    Direction         = PinDirection.Input,
                    TypeName          = typeName,
                    Default           = defaultValue,
                    VirtualWidget     = true,
                    Multiline         = multiline,
                    WidgetEmbedsLabel = multiline,
                });
            }

            var outputPins = bucket.Outputs
                .OrderBy(i => i)
                .Select(idx => new PinDef
                {
                    Name      = $"output_{idx}",
                    Direction = PinDirection.Output,
                    TypeName  = "",
                })
                .ToList();

            fallbacks[ct] = new NodeTypeDef
            {
                TypeId      = ct,
                Label       = bucket.Label,
                Inputs      = inputPins,
                Outputs     = outputPins,
                Category    = "(missing)",
                Description = "[missing-node] This node type is not available from the connected server. The workflow cannot run until the missing plugin or node pack is restored.",
                Color       = null,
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
    public static void SaveWorkflow(WorkflowGraph wf, string path)
    {
        using var span = _trace.TraceSpan("workflow.save");

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var       data   = wf.Serialize();
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        data.WriteTo(writer, OomfiPlatformJson.Default.Options);

        _trace.TraceEffect("workflow.save.result", $"path={path}");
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
    public static WorkflowGraph? LoadWorkflowFromPng(string path, NodeRegistry registry)
    {
        using var span = _trace.TraceSpan("workflow.load_png");

        if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            _trace.TraceWarn("workflow.load_png.invalid", $"path={path}");
            return null;
        }

        Dictionary<string, string> textChunks;
        try
        {
            textChunks = ReadPngTextViaImageSharp(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidImageContentException or UnknownImageFormatException)
        {
            _trace.TraceWarn("workflow.load_png.metadata_error", $"path={path}; source=imagesharp; {ex.GetType().Name}");
            textChunks = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        if (!textChunks.ContainsKey("workflow") && !textChunks.ContainsKey("prompt"))
        {
            try
            {
                foreach (var (key, value) in ReadPngTextChunksRaw(path))
                    textChunks.TryAdd(key, value);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
            {
                _trace.TraceWarn("workflow.load_png.metadata_error", $"path={path}; source=raw_chunks; {ex.GetType().Name}");
            }
        }

        var sourceKey = textChunks.ContainsKey("workflow")
            ? "workflow"
            : (textChunks.ContainsKey("prompt") ? "prompt" : null);
        if (sourceKey is null || string.IsNullOrWhiteSpace(textChunks[sourceKey]))
        {
            _trace.TraceWarn("workflow.load_png.missing_payload", $"path={path}");
            return null;
        }

        try
        {
            var data = JsonNode.Parse(textChunks[sourceKey]) as JsonObject;
            if (data is null)
            {
                _trace.TraceWarn("workflow.load_png.malformed", $"path={path}; source_key={sourceKey}; root=non-object");
                return null;
            }

            var wf = LoadWorkflowData(data, registry);
            _trace.TraceEffect("workflow.load_png.result", $"path={path}; source_key={sourceKey}; nodes={wf.NodeCount}");
            return wf;
        }
        catch (JsonException)
        {
            _trace.TraceWarn("workflow.load_png.malformed", $"path={path}; source_key={sourceKey}");
            return null;
        }
    }

    public static WorkflowGraph? LoadFromPng(string path, NodeRegistry registry) =>
        LoadWorkflowFromPng(path, registry);

    /// <summary>
    /// Convert a <see cref="WorkflowGraph"/> to ComfyUI API prompt format.
    /// Convenience function for POST /prompt submission.
    /// </summary>
    public static Dictionary<string, object?> WorkflowToApiFormat(WorkflowGraph wf) =>
        wf.ToApiFormat();

    // ═══════════════════════════════════════════════════════════════════
    // Helpers
    // ═══════════════════════════════════════════════════════════════════

    private static bool IsWebFormat(JsonObject data) =>
        data["nodes"] is JsonArray && data["links"] is JsonArray;

    private static JsonObject ConvertWebFormatToDocument(JsonObject data, NodeRegistry? registry)
    {
        var prepared = LoadWebFormat(data, registry ?? new NodeRegistry());
        return prepared.Document.ToJson();
    }

    private static IReadOnlyDictionary<string, (float X, float Y)>? ReadVec2Map(JsonObject? raw)
    {
        if (raw is null) return null;
        var result = new Dictionary<string, (float, float)>(StringComparer.Ordinal);
        foreach (var (key, value) in raw)
        {
            if (TryReadVec2(value, out var x, out var y))
                result[key] = (x, y);
        }
        return result.Count > 0 ? result : null;
    }

    private static IReadOnlyList<ComfyValue> ReadComfyArray(JsonArray? raw)
    {
        if (raw is null) return [];
        var values = new List<ComfyValue>(raw.Count);
        foreach (var value in raw)
            values.Add(ComfyValue.FromJson(value));
        return values;
    }

    private static string ReadString(JsonNode? raw, string fallback = "")
    {
        if (raw is null) return fallback;
        if (raw is JsonValue value && value.TryGetValue<string>(out var s)) return s;
        if (raw is JsonValue number && number.TryGetValue<int>(out var i))
            return i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (raw is JsonValue longNumber && longNumber.TryGetValue<long>(out var l))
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
            if (jsonValue.TryGetValue<long>(out var l) && l >= int.MinValue && l <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            if (jsonValue.TryGetValue<string>(out var s) &&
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
        using var image  = Image.Load(path);
        var       png    = image.Metadata.GetPngMetadata();
        var       result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in png.TextData)
        {
            if (!string.IsNullOrEmpty(text.Keyword))
                result[text.Keyword] = text.Value;
        }
        return result;
    }

    private static Dictionary<string, string> ReadPngTextChunksRaw(string path)
    {
        var       result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);

        Span<byte> signature = stackalloc byte[8];
        if (!ReadExactly(stream, signature)) return result;
        ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!signature.SequenceEqual(pngSignature)) return result;

        Span<byte> header = stackalloc byte[8];
        while (ReadExactly(stream, header))
        {
            var length    = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            var chunkType = Encoding.ASCII.GetString(header[4..8]);
            if (length > int.MaxValue) break;

            var data = new byte[length];
            if (!ReadExactly(stream, data)) break;
            stream.Position += 4; // CRC

            if (chunkType == "IEND") break;
            if (TryDecodePngTextChunk(chunkType, data, out var keyword, out var value))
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
            _      => false,
        };
    }

    private static bool TryDecodeTextChunk(byte[] data, out string keyword, out string value)
    {
        keyword = "";
        value   = "";
        var split = Array.IndexOf(data, (byte)0);
        if (split <= 0) return false;

        keyword = Encoding.Latin1.GetString(data, 0, split);
        value   = Encoding.Latin1.GetString(data, split + 1, data.Length - split - 1);
        return !string.IsNullOrEmpty(keyword);
    }

    private static bool TryDecodeCompressedTextChunk(byte[] data, out string keyword, out string value)
    {
        keyword = "";
        value   = "";
        var split = Array.IndexOf(data, (byte)0);
        if (split <= 0 || split + 2 > data.Length) return false;
        if (data[split + 1] != 0) return false; // PNG zTXt compression method: zlib/deflate.

        try
        {
            keyword = Encoding.Latin1.GetString(data, 0, split);
            value   = InflateZlibText(data.AsSpan(split + 2));
            return !string.IsNullOrEmpty(keyword);
        }
        catch (InvalidDataException)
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
        var split = Array.IndexOf(data, (byte)0);
        if (split <= 0 || split + 3 > data.Length) return false;

        keyword = Encoding.Latin1.GetString(data, 0, split);
        var compressed        = data[split + 1] == 1;
        var compressionMethod = data[split + 2];
        var cursor            = split + 3;

        var languageEnd = Array.IndexOf(data, (byte)0, cursor);
        if (languageEnd < 0) return false;
        cursor = languageEnd + 1;

        var translatedEnd = Array.IndexOf(data, (byte)0, cursor);
        if (translatedEnd < 0) return false;
        cursor = translatedEnd + 1;

        var textBytes = data.AsSpan(cursor);
        if (compressed)
        {
            if (compressionMethod != 0) return false;
            try
            {
                value = InflateZlibText(textBytes);
            }
            catch (InvalidDataException)
            {
                keyword = "";
                value   = "";
                return false;
            }
        }
        else
        {
            value = Encoding.UTF8.GetString(textBytes);
        }
        return !string.IsNullOrEmpty(keyword);
    }

    private static string InflateZlibText(ReadOnlySpan<byte> compressed)
    {
        using var input  = new MemoryStream(compressed.ToArray());
        using var zlib   = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static bool ReadExactly(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0) return false;
            total += read;
        }
        return true;
    }
}
