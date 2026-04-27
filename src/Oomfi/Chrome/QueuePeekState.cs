using Oomfi.Platform.Ids;
using Oomfi.Platform.Net;
using Oomfi.Platform.Net.Http.Schema;
using Oomfi.Platform.Net.Http.State;
using Oomfi.Platform.Net.Runs;

namespace Oomfi.Chrome;

/// <summary>
/// Host-agnostic queue truth: live presence + optional snapshot detail.
///
/// Two host shapes consume this module:
///   - QueueWindow, which wants the raw snapshot listing for queue management
///   - queue peek surfaces, which want live execution truth for visibility
///     and counts, then snapshot-backed detail rows when those rows are
///     available.
///
/// Module references OomfiWorkspace + PromptRun directly — the prior
/// IRunLabel/WorkflowLabelLookup adapter pair was translation residue
/// pretending to invert a dependency the file already had through PromptRun.
/// </summary>
public sealed record QueuePeekState(
    bool Executing,
    int QueueRemaining,
    PromptId? PromptId,
    QueueStatus? Snapshot)
{
    public bool Visible => Executing || QueueRemaining > 0;

    /// <summary>Entries still queued beyond the currently executing prompt.</summary>
    public int QueuedCount => Math.Max(0, QueueRemaining - (Executing ? 1 : 0));
}

/// <summary>Queue listing + queue peek body for queue-oriented hosts.</summary>
public static class QueuePeek
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.queue.peek");

    /// <summary>Build queue peek truth from live execution state + optional snapshot.</summary>
    public static QueuePeekState BuildState(ComfyNet net, QueueStatus? snapshot) =>
        new(net.Executing, Math.Max(0, net.QueueRemaining), net.PromptId, snapshot);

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
                                    OomfiWorkspace workspace,
                                    Action<PromptId>? onReveal = null,
                                    Action<PromptId>? onRemove = null,
                                    int maxPending = 12,
                                    string emptyHint = "Queue is empty")
    {
        if (!state.Visible)
        {
            ig.TextDisabled(emptyHint);
            return;
        }

        QueueStatus? status = state.Snapshot;

        if (state.Executing)
        {
            ig.TextDisabled("Running");
            List<QueueItem>? running = status?.Running;
            if (running is not null && running.Count > 0)
            {
                for (int i = 0; i < running.Count; i++)
                {
                    GuiQueueItem(
                        running[i],
                        true,
                        workspace,
                        onReveal,
                        null);
                }
            }
            else
            {
                GuiLiveRunningItem(
                    state.PromptId,
                    workspace,
                    onReveal);
            }
        }

        if (state.QueuedCount > 0)
        {
            if (state.Executing) ig.Spacing();
            List<QueueItem>? pending = status?.Pending;
            if (pending is not null && pending.Count > 0)
            {
                ig.TextDisabled("Pending");
                int limit = Math.Min(pending.Count, maxPending);
                for (int i = 0; i < limit; i++)
                {
                    GuiQueueItem(
                        pending[i],
                        false,
                        workspace,
                        onReveal,
                        onRemove);
                }
            }
            else
            {
                ig.TextDisabled("Queue");
                GuiLiveQueuedCount(state.QueuedCount, state.Executing);
            }
        }
    }

    /// <summary>Render Running/Pending sections of a ComfyUI queue snapshot.</summary>
    public static void GuiQueueListing(QueueStatus? status,
                                       OomfiWorkspace workspace,
                                       Action<PromptId>? onReveal = null,
                                       Action<PromptId>? onRemove = null,
                                       int maxPending = 12,
                                       string emptyHint = "Queue is empty")
    {
        if (status is null)
        {
            ig.TextDisabled("Fetching queue snapshot...");
            return;
        }

        if (status.Running.Count > 0)
        {
            ig.TextDisabled("Running");
            for (int i = 0; i < status.Running.Count; i++)
            {
                GuiQueueItem(
                    status.Running[i],
                    true,
                    workspace,
                    onReveal,
                    null);
            }
        }

        if (status.Pending.Count > 0)
        {
            if (status.Running.Count > 0) ig.Spacing();
            ig.TextDisabled("Pending");
            int limit = Math.Min(status.Pending.Count, maxPending);
            for (int i = 0; i < limit; i++)
            {
                GuiQueueItem(
                    status.Pending[i],
                    false,
                    workspace,
                    onReveal,
                    onRemove);
            }
        }
        else if (status.Running.Count == 0)
        {
            ig.TextDisabled(emptyHint);
        }
    }

    private static void GuiLiveRunningItem(
        PromptId? promptId,
        OomfiWorkspace workspace,
        Action<PromptId>? onReveal)
    {
        PromptRun? run        = workspace.GetRun(promptId);
        string?    label      = run is null ? null : workspace.GetLabel(run.workflow);
        string     statusText = run?.status ?? "running";

        ig.Text(ShortPrompt(promptId, "current prompt"));
        if (!string.IsNullOrEmpty(label))
        {
            ig.SameLine();
            ig.TextDisabled(label);
        }
        ig.SameLine();
        ig.TextDisabled(statusText);

        if (onReveal is not null && promptId is { } pid)
        {
            ig.SameLine();
            if (ig.SmallButton("Show"))
            {
                log.TraceEvent(
                    "queue.peek.reveal.clicked",
                    $"prompt_id={pid} workflow_id={run?.workflow} " +
                    $"workflow_label={label} status={statusText}");
                onReveal(pid);
            }
        }
    }

    private static void GuiLiveQueuedCount(int count, bool executing)
    {
        string noun   = count == 1 ? "item" : "items";
        string prefix = executing ? "more " : "";
        ig.TextDisabled($"{count} {prefix}{noun} queued");
    }

    private static void GuiQueueItem(
        QueueItem item,
        bool running,
        OomfiWorkspace workspace,
        Action<PromptId>? onReveal,
        Action<PromptId>? onRemove)
    {
        ig.PushID(item.promptId);
        try
        {
            PromptId   promptId   = PromptId.From(item.promptId);
            PromptRun? run        = workspace.GetRun(promptId);
            string?    label      = run is null ? null : workspace.GetLabel(run.workflow);
            string     statusText = run?.status ?? (running ? "running" : "queued");

            ig.Text($"#{item.number}  {ShortPrompt(promptId, "")}");
            if (!string.IsNullOrEmpty(label))
            {
                ig.SameLine();
                ig.TextDisabled(label);
            }
            ig.SameLine();
            ig.TextDisabled(statusText);

            if (onReveal is not null)
            {
                ig.SameLine();
                if (ig.SmallButton("Show"))
                {
                    log.TraceEvent(
                        "queue.item.reveal.clicked",
                        $"prompt_id={promptId} prompt_number={item.number} running={running} " +
                        $"workflow_id={run?.workflow} workflow_label={label} status={statusText}");
                    onReveal(promptId);
                }
            }

            if (onRemove is not null)
            {
                ig.SameLine();
                if (ig.SmallButton("Remove"))
                {
                    log.TraceEvent(
                        "queue.item.remove.clicked",
                        $"prompt_id={promptId} prompt_number={item.number} running={running} " +
                        $"workflow_id={run?.workflow} workflow_label={label} status={statusText}");
                    onRemove(promptId);
                }
            }
        }
        finally
        {
            ig.PopID();
        }
    }

    private static string ShortPrompt(PromptId? promptId, string fallback)
    {
        string? value = promptId?.ToString();
        if (string.IsNullOrEmpty(value)) return fallback;
        return value.Length > 12 ? value[..12] : value;
    }
}
