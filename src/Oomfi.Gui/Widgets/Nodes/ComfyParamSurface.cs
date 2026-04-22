namespace Oomfi.Gui.Widgets.Nodes;

/// <summary>
/// Parameter widget surface shared by Drawer and Properties.
///
/// Owns multiline editor state (cursor, selection, undo) per-surface so two
/// surfaces rendering the same node don't collide on editor identity. The
/// dispatch vocabulary maps ComfyUI pin types to imgui controls through
/// <see cref="ComfyPinControls"/>.
///
/// Per-frame protocol:
///   1. <see cref="BeginFrame"/> — clears pending-commit state, marks live.
///   2. Calls into <see cref="GuiParamLabel"/> / <see cref="GuiParamControl"/>.
///   3. <see cref="EndFrame"/> — drains pending undo/assignments, ticks dirty flags.
///
/// TODO[integration]: full port needed — depends on WorkflowGraph (W13),
/// PinDef / TextEditorState (W9/W1-W11).
/// </summary>
public class ComfyParamSurface
{
    public string SurfaceId { get; }
    public Func<string?> WorkflowScopeFn { get; }

    public ComfyParamSurface(string surfaceId, Func<string?> workflowScopeFn)
    {
        SurfaceId = surfaceId;
        WorkflowScopeFn = workflowScopeFn;
    }

    public void BeginFrame() { /* TODO[integration] */ }
    public void EndFrame() { /* TODO[integration] */ }

    public void GuiParamLabel(object pin, bool inline = false)
    {
        // TODO[integration]: PinDef label, hover/tooltip
    }

    public void GuiParamControl(object workflow, string nodeId, object pin, Dictionary<string, object?> parameters)
    {
        // TODO[integration]: dispatch to ComfyPinControls and commit back to WorkflowGraph.
    }
}

/// <summary>Back-compat alias — module name was <c>ParamSurface</c>.</summary>
public sealed class ParamSurface : ComfyParamSurface
{
    public ParamSurface(string surfaceId, Func<string?> workflowScopeFn)
        : base(surfaceId, workflowScopeFn) { }
}

public static class ComfyParamSurfaceHelpers
{
    /// <summary>True if the pin is user-editable (vs connection-only types like IMAGE/MODEL).</summary>
    public static bool IsEditable(object pin)
    {
        _ = pin;
        return true; // TODO[integration]: PinDef.Type classification
    }

    /// <summary>Heuristic: does this pin hold a model-like value (checkpoint, lora, ...)?</summary>
    public static bool LooksLikeModelParam(object pin)
    {
        _ = pin;
        return false; // TODO[integration]
    }
}
