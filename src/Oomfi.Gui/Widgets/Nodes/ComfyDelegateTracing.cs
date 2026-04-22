namespace Oomfi.Gui.Widgets.Nodes;

/// <summary>
/// Tracing helpers used by <see cref="ComfyNodeRenderDelegate"/> to emit
/// fine-grained events about node render decisions, pin hover, and combo
/// widget state transitions.
///
/// Keeping tracing adjacent to the delegate (not inside it) keeps the
/// delegate's render hot path lean while still allowing every rendered
/// frame to be audited if the subsystem arms its trace plane.
///
/// TODO[integration]: full port needs the render delegate's pin and widget
/// enums exposed by vibekit (W9).
/// </summary>
public static class ComfyDelegateTracing
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.comfy.delegate");

    // TODO[integration]: TraceNodeRender, TracePinState, TraceComboState etc.
}
