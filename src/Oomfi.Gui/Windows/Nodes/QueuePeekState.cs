namespace Oomfi.Gui.Windows.Nodes;

/// <summary>
/// Host-agnostic queue truth: live presence + optional snapshot detail.
///
/// Two host shapes consume this module:
///   - QueueWindow, which wants the raw snapshot listing for queue management
///   - queue peek surfaces, which want live execution truth for visibility
///     and counts, then snapshot-backed detail rows when those rows are
///     available.
///
/// Keeping this module free of server/app imports means both the floating
/// queue card and a future shared-toolbar queue section can render the same
/// queue body without inheriting each other's host ceremony.
/// </summary>
public sealed record QueuePeekState(
    bool Executing,
    int QueueRemaining,
    string? PromptId,
    object? Snapshot /* TODO[integration]: QueueStatus from Oomfi.Client (W12) */)
{
    public bool Visible => Executing || QueueRemaining > 0;

    /// <summary>Entries still queued beyond the currently executing prompt.</summary>
    public int QueuedCount => Math.Max(0, QueueRemaining - (Executing ? 1 : 0));
}

public delegate string WorkflowLabelFn(string? workflowId);

/// <summary>
/// Structural shape read from WorkflowOutputHistory.run_for_prompt.
///
/// Kept as an interface so the listing doesn't pull the full output-history
/// machinery. Only these three properties are read.
/// </summary>
public interface IRunLabel
{
    string WorkflowLabel { get; }
    string? WorkflowId { get; }
    string Status { get; }
}

public delegate IRunLabel? WorkflowLabelLookup(string? promptId);

/// <summary>Structural slice of the live execution view used by queue hosts.</summary>
public interface IQueueLiveView
{
    bool Executing { get; }
    int QueueRemaining { get; }
    string? PromptId { get; }
}

/// <summary>Queue listing + queue peek body for queue-oriented hosts.</summary>
public static class QueuePeek
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.queue.peek");

    /// <summary>Build queue peek truth from live execution state + optional snapshot.</summary>
    public static QueuePeekState BuildState(IQueueLiveView view, object? snapshot) =>
        new(view.Executing, Math.Max(0, view.QueueRemaining), view.PromptId, snapshot);

    /// <summary>
    /// Approximate body rows for a queue peek host. Live execution state
    /// decides which sections exist. Snapshot rows only refine the section
    /// detail count; stale snapshot sections never keep the host alive on
    /// their own.
    /// </summary>
    public static int CalcRowCount(QueuePeekState state, int maxPending)
    {
        if (!state.Visible) return 1;
        // TODO[integration]: consult QueueStatus.Running/Pending when QueueStatus is ported.
        var rows = 0;
        if (state.Executing) rows += 1 + 1;
        if (state.QueuedCount > 0) rows += (rows > 0 ? 1 : 0) + 1 + 1;
        return Math.Max(1, rows);
    }

    /// <summary>Render a host-agnostic queue peek body.</summary>
    public static void GuiQueuePeek(QueuePeekState state,
                                    WorkflowLabelFn workflowLabel,
                                    WorkflowLabelLookup runForPrompt,
                                    Action<string>? onReveal = null,
                                    Action<string>? onRemove = null,
                                    int maxPending = 12,
                                    string emptyHint = "Queue is empty")
    {
        if (!state.Visible) { ImGui.TextDisabled(emptyHint); return; }
        // TODO[integration]: full port needs QueueStatus / QueueItem from Oomfi.Client (W12).
    }

    /// <summary>Render Running/Pending sections of a ComfyUI queue snapshot.</summary>
    public static void GuiQueueListing(object? status,
                                       WorkflowLabelFn workflowLabel,
                                       WorkflowLabelLookup runForPrompt,
                                       Action<string>? onReveal = null,
                                       Action<string>? onRemove = null,
                                       int maxPending = 12,
                                       string emptyHint = "Queue is empty")
    {
        if (status is null) { ImGui.TextDisabled("Fetching queue snapshot..."); return; }
        // TODO[integration]
    }
}
