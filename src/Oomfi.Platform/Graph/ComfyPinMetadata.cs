using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Graph;

/// <summary>
/// Comfy-specific pin annotations kept at graph serde boundaries.
///
/// <para>
/// Editor pin names are UX-facing and may come from catalog labels or
/// synthesized fallback names. Comfy's wire format identifies output pins by
/// numeric slot index, so the slot belongs in metadata rather than in
/// WorkflowGraph's core storage model.
/// </para>
/// </summary>
internal static class ComfyPinMetadata
{
    public const string OUTPUT_INDEX_KEY = "comfy_output_index";

    public static Dictionary<string, object?> CreateOutputIndex(int index) =>
        new(StringComparer.Ordinal)
        {
            [OUTPUT_INDEX_KEY] = index
        };

    public static bool TryGetOutputIndex(PinDef pin, out int index)
    {
        index = 0;
        if (pin.Metadata is null || !pin.Metadata.TryGetValue(OUTPUT_INDEX_KEY, out object? raw))
            return false;

        return TryCoerceIndex(raw, out index);
    }

    private static bool TryCoerceIndex(object? raw, out int index)
    {
        switch (raw)
        {
            case int i:
                index = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                index = (int)l;
                return true;
            case double d when d % 1 == 0 && d >= int.MinValue && d <= int.MaxValue:
                index = (int)d;
                return true;
            case string s when int.TryParse(s, out int parsed):
                index = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } el when el.TryGetInt32(out int parsed):
                index = parsed;
                return true;
            default:
                index = 0;
                return false;
        }
    }
}
