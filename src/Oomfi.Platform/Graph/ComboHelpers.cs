using System.Collections.Immutable;

namespace Oomfi.Platform;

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
        var option = NodeInputDefs.GetDynamicComboOption(options, JsonHelpers.JsonNodeToLegacyObject(selected.ToJson()));
        if (option is null) return;
        foreach (var child in option.Inputs)
        {
            var dflt = NodeInputDefs.GetResolvedInputDefault(child);
            if (dflt is not null && !inputs.ContainsKey(child.Name))
                inputs[child.Name] = WorkflowGraph.ToComfyValue(dflt);
            var nested = child.DynamicComboOptions;
            if (!nested.IsDefaultOrEmpty)
            {
                var nestedSelected = inputs.TryGetValue(child.Name, out var v)
                    ? v
                    : WorkflowGraph.ToComfyValue(dflt);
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
        var option = NodeInputDefs.GetDynamicComboOption(options, JsonHelpers.JsonNodeToLegacyObject(selected.ToJson()));
        if (option is null) return;

        var activeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in option.Inputs)
        {
            activeNames.Add(child.Name);
            var nested = child.DynamicComboOptions;
            if (!nested.IsDefaultOrEmpty)
            {
                var nestedSelected = inputs.TryGetValue(child.Name, out var v)
                    ? v
                    : WorkflowGraph.ToComfyValue(NodeInputDefs.GetResolvedInputDefault(child));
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
        Dictionary<string, ComfyValue> inputs,
        IReadOnlyList<NodeInputDef> nodeInputs)
    {
        foreach (var inp in nodeInputs)
        {
            var dyn = inp.DynamicComboOptions;
            if (dyn.IsDefaultOrEmpty) continue;

            var selected = inputs.TryGetValue(inp.Name, out var v)
                ? v
                : WorkflowGraph.ToComfyValue(NodeInputDefs.GetResolvedInputDefault(inp));

            inputs[inp.Name] = selected;
            SeedDefaults(inputs, dyn, selected);
            PruneInactive(inputs, dyn, selected);
        }
    }
}
