using Oomfi.Platform.Net.Http.Schema;
using Oomfi.Platform.Render;

using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Graph;

// TODO[integration]: ComfyNodeDef, NodeInputDef, DynamicComboOptionDef
// live in Oomfi.Client (ported by W6 from oomfi/client/node_input_def.py
// and comfy_node_def.py). GetCategoryColor is expected from
// Oomfi.Gui.ComfyLayout once that is ported.

/// <summary>
/// ComfyUI type conversion — ComfyNodeDef to NodeDef bridge.
///
/// Converts raw ComfyUI node definitions from <c>/object_info</c> into
/// vibekit's typed <see cref="NodeDef"/> / <see cref="PinDef"/> model.
/// This is the single entry point for translating the ComfyUI type
/// system into the editor's type system.
///
/// Direct port of Python <c>oomfi.graph.type_conversion</c>.
/// </summary>
public static class TypeConversion
{
    /// <summary>
    /// Types that have inline widget controls in the node body.
    /// Everything else is a connection-only slot (pin + label, no widget).
    /// </summary>
    public static readonly ImmutableHashSet<string> WidgetTypes =
        ImmutableHashSet.Create(StringComparer.Ordinal,
            "STRING", "INT", "FLOAT", "BOOLEAN", "COMBO");

    /// <summary>
    /// Whether an input renders an inline widget (vs connection-only slot).
    ///
    /// Mirrors litegraph's natural separation: connection slots stack at the
    /// top of the node; widgets render in the body below. The render
    /// delegate returns false for anything not in <see cref="WidgetTypes"/>,
    /// but image_upload combos (LoadImage's 'image' picker) also get a widget.
    /// </summary>
    public static bool HasWidgetDrawer(string inpType, PinDef pin)
    {
        if (pin.Options is not null) return true;
        return WidgetTypes.Contains(inpType);
    }

