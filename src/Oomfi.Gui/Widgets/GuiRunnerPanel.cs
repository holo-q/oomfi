namespace Oomfi.Gui.Widgets;

/// <summary>
/// Runner panel — pure render of the execution control surface.
///
/// Mirrors the shape of ComfyUI's floating Actionbar (ComfyActionbar.vue +
/// ComfyRunButton.vue): a split Run button with a mode dropdown, a batch
/// count spinner, an Interrupt button, and an active-jobs chip, stacked
/// over two inline progress rails. Hosts (<see cref="Windows.RunnerWindow"/>,
/// <see cref="Windows.Nodes.RunnerGizmo"/>) pass a live AppNet + a
/// per-frame ServerExecutionView snapshot so the same function is reused
/// across both surfaces.
///
/// Run modes (stored on the server as <c>run_mode</c>):
///   - MANUAL          — classic "click to queue once". Button label "Run".
///   - ON_CHANGE       — auto-queues whenever the workflow mutates.
///                       Button label "Run (On Change)", step-forward icon.
///   - INSTANT_IDLE    — idle half of the instant-run toggle. Button label
///                       "Run (Instant)", fast-forward icon.
///   - INSTANT_RUNNING — active half: auto-requeues right after each
///                       completion. Button becomes a Stop affordance.
///
/// The panel stays pure ImGui emission. Hosts can choose a compact
/// presentation for narrow strips, and can either render the full panel or
/// compose the action row / progress rails separately inside a shared strip.
///
/// TODO[integration]: AppNet, ServerExecutionView, RunMode (W14).
/// </summary>
public static class GuiRunnerPanel
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.runner.panel");

    // Stacked inline bars, matching the 3px bars in ComfyUI's QueueInlineProgress.
    private const float InlineBarHeight = 3.0f;

    // Muted text alpha for chips. Theme-derived so light/dark both stay readable.
    private const float ChipTextAlpha = 0.72f;
    private const float ChipTextActiveAlpha = 0.95f;

    // Width of the small chevron half of the split button.
    private const float DropdownChevronWidth = 22.0f;

    // Visual width of the batch count spinner's numeric field.
    private const float BatchInputWidth = 40.0f;

    /// <summary>Emit the runner control row + inline progress bars.</summary>
    public static void Gui(object server, object view, bool compact = false, bool showProgress = true)
    {
        GuiToolbarSection(server, view, compact);
        if (showProgress) GuiProgressStrip(view);
    }

    /// <summary>Emit the horizontal Runner section for a shared toolbar strip.</summary>
    public static void GuiToolbarSection(object server, object view, bool compact = false)
    {
        _ = (server, view, compact);
        // TODO[integration]: action row — Run button, mode dropdown, batch count, Interrupt chip.
    }

    /// <summary>Emit the inline progress rails beneath the action row.</summary>
    public static void GuiProgressStrip(object view)
    {
        _ = view;
        // TODO[integration]: inline progress bars for node + queue.
    }

    /// <summary>Whether the runner progress strip has any live signal worth drawing.</summary>
    public static bool ProgressVisible(object view)
    {
        _ = view;
        return false; // TODO[integration]: delegate to ExecutionProgress.IsVisible(view)
    }
}
