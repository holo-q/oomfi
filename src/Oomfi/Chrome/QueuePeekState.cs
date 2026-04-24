namespace Oomfi;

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
    QueueStatus? Snapshot)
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
    string  WorkflowLabel { get; }
    string? WorkflowId    { get; }
    string  Status        { get; }
}

public delegate IRunLabel? WorkflowLabelLookup(string? promptId);

/// <summary>Structural slice of the live execution view used by queue hosts.</summary>
public interface IQueueLiveView
{
    bool    Executing      { get; }
    int     QueueRemaining { get; }
    string? PromptId       { get; }
}

/// <summary>Queue listing + queue peek body for queue-oriented hosts.</summary>
public static class QueuePeek
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.queue.peek");

    /// <summary>Build queue peek truth from live execution state + optional snapshot.</summary>
    public static QueuePeekState BuildState(IQueueLiveView view, QueueStatus? snapshot) => new(view.Executing, Math.Max(0, view.QueueRemaining), view.PromptId, snapshot);

    /// <summary>
    /// Approximate body rows for a queue peek host. Live execution state
    /// decides which sections exist. Snapshot rows only refine the section
    /// detail count; stale snapshot sections never keep the host alive on
    /// their own.
    /// </summary>
    public static int CalcRowCount(QueuePeekState state, int maxPending)
    {
        if (!state.Visible) return 1;
        QueueStatus? status = state.Snapshot;
        int          rows   = 0;

        if (state.Executing)
        {
            int runningRows = status is not null && status.Running.Count > 0
                ? status.Running.Count
                : 1;
            rows += 1 + runningRows;
        }

        if (state.QueuedCount > 0)
        {
            if (rows > 0) rows += 1;
            int pendingRows = status is not null && status.Pending.Count > 0
                ? Math.Min(status.Pending.Count, maxPending)
                : 1;
            rows += 1 + pendingRows;
        }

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
        if (!state.Visible)
        {
            ImGui.TextDisabled(emptyHint);
            return;
        }

        QueueStatus? status = state.Snapshot;

        if (state.Executing)
        {
            ImGui.TextDisabled("Running");
            List<QueueItem>? running = status?.Running;
            if (running is not null && running.Count > 0)
            {
                for (int i = 0; i < running.Count; i++)
                {
                    GuiQueueItem(
                        running[i],
                        true,
                        workflowLabel,
                        runForPrompt,
                        onReveal,
                        null);
                }
            }
            else
            {
                GuiLiveRunningItem(
                    state.PromptId,
                    workflowLabel,
                    runForPrompt,
                    onReveal);
            }
        }

        if (state.QueuedCount > 0)
        {
            if (state.Executing) ImGui.Spacing();
            List<QueueItem>? pending = status?.Pending;
            if (pending is not null && pending.Count > 0)
            {
                ImGui.TextDisabled("Pending");
                int limit = Math.Min(pending.Count, maxPending);
                for (int i = 0; i < limit; i++)
                {
                    GuiQueueItem(
                        pending[i],
                        false,
                        workflowLabel,
                        runForPrompt,
                        onReveal,
                        onRemove);
                }
            }
            else
            {
                ImGui.TextDisabled("Queue");
                GuiLiveQueuedCount(state.QueuedCount, state.Executing);
            }
        }
    }

    /// <summary>Render Running/Pending sections of a ComfyUI queue snapshot.</summary>
    public static void GuiQueueListing(QueueStatus? status,
                                       WorkflowLabelFn workflowLabel,
                                       WorkflowLabelLookup runForPrompt,
                                       Action<string>? onReveal = null,
                                       Action<string>? onRemove = null,
                                       int maxPending = 12,
                                       string emptyHint = "Queue is empty")
    {
        if (status is null)
        {
            ImGui.TextDisabled("Fetching queue snapshot...");
            return;
        }

        if (status.Running.Count > 0)
        {
            ImGui.TextDisabled("Running");
            for (int i = 0; i < status.Running.Count; i++)
            {
                GuiQueueItem(
                    status.Running[i],
                    true,
                    workflowLabel,
                    runForPrompt,
                    onReveal,
                    null);
            }
        }

        if (status.Pending.Count > 0)
        {
            if (status.Running.Count > 0) ImGui.Spacing();
            ImGui.TextDisabled("Pending");
            int limit = Math.Min(status.Pending.Count, maxPending);
            for (int i = 0; i < limit; i++)
            {
                GuiQueueItem(
                    status.Pending[i],
                    false,
                    workflowLabel,
                    runForPrompt,
                    onReveal,
                    onRemove);
            }
        }
        else if (status.Running.Count == 0)
        {
            ImGui.TextDisabled(emptyHint);
        }
    }

    private static void GuiLiveRunningItem(
        string? promptId,
        WorkflowLabelFn workflowLabel,
        WorkflowLabelLookup runForPrompt,
        Action<string>? onReveal)
    {
        IRunLabel? run               = runForPrompt(promptId);
        string        workflowLabelText = "";
        string        statusText        = "running";
        if (run is not null)
        {
            workflowLabelText = !string.IsNullOrEmpty(run.WorkflowLabel)
                ? run.WorkflowLabel
                : workflowLabel(run.WorkflowId);
            statusText = run.Status;
        }

        ImGui.Text(ShortPrompt(promptId, "current prompt"));
        if (!string.IsNullOrEmpty(workflowLabelText))
        {
            ImGui.SameLine();
            ImGui.TextDisabled(workflowLabelText);
        }
        ImGui.SameLine();
        ImGui.TextDisabled(statusText);

        if (onReveal is not null && !string.IsNullOrEmpty(promptId))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Show"))
            {
                log.TraceEvent(
                    "queue.peek.reveal.clicked",
                    $"prompt_id={promptId} workflow_id={run?.WorkflowId} " +
                    $"workflow_label={NullIfEmpty(workflowLabelText)} status={statusText}");
                onReveal(promptId);
            }
        }
    }

    private static void GuiLiveQueuedCount(int count, bool executing)
    {
        string noun   = count == 1 ? "item" : "items";
        string prefix = executing ? "more " : "";
        ImGui.TextDisabled($"{count} {prefix}{noun} queued");
    }

    private static void GuiQueueItem(
        QueueItem item,
        bool running,
        WorkflowLabelFn workflowLabel,
        WorkflowLabelLookup runForPrompt,
        Action<string>? onReveal,
        Action<string>? onRemove)
    {
        ImGui.PushID(item.PromptId);
        try
        {
            IRunLabel? run               = runForPrompt(item.PromptId);
            string        workflowLabelText = "";
            string        statusText        = running ? "running" : "queued";
            if (run is not null)
            {
                workflowLabelText = !string.IsNullOrEmpty(run.WorkflowLabel)
                    ? run.WorkflowLabel
                    : workflowLabel(run.WorkflowId);
                statusText = run.Status;
            }

            ImGui.Text($"#{item.Number}  {ShortPrompt(item.PromptId, "")}");
            if (!string.IsNullOrEmpty(workflowLabelText))
            {
                ImGui.SameLine();
                ImGui.TextDisabled(workflowLabelText);
            }
            ImGui.SameLine();
            ImGui.TextDisabled(statusText);

            if (onReveal is not null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Show"))
                {
                    log.TraceEvent(
                        "queue.item.reveal.clicked",
                        $"prompt_id={item.PromptId} prompt_number={item.Number} running={running} " +
                        $"workflow_id={run?.WorkflowId} workflow_label={NullIfEmpty(workflowLabelText)} " +
                        $"status={statusText}");
                    onReveal(item.PromptId);
                }
            }

            if (onRemove is not null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"))
                {
                    log.TraceEvent(
                        "queue.item.remove.clicked",
                        $"prompt_id={item.PromptId} prompt_number={item.Number} running={running} " +
                        $"workflow_id={run?.WorkflowId} workflow_label={NullIfEmpty(workflowLabelText)} " +
                        $"status={statusText}");
                    onRemove(item.PromptId);
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static string ShortPrompt(string? promptId, string fallback)
    {
        if (string.IsNullOrEmpty(promptId)) return fallback;
        return promptId.Length > 12 ? promptId[..12] : promptId;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrEmpty(value) ? null : value;
}