    /// <summary>
    /// Safe numeric coercion for constraint min/max values.
    ///
    /// Inputs come from JSON-decoded ComfyUI node defs, so <paramref name="v"/>
    /// is genuinely open-shape at this seam; the try/catch narrowing is
    /// load-bearing.
    /// </summary>
    public static float? FloatOrNull(ComfyValue? v)
    {
        if (v is null or ComfyValue.Null) return null;
        try
        {
            return v switch
            {
                ComfyValue.Number n => (float)n.Value,
                ComfyValue.Text s   => float.Parse(s.Value, System.Globalization.CultureInfo.InvariantCulture),
                ComfyValue.Bool b   => b.Value ? 1.0f : 0.0f,
                var _               => null
            };
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Convert a raw input def into a GUI-editable <see cref="PinDef"/>.
    ///
    /// Promoted PinDef fields are extracted from <c>inp.constraints</c> directly.
    /// Only domain-specific keys (dynamic_combo_options, step, round, required)
    /// remain in the residual metadata dict.
    /// </summary>
    public static PinDef MakePinFromInputDef(NodeInputDef inp)
    {
        IReadOnlyDictionary<string, ComfyValue> c         = inp.constraints ?? new Dictionary<string, ComfyValue>();
        bool                                     multiline = c.TryGetValue("multiline", out ComfyValue? ml) && ml is ComfyValue.Bool { Value: true };

        // Options: static combo list, or dynamic combo branch keys
        List<string>?                         options        = null;
        ImmutableArray<DynamicComboOptionDef> dynamicOptions = inp.DynamicComboOptions;
        if (inp.combo is not null)
            options = [..inp.combo];
        else if (!dynamicOptions.IsDefaultOrEmpty)
            options = dynamicOptions.Select(o => o.Key).ToList();

        // Residual metadata — only non-promoted domain-specific keys
        Dictionary<string, object?> residual = new() { ["required"] = inp.required };
        if (!dynamicOptions.IsDefaultOrEmpty)
            residual["dynamic_combo_options"] = DynamicComboMetadata(dynamicOptions);
        foreach (string k in new[] { "step", "round" })
            if (c.TryGetValue(k, out ComfyValue? kv))
                residual[k] = kv;

        return new PinDef
        {
            Name              = inp.name,
            Direction         = PinDirection.Input,
            TypeName          = inp.type,
            Default           = NodeInputDefs.GetResolvedInputDefault(inp),
            Tooltip           = c.TryGetValue("tooltip", out ComfyValue? tt) && tt is ComfyValue.Text tooltip ? tooltip.Value : "",
            Multiline         = multiline,
            WidgetEmbedsLabel = multiline,
            Options           = options,
            MinValue          = FloatOrNull(c.TryGetValue("min", out ComfyValue? mn) ? mn : null),
            MaxValue          = FloatOrNull(c.TryGetValue("max", out ComfyValue? mx) ? mx : null),
            DisplayMode       = c.TryGetValue("display", out ComfyValue? dm) && dm is ComfyValue.Text display ? display.Value : "",
            WidgetKind        = c.TryGetValue("widget", out ComfyValue? wk) && wk is ComfyValue.Text widget ? widget.Value : "",
            Metadata          = residual.Count > 0 ? residual : null
        };
    }

    /// <summary>Convert dynamic-combo branches into GUI-facing option metadata.</summary>
    public static ImmutableArray<DynamicComboOption> DynamicComboMetadata(
        IReadOnlyList<DynamicComboOptionDef> options)
    {
        ImmutableArray<DynamicComboOption>.Builder result = ImmutableArray.CreateBuilder<DynamicComboOption>(options.Count);
        foreach (DynamicComboOptionDef option in options)
            result.Add(new DynamicComboOption(option.Key, [..option.Inputs.Select(MakePinFromInputDef)]));
        return result.ToImmutable();
    }

    /// <summary>
    /// Convert a raw <see cref="ComfyNodeDef"/> into the editor's <see cref="NodeDef"/>.
    ///
    /// Inputs become <c>PinDef(INPUT)</c>, outputs become <c>PinDef(OUTPUT)</c>.
    /// Widget constraints (min/max/options/display) are promoted to typed
    /// <see cref="PinDef"/> fields; only domain-specific keys (step, round,
    /// required, dynamic_combo_options) remain in residual <c>PinDef.Metadata</c>.
    ///
    /// Pin ordering mirrors litegraph: connection-only inputs (IMAGE, MODEL, ...)
    /// appear first, then widget inputs. Within each group the server's
    /// input_order (required -> optional) is preserved.
    /// </summary>
    public static NodeDef ConvertComfyToNodeDef(ComfyNodeDef cdef)
    {
        List<PinDef> connPins   = [];
        List<PinDef> widgetPins = [];
        foreach (NodeInputDef inp in cdef.Inputs)
        {
            PinDef pin = MakePinFromInputDef(inp);
            if (HasWidgetDrawer(inp.type, pin))
                widgetPins.Add(pin);
            else
                connPins.Add(pin);
        }

        List<PinDef> inputs = new(connPins.Count + widgetPins.Count);
        inputs.AddRange(connPins);
        inputs.AddRange(widgetPins);

        List<PinDef> outputs = [];
        for (int i = 0; i < cdef.Output.Count; i++)
        {
            string outType = cdef.Output[i];
            string oname   = i < cdef.OutputName.Count ? cdef.OutputName[i] : outType;
            bool isList  = i < cdef.OutputIsList.Count && cdef.OutputIsList[i];
            outputs.Add(new PinDef
            {
                Name      = oname,
                Direction = PinDirection.Output,
                TypeName  = outType,
                IsList    = isList,
                Metadata  = ComfyPinMetadata.CreateOutputIndex(i)
            });
        }

        return new NodeDef
        {
            TypeId       = cdef.Name,
            Label        = !string.IsNullOrEmpty(cdef.DisplayName) ? cdef.DisplayName : cdef.Name,
            Inputs       = inputs,
            Outputs      = outputs,
            Category     = cdef.Category,
            Description  = cdef.Description,
            IsOutputNode = cdef.OutputNode,
            // TODO[integration]: ComfyLayout.GetCategoryColor lives in Oomfi.Gui.
            Color = null
        };
    }
}
