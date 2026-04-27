using Oomfi.Platform.Graph;

namespace Oomfi.Platform.Net.Http.Schema;

/// <summary>Static helpers for <see cref="NodeInputDef"/>.</summary>
public static class NodeInputDefs
{
    public static ComfyValue? GetResolvedInputDefault(NodeInputDef inp) =>
        NodeInputParsing.GetResolvedInputDefault(inp);

    public static DynamicComboOptionDef? GetDynamicComboOption(
        ImmutableArray<DynamicComboOptionDef> options,
        ComfyValue? value) =>
        NodeInputParsing.GetDynamicComboOption(options, value);
}
