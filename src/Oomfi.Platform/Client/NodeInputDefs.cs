namespace Oomfi.Platform;

/// <summary>
/// Static helpers for <see cref="NodeInputDef"/>. Port of
/// <c>oomfi/client/node_input_def.py</c> module-level functions. Lives
/// alongside the input-def record as a namespace-level toolkit.
/// </summary>
public static class NodeInputDefs
{
    /// <summary>Return the effective widget default, including combo-first defaults.</summary>
    public static object? GetResolvedInputDefault(NodeInputDef inp)
    {
        if (inp.Default is not null) return inp.Default;
        if (inp.Combo is { Count: > 0 } combo) return combo[0];
        var dyn = inp.DynamicComboOptions;
        if (!dyn.IsDefaultOrEmpty) return dyn[0].Key;
        return null;
    }

    /// <summary>Return the matching dynamic option, defaulting to the first entry.</summary>
    public static DynamicComboOptionDef? GetDynamicComboOption(
        System.Collections.Immutable.ImmutableArray<DynamicComboOptionDef> options,
        object? value)
    {
        if (options.IsDefaultOrEmpty) return null;
        if (value is string s)
        {
            foreach (var option in options)
                if (option.Key == s) return option;
        }
        return options[0];
    }
}
