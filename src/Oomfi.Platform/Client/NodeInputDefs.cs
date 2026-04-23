namespace Oomfi.Platform;

/// <summary>Static helpers for <see cref="NodeInputDef"/>.</summary>
public static class NodeInputDefs
{
    public static ComfyValue? GetResolvedInputDefault(NodeInputDef inp) =>
        NodeInputParsing.GetResolvedInputDefault(inp);

    public static DynamicComboOptionDef? GetDynamicComboOption(
        System.Collections.Immutable.ImmutableArray<DynamicComboOptionDef> options,
        ComfyValue? value) =>
        NodeInputParsing.GetDynamicComboOption(options, value);
}
