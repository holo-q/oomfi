namespace Oomfi.Gui.Widgets.Nodes;

/// <summary>ComfyUI parameter values are str, int, float, or bool.</summary>
public abstract record ParamValue
{
    public sealed record Str(string Value) : ParamValue;
    public sealed record Int(int Value) : ParamValue;
    public sealed record Float(float Value) : ParamValue;
    public sealed record Bool(bool Value) : ParamValue;
}

/// <summary>
/// Pin value control rendering for ComfyUI node widgets.
///
/// Dispatches on PinDef type and fields to render the appropriate imgui
/// control: combo for enums, slider/input for numerics, input_text for
/// strings, checkbox for booleans.
///
/// TODO[integration]: PinDef, ControlOverlayState, NodeEditorOverlayHost,
/// left_aligned_combo_chrome — all vibekit types (W1-W11).
/// </summary>
public static class ComfyPinControls
{
    // nanobind's drag_int binds to C int32 — values outside this range crash.
    public const int Int32Min = int.MinValue;
    public const int Int32Max = int.MaxValue;

    /// <summary>
    /// Render one compact control and return (Changed, Value, Capture).
    ///
    /// When a combo is hovered, sets widget_state.combo_hovered_preview
    /// so the balloon loop can render it later using the state's world bounds.
    /// </summary>
    public static (bool Changed, object? Value, bool Capture) GuiPinValueControl(
        object pin,
        object? value,
        string wid,
        object overlayHost,
        object? widgetState = null)
    {
        _ = (pin, wid, overlayHost, widgetState);
        // TODO[integration]: combo / slider / input dispatch on PinDef.
        return (false, value, false);
    }
}
