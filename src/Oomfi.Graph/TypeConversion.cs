namespace Oomfi.Graph;

// TODO[integration]: ComfyNodeDef, NodeInputDef, DynamicComboOptionDef
// live in Oomfi.Client (ported by W6 from oomfi/client/node_input_def.py
// and comfy_node_def.py). GetCategoryColor is expected from
// Oomfi.Gui.ComfyLayout once that is ported.
using Oomfi.Client;

/// <summary>
/// ComfyUI type conversion — ComfyNodeDef to NodeTypeDef bridge.
///
/// Converts raw ComfyUI node definitions from <c>/object_info</c> into
/// vibekit's typed <see cref="NodeTypeDef"/> / <see cref="PinDef"/> model.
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
    public static float? FloatOrNull(object? v)
    {
        if (v is null) return null;
        try
        {
            return v switch
            {
                float f    => f,
                double d   => (float)d,
                int i      => i,
                long l     => l,
                string s   => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture),
                JsonElement je => je.ValueKind switch
                {
                    JsonValueKind.Number => (float)je.GetDouble(),
                    JsonValueKind.String => float.Parse(je.GetString()!, System.Globalization.CultureInfo.InvariantCulture),
                    _ => (float?)null,
                },
                _ => (float?)Convert.ToSingle(v),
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
    /// Promoted PinDef fields are extracted from <c>inp.Constraints</c> directly.
    /// Only domain-specific keys (dynamic_combo_options, step, round, required)
    /// remain in the residual metadata dict.
    /// </summary>
    public static PinDef MakePinFromInputDef(NodeInputDef inp)
    {
        var c = inp.Constraints ?? new Dictionary<string, object?>();
        var multiline = c.TryGetValue("multiline", out var ml) && ml is true;

        // Options: static combo list, or dynamic combo branch keys
        List<string>? options = null;
        var dynamicOptions = inp.DynamicComboOptions;
        if (inp.Combo is not null)
            options = new List<string>(inp.Combo);
        else if (dynamicOptions is not null && dynamicOptions.Count > 0)
            options = dynamicOptions.Select(o => o.Key).ToList();

        // Residual metadata — only non-promoted domain-specific keys
        var residual = new Dictionary<string, object?> { ["required"] = inp.Required };
        if (dynamicOptions is not null && dynamicOptions.Count > 0)
            residual["dynamic_combo_options"] = DynamicComboMetadata(dynamicOptions);
        foreach (var k in new[] { "step", "round" })
            if (c.TryGetValue(k, out var kv))
                residual[k] = kv;

        return new PinDef
        {
            Name             = inp.Name,
            Direction        = PinDirection.Input,
            TypeName         = inp.Type,
            Default          = NodeInputDefs.GetResolvedInputDefault(inp),
            Tooltip          = c.TryGetValue("tooltip", out var tt) ? (tt?.ToString() ?? "") : "",
            Multiline        = multiline,
            WidgetEmbedsLabel = multiline,
            Options          = options,
            MinValue         = FloatOrNull(c.TryGetValue("min", out var mn) ? mn : null),
            MaxValue         = FloatOrNull(c.TryGetValue("max", out var mx) ? mx : null),
            DisplayMode      = c.TryGetValue("display", out var dm) ? (dm?.ToString() ?? "") : "",
            WidgetKind       = c.TryGetValue("widget", out var wk) ? (wk?.ToString() ?? "") : "",
            Metadata         = residual.Count > 0 ? residual : null,
        };
    }

    /// <summary>Convert dynamic-combo branches into GUI-facing option metadata.</summary>
    public static ImmutableArray<Dictionary<string, object?>> DynamicComboMetadata(
        IReadOnlyList<DynamicComboOptionDef> options)
    {
        var result = ImmutableArray.CreateBuilder<Dictionary<string, object?>>(options.Count);
        foreach (var option in options)
        {
            result.Add(new Dictionary<string, object?>
            {
                ["key"]    = option.Key,
                ["inputs"] = option.Inputs.Select(MakePinFromInputDef).ToImmutableArray(),
            });
        }
        return result.ToImmutable();
    }

    /// <summary>
    /// Convert a raw <see cref="ComfyNodeDef"/> into the editor's <see cref="NodeTypeDef"/>.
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
    public static NodeTypeDef ConvertComfyToTypeDef(ComfyNodeDef cdef)
    {
        var connPins   = new List<PinDef>();
        var widgetPins = new List<PinDef>();
        foreach (var inp in cdef.Inputs)
        {
            var pin = MakePinFromInputDef(inp);
            if (HasWidgetDrawer(inp.Type, pin))
                widgetPins.Add(pin);
            else
                connPins.Add(pin);
        }

        var inputs = new List<PinDef>(connPins.Count + widgetPins.Count);
        inputs.AddRange(connPins);
        inputs.AddRange(widgetPins);

        var outputs = new List<PinDef>();
        for (var i = 0; i < cdef.Output.Count; i++)
        {
            var outType = cdef.Output[i];
            var oname   = i < cdef.OutputName.Count ? cdef.OutputName[i] : outType;
            var isList  = i < cdef.OutputIsList.Count && cdef.OutputIsList[i];
            outputs.Add(new PinDef
            {
                Name      = oname,
                Direction = PinDirection.Output,
                TypeName  = outType,
                IsList    = isList,
            });
        }

        return new NodeTypeDef
        {
            TypeId       = cdef.Name,
            Label        = !string.IsNullOrEmpty(cdef.DisplayName) ? cdef.DisplayName : cdef.Name,
            Inputs       = inputs,
            Outputs      = outputs,
            Category     = cdef.Category,
            Description  = cdef.Description,
            IsOutputNode = cdef.OutputNode,
            // TODO[integration]: ComfyLayout.GetCategoryColor lives in Oomfi.Gui.
            Color        = null,
        };
    }
}
