namespace Oomfi.Graph;

// TODO[integration]: DynamicComboOptionDef, NodeInputDef, and
// GetResolvedInputDefault / GetDynamicComboOption helpers live in
// Oomfi.Client once W6 finishes porting oomfi/client/node_input_def.py.
// Referenced here by expected name — this file will light up once
// those types exist in the Oomfi.Client namespace.
using Oomfi.Client;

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
        Dictionary<string, object?> inputs,
        IReadOnlyList<DynamicComboOptionDef> options,
        object? selected)
    {
        var option = NodeInputDefs.GetDynamicComboOption(options, selected);
        if (option is null) return;
        foreach (var child in option.Inputs)
        {
            var dflt = NodeInputDefs.GetResolvedInputDefault(child);
            if (dflt is not null && !inputs.ContainsKey(child.Name))
                inputs[child.Name] = dflt;
            var nested = child.DynamicComboOptions;
            if (nested is not null && nested.Count > 0)
            {
                var nestedSelected = inputs.TryGetValue(child.Name, out var v) ? v : dflt;
                SeedDefaults(inputs, nested, nestedSelected);
            }
        }
    }

    /// <summary>Drop params that belong only to inactive dynamic-combo branches.</summary>
    public static void PruneInactive(
        Dictionary<string, object?> inputs,
        IReadOnlyList<DynamicComboOptionDef> options,
        object? selected)
    {
        var option = NodeInputDefs.GetDynamicComboOption(options, selected);
        if (option is null) return;

        var activeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in option.Inputs)
        {
            activeNames.Add(child.Name);
            var nested = child.DynamicComboOptions;
            if (nested is not null && nested.Count > 0)
            {
                var nestedSelected = inputs.TryGetValue(child.Name, out var v)
                    ? v
                    : NodeInputDefs.GetResolvedInputDefault(child);
                PruneInactive(inputs, nested, nestedSelected);
            }
        }

        var allNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var branch in options)
            foreach (var child in branch.Inputs)
                allNames.Add(child.Name);

        foreach (var name in allNames)
            if (!activeNames.Contains(name))
                inputs.Remove(name);
    }

    /// <summary>Resolve selected dynamic-combo branches into stable prompt inputs.</summary>
    public static void NormalizeInputs(
        Dictionary<string, object?> inputs,
        IReadOnlyList<NodeInputDef> nodeInputs)
    {
        foreach (var inp in nodeInputs)
        {
            var dyn = inp.DynamicComboOptions;
            if (dyn is null || dyn.Count == 0) continue;

            var selected = inputs.TryGetValue(inp.Name, out var v)
                ? v
                : NodeInputDefs.GetResolvedInputDefault(inp);
            if (selected is null) continue;

            inputs[inp.Name] = selected;
            SeedDefaults(inputs, dyn, selected);
            PruneInactive(inputs, dyn, selected);
        }
    }
}
