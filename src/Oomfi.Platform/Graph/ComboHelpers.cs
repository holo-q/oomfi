using Oomfi.Platform.Net.Http.Schema;

namespace Oomfi.Platform.Graph;

// TODO[integration]: DynamicComboOptionDef, NodeInputDef, and
// GetResolvedInputDefault / GetDynamicComboOption helpers live in
// Oomfi.Client once W6 finishes porting oomfi/client/node_input_def.py.
// Referenced here by expected name — this file will light up once
// those types exist in the Oomfi.Client namespace.

/// <summary>
/// Dynamic combo input normalization for ComfyUI workflows.
///
/// <para>
/// Custom nodes (e.g. ElevenLabs) expose a primary combo whose selected
/// option key declares further child inputs. The prompt format keeps
/// params flat, so export must seed the active branch's defaults and
/// prune the inactive branch's residue.
/// </para>
///
/// Direct port of Python <c>oomfi.graph.combo_helpers</c>.
/// </summary>
public static class ComboHelpers
{
    /// <summary>Populate defaults for the currently active dynamic-combo branch.</summary>
    public static void SeedDefaults(
        Dictionary<string, ComfyValue> inputs,
        ImmutableArray<DynamicComboOptionDef> options,
        ComfyValue selected)
    {
        DynamicComboOptionDef? option = NodeInputDefs.GetDynamicComboOption(options, selected);
        if (option is null) return;
        foreach (NodeInputDef child in option.Inputs)
        {
            ComfyValue? dflt = NodeInputDefs.GetResolvedInputDefault(child);
            if (dflt is not null && !inputs.ContainsKey(child.name))
                inputs[child.name] = dflt;
            ImmutableArray<DynamicComboOptionDef> nested = child.DynamicComboOptions;
            if (!nested.IsDefaultOrEmpty)
            {
                ComfyValue nestedSelected = inputs.TryGetValue(child.name, out ComfyValue? v)
                    ? v
                    : dflt ?? new ComfyValue.Null();
                SeedDefaults(inputs, nested, nestedSelected);
            }
        }
    }

    /// <summary>Drop params that belong only to inactive dynamic-combo branches.</summary>
    public static void PruneInactive(
        Dictionary<string, ComfyValue> inputs,
        ImmutableArray<DynamicComboOptionDef> options,
        ComfyValue selected)
    {
        DynamicComboOptionDef? option = NodeInputDefs.GetDynamicComboOption(options, selected);
        if (option is null) return;

        HashSet<string> activeNames = new(StringComparer.Ordinal);
        foreach (NodeInputDef child in option.Inputs)
        {
            activeNames.Add(child.name);
            ImmutableArray<DynamicComboOptionDef> nested = child.DynamicComboOptions;
            if (!nested.IsDefaultOrEmpty)
            {
                ComfyValue nestedSelected = inputs.TryGetValue(child.name, out ComfyValue? v)
                    ? v
                    : NodeInputDefs.GetResolvedInputDefault(child) ?? new ComfyValue.Null();
                PruneInactive(inputs, nested, nestedSelected);
            }
        }

        HashSet<string> allNames = new(StringComparer.Ordinal);
        foreach (DynamicComboOptionDef branch in options)
        foreach (NodeInputDef child in branch.Inputs)
            allNames.Add(child.name);

        foreach (string name in allNames)
            if (!activeNames.Contains(name))
                inputs.Remove(name);
    }

    /// <summary>Resolve selected dynamic-combo branches into stable prompt inputs.</summary>
    public static void NormalizeInputs(
        Dictionary<string, ComfyValue> inputs,
        IReadOnlyList<NodeInputDef> nodeInputs)
    {
        foreach (NodeInputDef inp in nodeInputs)
        {
            ImmutableArray<DynamicComboOptionDef> dyn = inp.DynamicComboOptions;
            if (dyn.IsDefaultOrEmpty) continue;

            ComfyValue selected = inputs.TryGetValue(inp.name, out ComfyValue? v)
                ? v
                : NodeInputDefs.GetResolvedInputDefault(inp) ?? new ComfyValue.Null();

            inputs[inp.name] = selected;
            SeedDefaults(inputs, dyn, selected);
            PruneInactive(inputs, dyn, selected);
        }
    }
}
